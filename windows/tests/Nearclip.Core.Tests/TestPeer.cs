using Xunit.Sdk;

namespace Nearclip.Core.Tests;

/// <summary>A clock that runs with real time and can be moved ahead (or started behind).</summary>
internal sealed class FakeClock(long offsetMs = 0)
{
    long _offset = offsetMs;
    public long Now => Clock.NowMs() + Interlocked.Read(ref _offset);
    public void Advance(TimeSpan by) => Interlocked.Add(ref _offset, (long)by.TotalMilliseconds);
}

/// <summary>DNS-SD the test controls: <see cref="Publish"/> reports services as if they were on the network.</summary>
internal sealed class FakeDiscovery : IDiscovery
{
    public event Action<IReadOnlyList<DiscoveredService>>? Changed;
    public void Start(ServiceAdvertisement advertisement) { }
    public void Update(ServiceAdvertisement advertisement) { }
    public void Stop() { }
    public void Dispose() { }
    public void Publish(params DiscoveredService[] services) => Changed?.Invoke(services);
}

/// <summary>A real node on 127.0.0.1 (no DNS-SD) with an event log that tests can wait on.</summary>
internal sealed class TestPeer : IDisposable
{
    readonly object _lock = new();
    readonly FakeClock? _clock;
    readonly IDiscovery? _discovery;
    readonly string _platform;
    readonly string _app;
    readonly Func<long, DateTime>? _localTime;
    readonly TimeSpan _liveRetry;
    List<NodeEvent> _events = [];
    int _cursor;

    public string Name { get; }
    public string Dir { get; }
    public NearclipNode Node { get; private set; }
    public string Id => Node.DeviceId;

    /// <param name="app">Its Nearclip version. The usual one says nothing about it, like that of a device before 1.7.</param>
    public TestPeer(string name, string? dir = null, FakeClock? clock = null, IDiscovery? discovery = null, string platform = "cli", string app = "test",
        Func<long, DateTime>? localTime = null, TimeSpan liveRetry = default)
    {
        Name = name;
        Dir = dir ?? Path.Combine(Path.GetTempPath(), "nearclip-test-" + Guid.NewGuid().ToString("N"));
        _clock = clock;
        _discovery = discovery;
        _platform = platform;
        _app = app;
        _localTime = localTime;
        _liveRetry = liveRetry;
        Node = Make();
        Node.Start();
    }

    NearclipNode Make()
    {
        var node = new NearclipNode(new NearclipNode.Options
        {
            StateDirectory = Dir,
            DeviceName = Name,
            Platform = _platform,
            AppVersion = _app,
            Port = 0,
            SecretStore = new FileSecretStore(Path.Combine(Dir, "secrets")),
            AddressProvider = () => ["127.0.0.1"],
            TimeSource = _clock is null ? null : () => _clock.Now,
            LocalTime = _localTime,
            Discovery = _discovery,
            RepairGrace = TimeSpan.Zero,
            LiveRetry = _liveRetry,
        });
        node.Event += e =>
        {
            lock (_lock)
            {
                _events.Add(e);
                Monitor.PulseAll(_lock);
            }
        };
        return node;
    }

    /// <summary>Waits for an event (at or after the cursor) matching <paramref name="match"/>.</summary>
    public T Wait<T>(string what, Func<T, bool>? match = null, double seconds = 15) where T : NodeEvent
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        lock (_lock)
        {
            while (true)
            {
                for (var i = _cursor; i < _events.Count; i++)
                    if (_events[i] is T t && (match is null || match(t))) return t;
                var left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero)
                {
                    var seen = string.Join("\n  ", _events.Skip(Math.Max(0, _events.Count - 20)).Select(e => e.ToString()));
                    throw new XunitException($"{Name}: timed out waiting for {what}. Last events:\n  {seen}");
                }
                Monitor.Wait(_lock, left);
            }
        }
    }

    public bool Saw<T>(Func<T, bool>? match = null) where T : NodeEvent
    {
        lock (_lock) return _events.Skip(_cursor).OfType<T>().Any(t => match is null || match(t));
    }

    public void Mark()
    {
        lock (_lock) _cursor = _events.Count;
    }

    /// <summary>The listener port (from the latest <c>Ready</c>, independent of the cursor).</summary>
    public int Port
    {
        get
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            lock (_lock)
            {
                while (true)
                {
                    if (_events.OfType<NodeEvent.Ready>().LastOrDefault() is { } r) return r.Port;
                    var left = deadline - DateTime.UtcNow;
                    if (left <= TimeSpan.Zero) throw new XunitException($"{Name}: no ready event");
                    Monitor.Wait(_lock, left);
                }
            }
        }
    }

    public void Restart()
    {
        Node.Dispose();
        lock (_lock)
        {
            _events = [];
            _cursor = 0;
        }
        Node = Make();
        Node.Start();
    }

    public void Dispose()
    {
        Node.Dispose();
        try { Directory.Delete(Dir, true); } catch (Exception) { }
    }

    /// <summary>Pairs by QR ticket and waits until both are connected.</summary>
    public static void Pair(TestPeer inviter, TestPeer joiner)
    {
        _ = inviter.Port;
        inviter.Mark();
        joiner.Mark();
        joiner.Node.Join(inviter.Node.CreateTicket().Invite);
        joiner.Wait<NodeEvent.PeerUp>("joiner connected", e => e.Member.Id == inviter.Id);
        inviter.Wait<NodeEvent.PeerUp>("inviter connected", e => e.Member.Id == joiner.Id);
    }

    public static void Until(Func<bool> condition, string what, double seconds = 15)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new XunitException("timed out waiting for " + what);
            Thread.Sleep(20);
        }
    }
}
