using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Win32;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.App.Views;
using Nearclip.Core;
using Windows.Graphics;

namespace Nearclip.App;

/// <summary>Composition root: engine, settings, platform services and windows. UI thread.</summary>
internal sealed class AppHost
{
    public static AppHost Current { get; private set; } = null!;

    readonly MessageWindow _messages;
    readonly ClipboardService _clipboard;
    readonly TrayIcon _tray;
    readonly HotKeyService _hotkey;
    FlyoutWindow? _popup;
    BarWindow? _bar;
    ToastWindow? _toast;
    SettingsWindow? _settingsWindow;
    FileTransfersWindow? _fileTransfers;
    AddDeviceWindow? _addDevice;
    OnboardingWindow? _onboarding;
    PairPromptWindow? _promptWindow;
    QrWindow? _qr;
    QueueWindow? _queue;
    ViewerWindow? _viewer;
    /// <summary>Every share has a window of its own.</summary>
    readonly HashSet<ShareWindow> _shares = [];
    readonly DispatcherQueueTimer _minute;
    bool _quitting;

    public DispatcherQueue Dispatcher { get; }
    public AppSettings Settings { get; }
    public NearclipNode Node { get; }
    public AppModel Model { get; }
    public Updates Updates { get; }
    public DnsSdDiscovery Discovery { get; }
    /// <summary>The history in the look the user chose (DESIGN.md §10.4). Null while Nearclip starts.</summary>
    public HistoryWindow? History { get; private set; }
    public string DataDirectory { get; }
    public static string AppVersion => Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "1.0.0";
    public PasteInOrder InOrder { get; }
    public ItemShortcuts Shortcuts { get; }
    public HotKey HistoryKeys => new(Settings.HotKeyModifiers, Settings.HotKeyKey);
    public bool HotKeyRegistered => _hotkey.IsRegistered(HotKeyService.History);
    public bool QueueKeysRegistered => _hotkey.IsRegistered(HotKeyService.Queue);
    public string HotKeyText => HistoryKeys.ToString();

    public ElementTheme Theme => Settings.Theme switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };

    public AppHost(DispatcherQueue dispatcher, AppSettings settings, string dataDirectory)
    {
        Current = this;
        Dispatcher = dispatcher;
        Settings = settings;
        DataDirectory = dataDirectory;
        try { Native.SetPreferredAppMode(1); Native.FlushMenuThemes(); } catch (Exception) { /* menus stay light */ }
        Discovery = new DnsSdDiscovery();
        // Remote connection: embedded Tailscale node (nctailnet.dll next to the exe). NEARCLIP_TAILNET_CONTROL points it
        // at a test control server; NEARCLIP_TAILNET_LOG writes its verbose log.
        var tailnetControl = Environment.GetEnvironmentVariable("NEARCLIP_TAILNET_CONTROL");
#if DEBUG
        // Debug builds: %LOCALAPPDATA%\Nearclip\tailnet-control.txt does the same (the test VM cannot pass env vars to
        // the GUI session easily).
        var devControl = Path.Combine(dataDirectory, "tailnet-control.txt");
        if (string.IsNullOrEmpty(tailnetControl) && File.Exists(devControl)) tailnetControl = File.ReadAllText(devControl).Trim();
#endif
        var tailnet = new TailnetOptions(Path.Combine(dataDirectory, "tailnet"), tailnetControl,
            Environment.GetEnvironmentVariable("NEARCLIP_TAILNET_LOG"), TestMode: !string.IsNullOrEmpty(tailnetControl));
        var secrets = new DpapiSecretStore(Path.Combine(dataDirectory, "state", "secrets"));
        Node = new NearclipNode(new NearclipNode.Options
        {
            StateDirectory = Path.Combine(dataDirectory, "state"),
            DeviceName = Environment.MachineName,
            Platform = "win",
            Model = DeviceModel(),
            AppVersion = AppVersion,
            Port = int.TryParse(Environment.GetEnvironmentVariable("NEARCLIP_PORT"), out var p) ? p : Wire.DefaultPort,
            SecretStore = secrets,
            Discovery = Discovery,
            Tailnet = tailnet,
            LiveRetry = TimeSpan.FromMinutes(1),
        });
        Model = new AppModel(Node, settings, dispatcher, secrets);
        Updates = new Updates(settings);
        _messages = new MessageWindow(Program.InstanceKey);
        _messages.CommandLine += HandleArgs;
        _clipboard = new ClipboardService(_messages, dispatcher)
        {
            IsPaused = () => Settings.Paused,
            IgnoredApps = () => Settings.IgnoredApps,
            DetectSensitive = text => Settings.DetectSensitive ? SensitiveText.Detect(text) : null,
            ClearsSensitive = () => Settings is { DetectSensitive: true, ClearSensitive: true },
            // Large images: the other devices show "Receiving…" while this PC encodes (PROTOCOL.md §6.6).
            ImageStarting = () => Model?.AnnounceImage(),
            ImageCancelled = id => Model?.CancelImage(id),
        };
        _clipboard.Copied += c => Model.LocalCopy(c);
        _clipboard.Changed += Model.ClipboardChanged;
        Model.WriteClipboard = (clip, blob, always) => _clipboard.WriteAsync(clip, blob, always);
        Model.ReplacedKnownContent = () => _clipboard.ReplacedKnownContent;
        Model.ClearClipboard = _clipboard.Clear;
        Model.WriteFiles = (batch, paths) => _clipboard.WriteFiles(batch, paths);
        Model.OnReceive = ShowToast;
        Model.OnShownTransfer = t =>
        {
            History?.ShowTransfer(t);
            if (ShowsTransfer) return;
            if (t is not null) Toast()?.ShowTransfer(t);
            else _toast?.HideTransfer();
        };
        Model.OnReceivedQuietly = sc => Toast()?.ShowReceived(sc);
        Model.OnTransferFailed = t => Toast()?.ShowFailed(t);
        // A code waits for an answer, so it shows even with arrival notices off.
        Model.OnCode = sc => Toast(force: true)?.ShowCode(sc);
        // The browser can take a moment to start.
        Model.OpenLink = link => Task.Run(() => Open(link));
        Model.OnLinkOpened = (from, link) => Toast()?.ShowOpened(from, link);
        Model.OnActivity = () => _tray?.Pulse();
        Model.OnPairPrompt = ShowPairPrompt;
        Model.Changed += OnModelChanged;
        Model.InOrder = InOrder = new PasteInOrder(Model, _clipboard, dispatcher);
        InOrder.Changed += OnListChanged;
        _tray = new TrayIcon(_messages, Path.Combine(AppContext.BaseDirectory, "Assets"));
        _tray.LeftClick += () => History?.Toggle(_tray.Bounds());
        _tray.RightClick += ShowTrayMenu;
        _hotkey = new HotKeyService(_messages);
        _hotkey.Pressed += OnHotKey;
        _hotkey.LetGo += () => History?.LetGo();
        Shortcuts = new ItemShortcuts(settings, _hotkey);
        _messages.SettingsChanged += () => { if (Settings.Theme == "system") ApplyTheme(); };
        // From another PC the windows have a solid color (DESIGN.md §11.13).
        _messages.SessionMoved += ApplyTheme;
        _messages.PowerChanged += UpdatePower;
        _messages.Woke += OnMinute;
        _messages.Woke += Model.RestartNearby;
        _messages.SessionEnds += Quit;
        _minute = dispatcher.CreateTimer();
        _minute.Interval = TimeSpan.FromMinutes(1);
        _minute.Tick += (_, _) =>
        {
            OnMinute();
            Updates.OnMinute();
        };
        // Wi-Fi changes, VPN up/down, wake from sleep: redial at once (PROTOCOL.md §4.5, §10.4).
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (_, _) => OnNetworkChanged();
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += (_, _) => OnNetworkChanged();
    }

    DispatcherQueueTimer? _networkTimer;

    void OnNetworkChanged() => Dispatcher.TryEnqueue(() =>
    {
        _networkTimer ??= Dispatcher.CreateTimer();
        _networkTimer.Interval = TimeSpan.FromSeconds(1);
        _networkTimer.IsRepeating = false;
        _networkTimer.Tick -= NetworkTimerTick;
        _networkTimer.Tick += NetworkTimerTick;
        _networkTimer.Stop();
        _networkTimer.Start();
    });

    void NetworkTimerTick(DispatcherQueueTimer sender, object args)
    {
        Log.Write("network changed");
        Node.NetworkChanged();
    }

    /// <summary>Every minute and when the PC wakes: the battery, a pause that may be over, and the time zone.</summary>
    void OnMinute()
    {
        UpdatePower();
        Model.CheckPause();
        TimeZoneInfo.ClearCachedData(); // the hours of a rule go by the clock on the wall (PROTOCOL.md §14.5)
        // With App lock on, what still shows is covered when its time is up.
        if (Model.IsLocked) CoverHistory();
    }

    /// <summary>The history is locked now: the large view closes, the card for pasting in order hides its texts, and the settings hide the rules for folders.</summary>
    void CoverHistory()
    {
        _viewer?.Dismiss();
        _queue?.Refresh();
        _settingsWindow?.Cover();
    }

    void UpdatePower()
    {
        var power = PowerState.Read();
        Node.SetBattery(power.Level, power.Charging);
        Model.ImageReader.Allow(Settings.SearchImages && !power.BatterySaver);
        Model.QrCodes.Allow(!power.BatterySaver);
    }

    public void Start(string[] args)
    {
        // Without a pairing link, which has a ticket in it.
        Log.Write($"Nearclip {AppVersion} starting ({string.Join(' ', args.Where(a => a.StartsWith("--")))})");
        if (!PackageInfo.IsPackaged) RegisterLinkProtocol(); // the Store edition declares nearclip: in its manifest
        // At the end the windows close in any order.
        FrontApp.Follow(isVisit: window => _quitting || ShowsHistory(window) || new Window?[] { _queue, _qr }.OfType<Window>().Any(w => WindowHelper.Hwnd(w) == window));
        _hotkey.Register(HotKeyService.History, HistoryKeys);
        _hotkey.Register(HotKeyService.Queue, Settings.QueueHotKey);
        Shortcuts.Follow(Model.History, Clock.NowMs());
        CaptureGuard.Set(Settings.HideInCapture, _messages.Handle);
        UseLook();
        ApplyTheme();
        Model.Start();
        UpdatePower();
        NetworkCost.Watch(on => Node.SetMetered(on));
        _minute.Start();
        UpdateTray();
        if (!Settings.LoginItemInitialized)
        {
            if (Startup.EnableByDefault) Startup.Set(true);
            Settings.LoginItemInitialized = true;
            Settings.Save();
        }
        var background = args.Contains("--background") || PackageInfo.StartedAtSignIn();
        // Who opens a backup or shares something wants just that, and after an update there is something else to say. The introduction comes with the next start.
        var opens = args.Any(a => a is "--show" or "--share" or UpdateHelper.IsDone or UpdateHelper.HasFailed || IsBackup(a));
        if (!Settings.OnboardingDone && !background && !opens) ShowOnboarding();
        HandleArgs(args);
        // Not before this version has said that it is there: the files of the one before are in what goes now.
        Updates.Start();
    }

    static string? DeviceModel()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            var product = key?.GetValue("SystemProductName") as string;
            return string.IsNullOrWhiteSpace(product) ? null : product.Trim();
        }
        catch (Exception) { return null; }
    }

    /// <summary>nearclip:// links (QR codes opened on this PC) start Nearclip and pair.</summary>
    static void RegisterLinkProtocol()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\nearclip");
            key.SetValue("", "URL:Nearclip pairing link");
            key.SetValue("URL Protocol", "");
            using var icon = key.CreateSubKey("DefaultIcon");
            icon.SetValue("", $"\"{Startup.ExePath}\",0");
            using var cmd = key.CreateSubKey(@"shell\open\command");
            cmd.SetValue("", $"\"{Startup.ExePath}\" \"%1\"");
        }
        catch (Exception e) { Log.Write("protocol registration failed: " + e.Message); }
    }

    /// <summary>Command line of this or a redirected second launch.</summary>
    public void HandleArgs(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            string? Next() => i + 1 < args.Count ? args[++i] : null;
            if (a.StartsWith("nearclip:", StringComparison.OrdinalIgnoreCase))
            {
                ShowAddDevice();
                if (_onboarding is not null) _onboarding.PrefillPairingLink(a);
                else _addDevice?.AddView.PrefillPairingLink(a);
                continue;
            }
            if (IsBackup(a))
            {
                ShowSettings("keeping");
                if (_settingsWindow is not null) _ = BackupDialog.RestoreAsync(_settingsWindow, a);
                continue;
            }
            switch (a)
            {
                case "--show":
                    Show(Next() ?? "flyout");
                    break;
                case "--share": // the name of the folder with the content (Platform\ShareTarget.cs)
                    ShowShare(Next() ?? "");
                    break;
                case UpdateHelper.IsDone or UpdateHelper.HasFailed: // from the process that has made an update
                    Updates.Finish(a == UpdateHelper.IsDone);
                    ShowSettings("general");
                    UpdateHelper.SayUp();
                    break;
                case "--theme":
                    Settings.Theme = Next() ?? "system";
                    Settings.Save();
                    ApplyTheme();
                    break;
                case "--quit":
                    Quit();
                    break;
                case "--login": // turn Open at login on or off (the Run key, or the startup task of the Store edition)
                    var on = Next() == "on";
                    var done = Startup.Set(on);
                    Log.Write("open at login " + (on ? "on" : "off") + ": " + (done ? "ok" : "failed") + ", now " + (Startup.IsEnabled ? "on" : "off") + (PackageInfo.IsPackaged ? " (startup task)" : " (Run key)"));
                    break;
#if DEBUG
                // Test VM hooks (no mouse there): the locked surfaces without Windows Hello, and a manual send with a
                // delivery receipt to a device by name.
                case "--debug-lock":
                    Model.DebugLocked = Next() != "off";
                    History?.Hide();
                    break;
                case "--debug-send-to":
                    var target = Next() ?? "";
                    var sendText = Next() ?? "";
                    var member = Model.OtherMembers.FirstOrDefault(m => m.Name == target || m.Id == target);
                    var sent = member is not null && Node.SendText(sendText, recipient: member.Id, requestReceipt: true) is not null;
                    Log.Write("debug send to " + target + ": " + (sent ? "sent" : "failed"));
                    break;
                case "--debug-copy-text": // Copy text on the newest image in history
                    if (Model.Items.FirstOrDefault(i => i.Kind == ClipKind.Image) is { } image) _ = Model.CopyTextAsync(image);
                    break;
#endif
            }
        }
    }

    void Show(string what)
    {
        var parts = what.Split(':', 2);
        switch (parts[0])
        {
            case "flyout": ShowHistory(); break;
            case "shortcut": History?.Toggle(); break;
            case "queue": InOrder.Toggle(); break;
            case "settings": ShowSettings(parts.Length > 1 ? parts[1] : null); break;
            case "transfers": ShowTransfers(); break;
            case "add":
                ShowAddDevice();
                if (parts.Length > 1 && parts[1] == "address") _addDevice?.AddView.FocusAddress();
                break;
            case "onboarding": ShowOnboarding(parts.Length > 1 && int.TryParse(parts[1], out var s) ? s : 0); break;
            case "toast":
                var sc = (Model.Items.FirstOrDefault(i => i.Clip.Clip.Src != Model.DeviceId) ?? Model.Items.FirstOrDefault())?.Clip;
                if (sc is not null) ShowToast(sc, force: true);
                break;
            case "prompt":
            case "merge":
                var merge = parts[0] == "merge";
                ShowPairPrompt(new PairPrompt("00000000-0000-4000-8000-000000000000", parts.Length > 1 ? parts[1] : "Pixel 9", "android", "231291",
                    merge, merge ? new[] { "Galaxy S25" } : null), preview: true);
                break;
        }
    }

    // ------------------------------------------------------------------ windows

    /// <summary>From now on the history looks as the settings say.</summary>
    public void UseLook()
    {
        HistoryWindow look = Settings.Look == "bar" ? _bar ??= new BarWindow() : _popup ??= new FlyoutWindow();
        if (look == History) return;
        History?.Hide();
        History = look;
        foreach (var window in look.Windows) WindowHelper.ApplyTheme(window, Theme);
    }

    public void ApplyTheme()
    {
        foreach (var w in new Window?[] { _toast, _fileTransfers, _settingsWindow, _addDevice, _onboarding, _promptWindow, _qr, _queue, _viewer }
            .Concat(_popup?.Windows ?? []).Concat(_bar?.Windows ?? []).Concat(_shares))
            if (w is not null) WindowHelper.ApplyTheme(w, Theme);
    }

    /// <summary>"Hide Nearclip in screen sharing" (DESIGN.md §8.8), at once for every window.</summary>
    public void SetHideInCapture(bool on)
    {
        Settings.HideInCapture = on;
        Settings.Save();
        CaptureGuard.Set(on, _messages.Handle);
    }

    /// <summary>A text or link as a QR code (DESIGN.md §8.1).</summary>
    public void ShowQr(string text)
    {
        _qr?.Dismiss();
        var window = new QrWindow(text);
        window.Closed += (_, _) => { if (_qr == window) _qr = null; };
        _qr = window;
        WindowHelper.ApplyTheme(window, Theme);
        window.Present();
    }

    /// <summary>An item of the history in a window of its own (DESIGN.md §9.3).</summary>
    /// <param name="ids">The items the arrow keys go through.</param>
    public void ShowViewer(ClipItem item, IReadOnlyList<string> ids)
    {
        if (_viewer is null)
        {
            var window = new ViewerWindow();
            window.Closed += (_, _) => { if (_viewer == window) _viewer = null; };
            _viewer = window;
            WindowHelper.ApplyTheme(window, Theme);
        }
        _viewer.Show(item, ids);
    }

    public bool IsViewing => _viewer is not null;

    /// <summary>A file to open that is a backup (DESIGN.md §9.11).</summary>
    static bool IsBackup(string argument) => argument.EndsWith(BackupDialog.Extension, StringComparison.OrdinalIgnoreCase) && Path.IsPathFullyQualified(argument);

    /// <summary>What another app shares (DESIGN.md §9.16).</summary>
    void ShowShare(string id)
    {
        if (SharedContent.Open(id) is not { } content)
        {
            SharedContent.Delete(id);
            return;
        }
        var window = new ShareWindow(id, content);
        window.Closed += (_, _) => _shares.Remove(window);
        _shares.Add(window);
        WindowHelper.ApplyTheme(window, Theme);
        window.Present();
    }

    /// <summary>The history or the large view that belongs to it.</summary>
    public bool ShowsHistory(IntPtr window) => (History?.Windows ?? []).Append(_viewer).OfType<Window>().Any(w => WindowHelper.Hwnd(w) == window);

    /// <summary>The row along the bottom of the screen has a card for an image on its way, so no toast is needed.</summary>
    public bool ShowsTransfer => History is { IsRow: true, IsOpen: true };

    /// <param name="page">Null: the one that showed the last time.</param>
    public void ShowSettings(string? page = null)
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow();
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            WindowHelper.ApplyTheme(_settingsWindow, Theme);
        }
        _settingsWindow.Navigate(page);
        WindowHelper.BringToFront(_settingsWindow);
    }

    /// <summary>The rule that fills a folder, or a new one for it (DESIGN.md §11.4). The settings open before the history closes, so that App lock does not ask again.</summary>
    public void ShowRule(string folder)
    {
        ShowSettings("keeping");
        History?.Hide();
        _settingsWindow?.EditRule(folder);
    }

    public void ShowTransfers()
    {
        if (_fileTransfers is null)
        {
            _fileTransfers = new FileTransfersWindow(Model);
            _fileTransfers.Closed += (_, _) => _fileTransfers = null;
            WindowHelper.ApplyTheme(_fileTransfers, Theme);
        }
        WindowHelper.BringToFront(_fileTransfers);
    }

    public void ShowAddDevice()
    {
        if (_onboarding is not null)
        {
            WindowHelper.BringToFront(_onboarding);
            _onboarding.GoTo(2);
            return;
        }
        if (_addDevice is null)
        {
            _addDevice = new AddDeviceWindow();
            _addDevice.Closed += (_, _) => _addDevice = null;
            WindowHelper.ApplyTheme(_addDevice, Theme);
        }
        WindowHelper.BringToFront(_addDevice);
    }

    public void ShowOnboarding(int step = 0)
    {
        if (_onboarding is null)
        {
            _onboarding = new OnboardingWindow();
            _onboarding.Closed += (_, _) => _onboarding = null;
            WindowHelper.ApplyTheme(_onboarding, Theme);
        }
        _onboarding.GoTo(step);
        WindowHelper.BringToFront(_onboarding);
    }

    void ShowToast(StoredClip sc) => ShowToast(sc, force: false);

    void ShowToast(StoredClip sc, bool force)
    {
        Toast(force)?.Show(sc);
    }

    /// <summary>The toast window, created on first use; null when toasts are turned off.</summary>
    ToastWindow? Toast(bool force = false)
    {
        if (!Settings.ShowToasts && !force) return null;
        if (_toast is null)
        {
            _toast = new ToastWindow();
            WindowHelper.ApplyTheme(_toast, Theme);
        }
        return _toast;
    }

    /// <summary>The history above its icon. One that is there already gets the keys.</summary>
    public void ShowHistory()
    {
        if (History is { IsOpen: true }) History.TakeKeys();
        else History?.Toggle(_tray.Bounds());
    }

    /// <summary>The history opened or closed, in the corner where the toasts and the card for pasting in order are.</summary>
    public void HistoryMoved()
    {
        _queue?.HistoryMoved();
        _viewer?.HistoryMoved();
        _toast?.HistoryMoved();
    }

    /// <summary>The card for pasting in order came, went or changed its size. Toasts stay above it.</summary>
    public void QueueMoved() => _toast?.QueueMoved();

    /// <summary>What can stand in the corner above the tray: the history and the card for pasting in order.</summary>
    public IEnumerable<RectInt32> InTheCorner
    {
        get
        {
            if (History is { IsOpen: true } history) yield return history.Area;
            if (_queue is { AppWindow.IsVisible: true } queue) yield return WindowHelper.AreaOf(queue);
        }
    }

    void OnListChanged()
    {
        if (_queue is null && InOrder.Queue is not null)
        {
            _queue = new QueueWindow();
            WindowHelper.ApplyTheme(_queue, Theme);
        }
        _queue?.Refresh();
    }

    /// <summary>Inviter side of code pairing: a dialog in the Add-device window, or a small always-on-top window.</summary>
    void ShowPairPrompt(PairPrompt prompt) => ShowPairPrompt(prompt, preview: false);

    void ShowPairPrompt(PairPrompt prompt, bool preview)
    {
        if (_addDevice is not null && !preview) { WindowHelper.BringToFront(_addDevice); return; }
        if (_onboarding is not null && !preview) { WindowHelper.BringToFront(_onboarding); return; }
        _promptWindow?.Close();
        _promptWindow = new PairPromptWindow(prompt, preview);
        _promptWindow.Closed += (_, _) => _promptWindow = null;
        WindowHelper.ApplyTheme(_promptWindow, Theme);
        _promptWindow.Present();
    }

    void ShowTrayMenu(int x, int y)
    {
        if (History is { StaysOpen: false }) History.Hide();
        var paused = Settings.Paused;
        const uint pause = 10, list = 20;
        var choices = AppModel.PauseChoices;
        var queue = InOrder.Queue;
        var choice = _tray.ShowMenu(x, y,
        [
            new(0, Loc.Plain(Model.StatusLine), Enabled: false),
            new(0, null),
            new(1, Loc.Raw("Menu_Open")),
            // While a list is open, the way to its buttons with the keyboard. The first entry gives the focus to the card.
            queue is null ? new(7, Loc.Raw("QueueTitle"))
                : new(0, Loc.Raw("QueueTitle"), Submenu: new TrayIcon.MenuItem[]
                {
                    new(list, Loc.Plain(Loc.F("QueueProgress", queue.DoneCount, queue.Items.Count))),
                    new(0, null),
                    new(list + 1, Loc.Raw("QueueBack"), Enabled: queue.CanStepBack),
                    new(list + 2, Loc.Raw("QueueSkip"), Enabled: queue.Next is not null),
                    new(list + 3, Loc.Raw("QueueEnd")),
                }),
            new(2, Loc.Raw("AddDevice_Ellipsis")),
            paused ? new(3, Loc.Raw("Resume"))
                : new(0, Loc.Raw("PauseSyncing"), Submenu: choices.Select((c, i) => new TrayIcon.MenuItem(pause + (uint)i, Loc.Plain(c.Text))).ToList()),
            new(0, null),
            .. Updates.New is { } version ? new TrayIcon.MenuItem[] { new(8, Loc.Plain(Loc.F("UpdateTo", version))) } : [],
            new(6, Loc.Raw("Files_Title")),
            new(4, Loc.Raw("Settings_Ellipsis")),
            new(5, Loc.Raw("Quit")),
        ]);
        switch (choice)
        {
            case 1: ShowHistory(); break;
            case 2: ShowAddDevice(); break;
            case 3: Model.SetPaused(false); break;
            case 4: ShowSettings(); break;
            case 5: Quit(); break;
            case 6: ShowTransfers(); break;
            case 7: InOrder.Toggle(); break;
            case 8:
                // Like the button on that page (DESIGN.md §12.3).
                ShowSettings("general");
                _ = Updates.UpdateAsync();
                break;
            case list: _queue?.TakeFocus(); break;
            case > list:
                if (choice == list + 1) InOrder.Do((q, now) => q.StepBack(now));
                else if (choice == list + 2) InOrder.Do((q, now) => q.Skip(now));
                else InOrder.End();
                // Back to where the user was pasting.
                Native.SetForegroundWindow(FrontApp.Window);
                break;
            case >= pause: Model.PauseFor(choices[choice - pause].Time); break;
        }
    }

    void OnModelChanged(ModelChange change)
    {
        if (change.HasFlag(ModelChange.History)) Shortcuts.Follow(Model.History, Clock.NowMs());
        if (change.HasFlag(ModelChange.Settings)) UpdatePower(); // "Search text in images" may be on or off now
        if (change.HasFlag(ModelChange.Settings) && Model.IsLocked) CoverHistory();
        if (change.HasFlag(ModelChange.Online) || change.HasFlag(ModelChange.Members) || change.HasFlag(ModelChange.Settings) || change == ModelChange.All)
            UpdateTray();
        if (change.HasFlag(ModelChange.Prompt) && Model.PairPrompt is null) _promptWindow?.Dismissed();
    }

    void UpdateTray() => _tray.SetState("Nearclip — " + Model.StatusLine, Settings.Paused);

    // ------------------------------------------------------------------ shortcuts

    void OnHotKey(int id)
    {
        if (id is HotKeyService.History or HotKeyService.Back or HotKeyService.Leave) OnHistoryKeys(id);
        else if (id == HotKeyService.Queue) InOrder.Toggle();
        else if (Shortcuts.ClipOf(id) is { } clip) _ = PasteItemAsync(clip);
    }

    /// <summary>The modifier keys of the shortcut for the history are still down. They mean nothing else as long as that is so (DESIGN.md §12.5).</summary>
    public bool HoldsHistoryKeys => _hotkey.IsDown;

    /// <summary>The shortcut opens or closes the history. While its modifier keys stay down, it goes from item to item (DESIGN.md §12.5).</summary>
    void OnHistoryKeys(int id)
    {
        if (History is not { } history) return;
        if (id == HotKeyService.Leave) history.Hide();
        else if (_hotkey.IsHeld && history.IsOpen) history.Browse(id == HotKeyService.Back ? -1 : 1);
        else if (id == HotKeyService.History)
        {
            if (!history.ClosesNext)
            {
                // It takes a moment until the history is there. Alt that goes up alone in the app in front opens a menu, which would take what is pasted, and no window can come to the
                // front while one is open. So the keys are for Nearclip from now on.
                Native.SetForegroundWindow(_messages.Handle);
                _hotkey.Hold(HistoryKeys);
            }
            history.Toggle();
        }
        if (!history.IsOpen) KeepMenusClosed();
    }

    /// <summary>Whether nothing of Nearclip, Windows or another program uses these keys.</summary>
    /// <param name="item">The pinned item they are for, whose own keys do not count.</param>
    public bool AreFree(HotKey keys, ClipItem? item = null) =>
        keys != HistoryKeys && keys != Settings.QueueHotKey && !Shortcuts.IsUsed(keys, item) && _hotkey.IsFree(keys);

    /// <summary>The shortcut for the history. False: the keys are in use, and the old ones stay.</summary>
    public bool SetHistoryKeys(HotKey keys)
    {
        ResumeHotKeys();
        if (keys == HistoryKeys && HotKeyRegistered) return true;
        if ((keys != HistoryKeys && !AreFree(keys)) || !_hotkey.Register(HotKeyService.History, keys)) return false;
        (Settings.HotKeyModifiers, Settings.HotKeyKey) = (keys.Modifiers, keys.Key);
        Settings.Save();
        return true;
    }

    /// <summary>The shortcut for pasting in order, which can also be removed (DESIGN.md §9.1).</summary>
    public bool SetQueueKeys(HotKey keys)
    {
        ResumeHotKeys();
        if (keys == Settings.QueueHotKey && QueueKeysRegistered) return true;
        if (keys.IsSet && ((keys != Settings.QueueHotKey && !AreFree(keys)) || !_hotkey.Register(HotKeyService.Queue, keys))) return false;
        if (!keys.IsSet) _hotkey.Unregister(HotKeyService.Queue);
        Settings.QueueHotKey = keys;
        Settings.Save();
        return true;
    }

    /// <summary>While new keys are being pressed.</summary>
    public void SuspendHotKeys() => _hotkey.Suspend();

    public void ResumeHotKeys() => _hotkey.Resume();

    /// <summary>The shortcut of a pinned item (DESIGN.md §9.2): copies it like choosing it in the history, and pastes it into the app in
    /// front.</summary>
    async Task PasteItemAsync(string id)
    {
        if (Model.IsLocked)
        {
            if (History is { IsOpen: false }) History.Toggle();
            return;
        }
        if (Model.FindPinned(id) is not { } item) return;
        KeepMenusClosed();
        if (await InOrder.PasteFirstAsync(item, PasteInFrontAsync)) return;
        if (await Model.PutAsync(item, pastList: true)) await PasteInFrontAsync();
    }

    /// <summary>Copies something that was chosen in the history, closes its window, and pastes it where the user was (DESIGN.md §10.5). That app gets the keys
    /// at once: what the user presses next is for it.</summary>
    /// <param name="say">Shows for a moment that it is copied, when it is not pasted.</param>
    /// <param name="close">Leaves the window where it is when that stays open (§11.6).</param>
    public async Task TakeAsync(Func<Task<bool>> copy, bool pastes, Action say, Action close)
    {
        // What is chosen for a list for pasting in order waits there for its turn (§9.1).
        var isListed = InOrder.IsCollecting;
        if (!await copy()) return;
        var isSaid = !pastes && !isListed;
        if (isSaid) say();
        var read = Task.Delay(isSaid ? 450 : 0);
        // Held down, the key that chose it would go on in that app.
        await AreUpAsync([Native.VK_RETURN, .. Enumerable.Range('1', 9), .. Enumerable.Range(Native.VK_NUMPAD1, 9)]);
        Native.SetForegroundWindow(FrontApp.Window);
        if (Native.GetAsyncKeyState(Native.VK_MENU) < 0) KeepMenusClosed();
        await read;
        close();
        if (!pastes || isListed) return;
        // The app needs a moment to put the cursor back.
        await Task.Delay(120);
        await PasteInFrontAsync();
    }

    /// <summary>Alt or Win let go of without another key would open a menu in the app in front. This key means nothing.</summary>
    static void KeepMenusClosed() => Press(0xE8);

    /// <summary>Waits until none of these keys is down any more. False: that took too long.</summary>
    static async Task<bool> AreUpAsync(IReadOnlyList<int> keys)
    {
        for (var i = 0; keys.Any(k => Native.GetAsyncKeyState(k) < 0); i++)
        {
            if (i == 80) return false;
            await Task.Delay(10);
        }
        return true;
    }

    /// <summary>Presses Ctrl+V once the user has let go of the shortcut. False: that took too long, Windows does not let Nearclip press keys in that app, or the history, which
    /// stays open, still has them. Then a toast says that the item is copied.</summary>
    async Task<bool> PasteInFrontAsync()
    {
        var front = Native.GetForegroundWindow();
        var takes = !ShowsHistory(front) && !Native.HasMoreRights(front) &&
            await AreUpAsync([Native.VK_SHIFT, Native.VK_CONTROL, Native.VK_MENU, Native.VK_LWIN, Native.VK_RWIN]);
        if (takes) PressPaste();
        else SayCopied();
        return takes;
    }

    void SayCopied() => Toast(force: true)?.ShowDone(Loc.F("ShortcutCopied", "Ctrl+V"));

    /// <summary>Starts a fresh copy (after a language change) and quits this one.</summary>
    public void Restart(string args)
    {
        try { Process.Start(new ProcessStartInfo(Startup.ExePath, "--relaunch " + args) { UseShellExecute = false }); }
        catch (Exception e) { Log.Write("restart failed: " + e.Message); return; }
        Quit();
    }

    public void OpenUrl(Uri uri) => Open(uri);

    static bool Open(Uri uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            return true;
        }
        catch (Exception e)
        {
            // The message has the whole address in it.
            Log.Write("open link failed: " + ((e as Win32Exception)?.NativeErrorCode.ToString() ?? e.GetType().Name));
            return false;
        }
    }

    static void PressPaste() => Press(Native.VK_CONTROL, 'V');

    /// <summary>"Enter in Microsoft Edge", for the app in front (DESIGN.md §11.9). Null: it is Nearclip itself, the desktop or the taskbar, or Windows does not let Nearclip press
    /// keys there.</summary>
    public static string? EnterText()
    {
        var front = Native.GetForegroundWindow();
        var process = Native.ProcessOf(front);
        if (process == 0 || process == Environment.ProcessId || Native.ClassOf(front) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" ||
            Native.HasMoreRights(front)) return null;
        return SourceApp.Name(Native.ProcessPath(process)) is { } name ? Loc.F("CodeEnter", name) : Loc.S("CodeEnterHere");
    }

    /// <summary>Types the digits of a code into the app in front, with the number pad, which is the same on every keyboard. One after another, as many pages have a field for each.
    /// False: the user holds a key down for long, or has gone on to another window.</summary>
    public static async Task<bool> EnterAsync(string digits)
    {
        var front = Native.GetForegroundWindow();
        if (!await AreUpAsync([Native.VK_SHIFT, Native.VK_CONTROL, Native.VK_MENU, Native.VK_LWIN, Native.VK_RWIN])) return false;
        foreach (var digit in digits)
        {
            if (Native.GetForegroundWindow() != front) return false;
            Press(Native.VK_NUMPAD0 + digit - '0');
            await Task.Delay(20);
        }
        return true;
    }

    /// <summary>Presses keys together, and lets go of them the other way round.</summary>
    static void Press(params int[] keys)
    {
        var inputs = keys.Select(k => Key(k, 0)).Concat(keys.Reverse().Select(k => Key(k, Native.KEYEVENTF_KEYUP))).ToArray();
        Native.SendInput((uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>());

        static Native.INPUT Key(int code, uint flags) => new()
        {
            type = Native.INPUT_KEYBOARD,
            u = new Native.INPUTUNION { ki = new Native.KEYBDINPUT { wVk = (ushort)code, dwFlags = flags } },
        };
    }

    public void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        Log.Write("quitting");
        try
        {
            Settings.Save(); // the place of the settings window, when that is open
            Model.CommitDeletion();
            InOrder.End();
            _hotkey.Dispose();
            _tray.Dispose();
            Model.EndNearby();
            Node.Dispose();
            Discovery.Dispose(); // withdraws the DNS-SD advertisement and waits for Windows to confirm
            _messages.Dispose();
        }
        catch (Exception e) { Log.Write("shutdown: " + e.Message); }
        Application.Current.Exit();
        Environment.Exit(0);
    }
}
