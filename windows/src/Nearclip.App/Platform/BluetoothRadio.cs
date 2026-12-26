using System.Collections.Concurrent;
using System.Runtime.InteropServices.WindowsRuntime;
using Nearclip.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace Nearclip.App.Platform;

/// <summary>What keeps the connection over Bluetooth from working (DESIGN.md §11.12).</summary>
internal enum BluetoothProblem { Off, Denied, Unsupported }

/// <summary>Offers this PC to the other members over Bluetooth, looks for them and connects to them (PROTOCOL.md §16.10). <see cref="NearbyBridge"/> carries what goes over the connections. A single loop starts
/// and ends everything, away from the thread of the interface. What Windows cannot do at the moment is tried again later.</summary>
internal sealed class BluetoothRadio : IDisposable
{
    static readonly Guid ToAdvertiser = new("565e3c95-d789-4111-a0a4-c9bc1471e5e3"), FromAdvertiser = new("7e1e7ff5-a826-4d92-8337-16901388f425");
    /// <summary>A section of an advertisement with data for a service, whose UUID stands before it.</summary>
    const byte ServiceData = 0x21;
    /// <summary>How often the loop looks, when it tries something again, and how long it waits for an answer of Windows, which does not always come.</summary>
    static readonly TimeSpan Step = TimeSpan.FromSeconds(3), Later = TimeSpan.FromSeconds(30), Patience = TimeSpan.FromSeconds(12);

    readonly NearclipNode _node;
    readonly Action<BluetoothProblem?> _changed;
    readonly NearbyFinder<(ulong Address, BluetoothAddressType Type)> _finder = new();
    readonly ConcurrentDictionary<ulong, Call> _calls = new();
    readonly SemaphoreSlim _wake = new(0);
    readonly Task _loop;
    volatile bool _isOn, _isOver, _startsAgain, _isLost;
    /// <summary>Windows does not let Nearclip use the radio, or a device that was found.</summary>
    volatile bool _radioDenied, _deviceDenied;
    int _opening;
    BluetoothProblem? _problem;
    string? _noted;

    Radio? _radio;
    RadioState _state;
    BluetoothAdapter? _adapter;
    BluetoothLEAdvertisementWatcher? _watcher;
    /// <summary>By <see cref="Clock.Running"/>: when Windows is asked again, and when something was received from any device.</summary>
    TimeSpan _checkAgain, _offerAgain, _watchAgain;
    long _heard;
    /// <summary>When there was a connection the last time. Null: nobody is waited for.</summary>
    TimeSpan? _used;
    volatile NearbyBridge? _bridge;
    volatile NearbyPlan? _plan;
    volatile Offer? _offer;
    HashSet<string> _subscribers = [];
    readonly object _gate = new();
    Task _goodbyes = Task.CompletedTask;

    /// <summary>What this PC offers on a day, and the two ways to it and from it.</summary>
    sealed record Offer(Guid Service, GattServiceProvider Provider, GattLocalCharacteristic To, GattLocalCharacteristic From);

    /// <param name="changed">Hears of what keeps it from working, null when nothing does. On any thread.</param>
    public BluetoothRadio(NearclipNode node, Action<BluetoothProblem?> changed)
    {
        (_node, _changed) = (node, changed);
        _loop = Task.Run(RunAsync);
    }

    public void Set(bool on)
    {
        _isOn = on;
        Wake();
    }

    /// <summary>The PC woke up, or Bluetooth was turned off or on. Whatever Windows says is still running, everything starts again.</summary>
    public void StartAgain()
    {
        _startsAgain = true;
        Wake();
    }

    /// <summary>When Nearclip quits. The others hear of it, but Nearclip does not wait long for that.</summary>
    public void Dispose()
    {
        _isOver = true;
        Wake();
        _loop.Wait(TimeSpan.FromSeconds(2));
    }

    void Wake()
    {
        if (_wake.CurrentCount == 0) _wake.Release();
    }

    // ---------------------------------------------------------------- the loop

    async Task RunAsync()
    {
        var last = Clock.Running;
        while (!_isOver)
        {
            // No error may end the loop: the next time everything can be different.
            try
            {
                // The PC has slept. Not every one says so when it wakes.
                if (Clock.Running - last > Later) _startsAgain = true;
                last = Clock.Running;
                if (_startsAgain || !_isOn) await EndAsync();
                if (_isOn) await LookAsync(Clock.Running);
                else Report(null);
            }
            catch (Exception e) { Note(e); }
            await _wake.WaitAsync(_isOn ? Step : Timeout.InfiniteTimeSpan);
        }
        try { await EndAsync(); }
        catch (Exception e) { Note(e); }
    }

    /// <summary>Every three seconds: is Bluetooth there, are there other members, another key, the next day?</summary>
    async Task LookAsync(TimeSpan now)
    {
        Report(await CheckAsync(now));
        var plan = _problem is BluetoothProblem.Off or BluetoothProblem.Unsupported ? null : _node.PlanNearby();
        // Who is connected hears of the end before the service goes, and comes back to the new one.
        if (_offer is { } offer && offer.Service != plan?.Service || plan is null) await StopAsync();
        if (plan is null) return;
        _bridge ??= new NearbyBridge(_node, CallAsync);
        _bridge.EndSilent(now);
        _plan = plan;
        if (_bridge.IsUsed) _used = now;
        else if (plan.Missing.Count == 0) _used = null;
        else if (now - _used > Later && Volatile.Read(ref _opening) == 0)
        {
            // Who was connected does not come back. What Windows says is still running may not be, and then nobody finds this PC.
            StartAgain();
            return;
        }
        await OfferAsync(plan, now);
        Watch(plan, now);
    }

    /// <summary>What keeps it from working, as far as Windows says.</summary>
    async Task<BluetoothProblem?> CheckAsync(TimeSpan now)
    {
        if (_isLost) ForgetAdapter();
        if (now < _checkAgain) return _problem;
        try
        {
            if (_radio is null && _adapter is null)
            {
                _radio = (await Radio.GetRadiosAsync().AsTask().WaitAsync(Patience)).FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
                if (_radio is not null) _radio.StateChanged += OnRadioChanged;
            }
            // Windows lists no radios for an x64 process on ARM64. Then the adapter has to do.
            _state = _radio?.State ?? RadioState.Unknown;
            if (_state is RadioState.Off or RadioState.Disabled) return BluetoothProblem.Off;
            _adapter ??= await BluetoothAdapter.GetDefaultAsync().AsTask().WaitAsync(Patience);
            if (_adapter is { IsLowEnergySupported: true }) return _radioDenied || _deviceDenied ? BluetoothProblem.Denied : null;
        }
        catch (Exception e)
        {
            Note(e);
            if (e is UnauthorizedAccessException) return BluetoothProblem.Denied;
        }
        // One can be plugged in at any time.
        _checkAgain = now + Later;
        ForgetAdapter();
        return BluetoothProblem.Unsupported;
    }

    void ForgetAdapter()
    {
        _isLost = false;
        if (_radio is not null) _radio.StateChanged -= OnRadioChanged;
        (_radio, _adapter) = (null, null);
    }

    void OnRadioChanged(Radio sender, object args)
    {
        try { if (sender.State == _state) return; }
        catch (Exception e) { Note(e); }
        StartAgain();
    }

    void Report(BluetoothProblem? problem)
    {
        if (problem == _problem) return;
        _problem = problem;
        Log.Write("bluetooth: " + (problem?.ToString() ?? "no problem"));
        _changed(problem);
    }

    /// <summary>The same thing goes wrong every time as long as nothing changes. It is written down once.</summary>
    void Note(Exception e)
    {
        var text = e.GetType().Name + ": " + e.Message;
        if (text == _noted) return;
        _noted = text;
        Log.Write("bluetooth: " + text);
    }

    /// <summary>Hangs up on everybody, and offers and looks for nothing any more.</summary>
    async Task StopAsync()
    {
        _plan = null;
        StopWatching();
        _bridge?.Dispose();
        _bridge = null;
        foreach (var call in _calls.Values) call.Close();
        // Those that have called hear of it over the service that goes now.
        Task goodbyes;
        lock (_gate) goodbyes = _goodbyes;
        await Task.WhenAny(goodbyes, Task.Delay(TimeSpan.FromSeconds(1)));
        StopOffering();
    }

    async Task EndAsync()
    {
        _startsAgain = _radioDenied = _deviceDenied = false;
        await StopAsync();
        ForgetAdapter();
        (_checkAgain, _offerAgain, _watchAgain, _used, _noted) = (default, default, default, null, null);
    }

    /// <summary>What somebody still has to hear before everything ends.</summary>
    void Follow(Task goodbye)
    {
        lock (_gate) _goodbyes = _goodbyes.IsCompleted ? goodbye : Task.WhenAll(_goodbyes, goodbye);
    }

    // ---------------------------------------------------------------- being found

    /// <summary>Offers the service of the day, where the adapter can do that.</summary>
    async Task OfferAsync(NearbyPlan plan, TimeSpan now)
    {
        try
        {
            if (_offer is { } last)
            {
                if (last.Provider.AdvertisementStatus is not (GattServiceProviderAdvertisementStatus.Stopped or GattServiceProviderAdvertisementStatus.Aborted)) return;
                StopOffering();
                _offerAgain = now + Later;
            }
            if (now < _offerAgain || _adapter is not { IsPeripheralRoleSupported: true }) return;
            var made = await GattServiceProvider.CreateAsync(plan.Service).AsTask().WaitAsync(Patience);
            if (made.Error != BluetoothError.Success) throw new IOException("the service cannot be offered: " + made.Error);
            var provider = made.ServiceProvider;
            var to = await provider.Service.CreateCharacteristicAsync(ToAdvertiser,
                new GattLocalCharacteristicParameters { CharacteristicProperties = GattCharacteristicProperties.Write, WriteProtectionLevel = GattProtectionLevel.Plain }).AsTask().WaitAsync(Patience);
            var from = await provider.Service.CreateCharacteristicAsync(FromAdvertiser,
                new GattLocalCharacteristicParameters { CharacteristicProperties = GattCharacteristicProperties.Notify, ReadProtectionLevel = GattProtectionLevel.Plain }).AsTask().WaitAsync(Patience);
            if (to.Error != BluetoothError.Success || from.Error != BluetoothError.Success) throw new IOException($"the service cannot be offered: {to.Error}, {from.Error}");
            to.Characteristic.WriteRequested += OnWritten;
            from.Characteristic.SubscribedClientsChanged += OnSubscribersChanged;
            provider.AdvertisementStatusChanged += OnOfferChanged;
            _offer = new Offer(plan.Service, provider, to.Characteristic, from.Characteristic);
            var parameters = new GattServiceProviderAdvertisingParameters { IsConnectable = true, IsDiscoverable = true };
            // Without a place for the tag the others connect to find out who this is (§16.10).
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) parameters.ServiceData = Convert.FromHexString(plan.Tag).AsBuffer();
            provider.StartAdvertising(parameters);
            _radioDenied = false;
            Log.Write("bluetooth: offers this PC");
        }
        catch (Exception e)
        {
            _radioDenied |= e is UnauthorizedAccessException;
            _offerAgain = now + Later;
            Note(e);
            StopOffering();
        }
    }

    void StopOffering()
    {
        if (_offer is not { } offer) return;
        _offer = null;
        lock (_gate) _subscribers = [];
        try
        {
            offer.To.WriteRequested -= OnWritten;
            offer.From.SubscribedClientsChanged -= OnSubscribersChanged;
            offer.Provider.AdvertisementStatusChanged -= OnOfferChanged;
            offer.Provider.StopAdvertising();
        }
        catch (Exception e) { Note(e); }
    }

    void OnOfferChanged(GattServiceProvider sender, GattServiceProviderAdvertisementStatusChangedEventArgs args)
    {
        try
        {
            if (args.Error != BluetoothError.Success) Lose("offering", args.Error);
        }
        catch (Exception e) { Note(e); }
    }

    /// <summary>The adapter can be gone. The next look finds out.</summary>
    void Lose(string what, BluetoothError error)
    {
        Note(new IOException(what + " has ended: " + error));
        _isLost = true;
        Wake();
    }

    /// <summary>A device that has called writes a value, and the next one when this one is answered.</summary>
    async void OnWritten(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
    {
        try
        {
            using var deferral = args.GetDeferral();
            var request = await args.GetRequestAsync();
            // Windows does not let Nearclip talk to that device.
            _deviceDenied = request is null;
            if (request is null) return;
            var caller = args.Session.DeviceId.Id;
            var isTaken = _offer is { } offer && _bridge?.ReceivedFrom(caller, request.Value?.ToArray() ?? [], () => new Answer(this, offer, caller)) == true;
            if (request.Option != GattWriteOption.WriteWithResponse) return;
            if (isTaken) request.Respond();
            // Who has not heard that the connection is over hears of it this way.
            else request.RespondWithProtocolError(GattProtocolError.UnlikelyError);
        }
        catch (Exception e) { Note(e); }
    }

    void OnSubscribersChanged(GattLocalCharacteristic sender, object args)
    {
        try
        {
            List<string> gone;
            lock (_gate)
            {
                var there = sender.SubscribedClients.Select(c => c.Session.DeviceId.Id).ToHashSet();
                gone = _subscribers.Except(there).ToList();
                _subscribers = there;
            }
            foreach (var caller in gone) _bridge?.Left(caller);
        }
        catch (Exception e) { Note(e); }
    }

    /// <summary>The way back to a device that has called this PC.</summary>
    sealed class Answer(BluetoothRadio radio, Offer offer, string caller) : INearbyLink
    {
        public int Capacity => NearbyValues.SizeFor(Subscriber()?.Session.MaxPduSize ?? 0);

        /// <summary>The last one: Windows may not have noticed yet that this device was here before.</summary>
        GattSubscribedClient? Subscriber() => offer.From.SubscribedClients.LastOrDefault(c => c.Session.DeviceId.Id == caller);

        public async Task<bool> SendAsync(byte[] value)
        {
            try
            {
                // Windows can take a moment to list who has just subscribed.
                for (var tries = 0; tries < 20; tries++)
                {
                    if (Subscriber() is { } subscriber) return (await offer.From.NotifyValueAsync(value.AsBuffer(), subscriber)).Status == GattCommunicationStatus.Success;
                    await Task.Delay(50);
                }
            }
            catch (Exception e) { radio.Note(e); }
            return false;
        }

        /// <summary>Only the other one can disconnect. This asks for it.</summary>
        public void Close() => radio.Follow(SendAsync(NearbyValues.End));
    }

    // ---------------------------------------------------------------- finding others

    /// <summary>Looks while a member is missing, but not while a connection is being made: that fails more often then.</summary>
    void Watch(NearbyPlan plan, TimeSpan now)
    {
        var isNeeded = plan.Missing.Count > 0 && Volatile.Read(ref _opening) == 0;
        try
        {
            if (_watcher is { } last)
            {
                var isDead = last.Status is BluetoothLEAdvertisementWatcherStatus.Stopped or BluetoothLEAdvertisementWatcherStatus.Aborted;
                // One that hears nothing at all may only seem to be running, after the PC has slept for example.
                if (isNeeded && !isDead && now.Ticks - Volatile.Read(ref _heard) < Later.Ticks) return;
                StopWatching();
                if (isDead) _watchAgain = now + Later;
            }
            if (!isNeeded || now < _watchAgain) return;
            // Without a filter, because Windows applies it to every packet by itself: the tag often comes in one without the service, and only when the device is asked (Active).
            _watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
            _watcher.Received += OnReceived;
            _watcher.Stopped += OnStopped;
            Volatile.Write(ref _heard, now.Ticks);
            _watcher.Start();
            _radioDenied = false;
        }
        catch (Exception e)
        {
            _radioDenied |= e is UnauthorizedAccessException;
            _watchAgain = now + Later;
            Note(e);
            StopWatching();
        }
    }

    void StopWatching()
    {
        if (_watcher is not { } watcher) return;
        _watcher = null;
        try
        {
            watcher.Received -= OnReceived;
            watcher.Stopped -= OnStopped;
            if (watcher.Status is BluetoothLEAdvertisementWatcherStatus.Created or BluetoothLEAdvertisementWatcherStatus.Started) watcher.Stop();
        }
        catch (Exception e) { Note(e); }
    }

    void OnStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        try
        {
            if (args.Error != BluetoothError.Success) Lose("looking", args.Error);
        }
        catch (Exception e) { Note(e); }
    }

    void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        try
        {
            var now = Clock.Running;
            Volatile.Write(ref _heard, now.Ticks);
            if (_plan is not { } plan) return;
            var seen = args.Advertisement;
            var type = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) ? args.BluetoothAddressType : BluetoothAddressType.Unspecified;
            var data = seen.GetSectionsByType(ServiceData).Select(s => s.Data.ToArray());
            if (_finder.Note(plan, (args.BluetoothAddress, type), seen.ServiceUuids, data, seen.LocalName ?? "", now) is { } member) _node.NoteNearby(member);
        }
        catch (Exception e) { Note(e); }
    }

    // ---------------------------------------------------------------- calling

    /// <summary>Opens a connection to a member that was found. Null: not now.</summary>
    async Task<INearbyLink?> CallAsync(string member)
    {
        if (_plan is not { } plan || _finder.Find(plan, member, Clock.Running) is not var (device, service)) return null;
        var call = new Call(this, device);
        if (!_calls.TryAdd(device.Address, call)) return null;
        Interlocked.Increment(ref _opening);
        Wake();
        try
        {
            if (await call.OpenAsync(service).WaitAsync(Patience))
            {
                Log.Write("bluetooth: connected");
                return call;
            }
        }
        catch (Exception e)
        {
            _deviceDenied |= e is UnauthorizedAccessException;
            Note(e);
        }
        finally
        {
            Interlocked.Decrement(ref _opening);
            Wake();
        }
        call.Close();
        return null;
    }

    /// <summary>A connection that this PC opens.</summary>
    sealed class Call(BluetoothRadio radio, (ulong Address, BluetoothAddressType Type) found) : INearbyLink
    {
        BluetoothLEDevice? _device;
        GattSession? _session;
        GattDeviceService? _service;
        GattCharacteristic? _to, _from;
        /// <summary>Asks for short pauses between the packets, as long as it is there.</summary>
        IDisposable? _speed;
        int _closed;

        public int Capacity => NearbyValues.SizeFor(_session?.MaxPduSize ?? 0);

        bool IsOver => Volatile.Read(ref _closed) != 0;

        /// <summary>Everything has to be there before the engine may speak.</summary>
        public async Task<bool> OpenAsync(Guid service)
        {
            try
            {
                _device = await (found.Type == BluetoothAddressType.Unspecified ? BluetoothLEDevice.FromBluetoothAddressAsync(found.Address) : BluetoothLEDevice.FromBluetoothAddressAsync(found.Address, found.Type));
                if (_device is null) return false;
                DeviceAccessStatus? access = null;
                Try(() => access = _device.DeviceAccessInformation?.CurrentStatus);
                radio._deviceDenied = access is DeviceAccessStatus.DeniedByUser or DeviceAccessStatus.DeniedBySystem;
                if (radio._deviceDenied) return false;
                _device.ConnectionStatusChanged += OnStatusChanged;
                _session = await GattSession.FromDeviceIdAsync(_device.BluetoothDeviceId);
                Try(() => { if (_session is { CanMaintainConnection: true }) _session.MaintainConnection = true; });
                Try(() =>
                {
                    if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) _speed = _device.RequestPreferredConnectionParameters(BluetoothLEPreferredConnectionParameters.ThroughputOptimized);
                });
                // The first answers can come before the connection is made.
                while (!IsOver && await _device.GetGattServicesForUuidAsync(service, BluetoothCacheMode.Uncached) is { } offered && (_service = offered.Services.FirstOrDefault()) is null)
                {
                    if (offered.Status != GattCommunicationStatus.Unreachable) return false;
                    await Task.Delay(500);
                }
                if (IsOver || _service is null) return false;
                _to = (await _service.GetCharacteristicsForUuidAsync(ToAdvertiser, BluetoothCacheMode.Uncached)).Characteristics.FirstOrDefault();
                _from = (await _service.GetCharacteristicsForUuidAsync(FromAdvertiser, BluetoothCacheMode.Uncached)).Characteristics.FirstOrDefault();
                if (IsOver || _to is null || _from is null) return false;
                _from.ValueChanged += OnValue;
                var subscribed = await _from.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify);
                return subscribed == GattCommunicationStatus.Success && !IsOver;
            }
            finally
            {
                // It took too long, and nobody waits for it any more.
                if (IsOver) Release();
            }
        }

        /// <summary>What helps, but is not needed.</summary>
        void Try(Action step)
        {
            try { step(); }
            catch (Exception e) { radio.Note(e); }
        }

        public async Task<bool> SendAsync(byte[] value)
        {
            try { return !IsOver && await _to!.WriteValueAsync(value.AsBuffer(), GattWriteOption.WriteWithResponse) == GattCommunicationStatus.Success; }
            catch (Exception e)
            {
                radio.Note(e);
                return false;
            }
        }

        void OnValue(GattCharacteristic sender, GattValueChangedEventArgs args)
        {
            try { radio._bridge?.Received(this, args.CharacteristicValue?.ToArray() ?? []); }
            catch (Exception e) { radio.Note(e); }
        }

        void OnStatusChanged(BluetoothLEDevice sender, object args)
        {
            try { if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected) radio._bridge?.Closed(this); }
            catch (Exception e) { radio.Note(e); }
        }

        public void Met(string member)
        {
            if (radio._plan is { } plan) radio._finder.Met(plan, found, member);
        }

        public void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0) radio.Follow(Task.Run(EndAsync));
        }

        /// <summary>Windows can keep the connection for a minute after nobody needs it any more. So the other device hears first that this is the end.</summary>
        async Task EndAsync()
        {
            try
            {
                if (_from is not null && _device is { ConnectionStatus: BluetoothConnectionStatus.Connected })
                    await _from.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.None).AsTask().WaitAsync(TimeSpan.FromSeconds(1));
            }
            catch (Exception e) { radio.Note(e); }
            // That is up to Windows and can take long.
            await Task.WhenAny(Task.Run(Release), Task.Delay(TimeSpan.FromSeconds(5)));
            // Not before: a new connection to the same device would lose its subscription.
            radio._calls.TryRemove(found.Address, out _);
        }

        /// <summary>Windows disconnects when nothing refers to the device any more.</summary>
        void Release()
        {
            Try(() => { if (_from is not null) _from.ValueChanged -= OnValue; });
            Try(() => { if (_device is not null) _device.ConnectionStatusChanged -= OnStatusChanged; });
            Try(() => { if (_session is not null) _session.MaintainConnection = false; });
            foreach (var part in new[] { _speed, _service, _session, _device }) Try(() => part?.Dispose());
        }
    }
}
