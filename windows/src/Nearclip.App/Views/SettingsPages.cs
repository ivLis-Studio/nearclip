using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.System;
using Windows.UI.Core;

namespace Nearclip.App.Views;

/// <summary>Builds the settings pages (General, Devices, History window, Privacy, History, About) from Windows 11 setting cards.</summary>
internal sealed partial class SettingsPages
{
    readonly SettingsWindow _window;
    StackPanel? _members;
    StackPanel? _remote;
    TextBlock? _address, _firewallState, _clipCount, _pinCount, _storageFiles, _storageImages;
    Button? _firewallButton, _leaveButton, _clearButton, _deleteFiles, _checkButton;
    SettingsCard? _firewallCard, _selfCard, _pauseCard;
    ToggleSwitch? _pause;
    InfoBar? _restartBar;

    static AppHost Host => AppHost.Current;
    static AppModel Model => AppHost.Current.Model;
    static AppSettings S => AppHost.Current.Settings;

    public SettingsPages(SettingsWindow window) => _window = window;

    public void Detach() { }

    static Style St(string key) => Themed.Style(key);

    public FrameworkElement Build(string page) => page switch
    {
        "devices" => Devices(),
        "window" => HistoryWindow(),
        "privacy" => Privacy(),
        "history" => History(),
        "about" => About(),
        _ => General(),
    };

    public void OnModelChanged(string page, ModelChange change)
    {
        if (page == "devices" && (change & (ModelChange.Members | ModelChange.Online | ModelChange.Network | ModelChange.Identity | ModelChange.Settings | ModelChange.Battery)) != 0)
            RefreshDevices();
        if (page == "general" && (change & (ModelChange.Remote | ModelChange.Settings)) != 0) RefreshRemote();
        if (page == "general" && change.HasFlag(ModelChange.Settings))
        {
            RefreshPause();
            RefreshFolder();
        }
        if (page == "history" && (change & (ModelChange.History | ModelChange.Transfers)) != 0) RefreshCounts();
        if (page == "history" && (change & (ModelChange.Members | ModelChange.Online | ModelChange.Earlier)) != 0) RefreshEarlier();
        if (page == "history" && (change & (ModelChange.Members | ModelChange.Settings | ModelChange.FolderRules)) != 0) RefreshRules();
        if (page == "window" && change.HasFlag(ModelChange.Settings)) RefreshCardSize();
    }

    // ------------------------------------------------------------------ building blocks

    static StackPanel Page(string title)
    {
        var p = new StackPanel { Spacing = 4 };
        p.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["PageTitleStyle"], FontWeight = Loc.Strong });
        return p;
    }

    static TextBlock Section(string title) => new() { Text = title, Style = (Style)Application.Current.Resources["SectionHeaderStyle"], FontWeight = Loc.Strong };

    static SettingsCard Card(string glyph, string header, string description = "", object? content = null) =>
        new() { Glyph = glyph, Header = header, Description = description, Content = content };

    /// <summary>"On ◯" toggle like Windows Settings (label left of the switch).</summary>
    static StackPanel Toggle(bool value, Action<bool> changed, string name, bool enabled = true)
    {
        var label = new TextBlock { Text = Loc.S(value ? "On" : "Off"), VerticalAlignment = VerticalAlignment.Center, Style = St("TextSecondary") };
        var sw = BareSwitch.New(value);
        sw.IsEnabled = enabled;
        AutomationProperties.SetName(sw, name);
        sw.Toggled += (_, _) =>
        {
            label.Text = Loc.S(sw.IsOn ? "On" : "Off");
            changed(sw.IsOn);
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(label);
        row.Children.Add(sw);
        return row;
    }

    ContentDialog Dialog(string title, string body, string primary)
    {
        return new ContentDialog
        {
            XamlRoot = _window.DialogRoot,
            RequestedTheme = ((FrameworkElement)_window.Content).ActualTheme,
            Language = Loc.FontLanguage,
            Title = Emphasis.Title(title),
            Content = new TextBlock { Text = body, TextWrapping = TextWrapping.WrapWholeWords },
            PrimaryButtonText = primary,
            CloseButtonText = Loc.S("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
    }

    // ------------------------------------------------------------------ General

    FrameworkElement General()
    {
        var p = Page(Loc.S("Page_General"));
        p.Children.Add(Section(Loc.S("ThisPC")));
        var name = new TextBox { Text = Model.DeviceName, Width = 260, MaxLength = 64, IsSpellCheckEnabled = false };
        AutomationProperties.SetName(name, Loc.S("Gen_Name"));
        name.LostFocus += (_, _) => Model.Rename(name.Text);
        name.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) Model.Rename(name.Text); };
        p.Children.Add(Card("\uE7F4", Loc.S("Gen_Name"), Loc.S("Gen_NameBody"), name));

        p.Children.Add(Section(Loc.S("Gen_Sync")));
        // The switch also follows a pause that ends by itself; only the user pauses or resumes with it.
        var pause = Toggle(S.Paused, on => { if (on != S.Paused) Model.SetPaused(on); }, Loc.S("PauseSyncing"));
        _pause = pause.Children.OfType<ToggleSwitch>().First();
        _pauseCard = Card("\uE769", Loc.S("PauseSyncing"), "", pause);
        p.Children.Add(_pauseCard);
        RefreshPause();
        p.Children.Add(Card("\uE8C8", Loc.S("Gen_AutoApply"), Loc.S("Gen_AutoApplyBody"),
            Toggle(S.AutoApply, v => { S.AutoApply = v; Model.SaveSettings(); }, Loc.S("Gen_AutoApply"))));
        p.Children.Add(Card("\uE91B", Loc.S("Gen_SyncImages"), Loc.S("Gen_SyncImagesBody"), Toggle(S.SyncImages, Model.SetSyncImages, Loc.S("Gen_SyncImages"))));
        // Copied files (DESIGN.md §7.3, PROTOCOL.md §12.7).
        p.Children.Add(Card("\uE898", Loc.S("SendFiles_Title"), Loc.S("SendFiles_Body"),
            Toggle(S.SendCopiedFiles, v => { S.SendCopiedFiles = v; Model.SaveSettings(); }, Loc.S("SendFiles_Title"))));
        p.Children.Add(Card("\uE896", Loc.S("ReceiveFiles_Title"), Loc.S("ReceiveFiles_Body"),
            Toggle(S.ReceiveCopiedFiles, Model.SetReceiveCopiedFiles, Loc.S("ReceiveFiles_Title"))));
        p.Children.Add(FolderCard());
        // Links and photos (DESIGN.md §8.1, §8.8).
        p.Children.Add(Card("\uE8A7", Loc.S("SettingOpenLinks"), Loc.S("SettingOpenLinksInfo"), Toggle(S.OpenLinks, Model.SetOpenLinks, Loc.S("SettingOpenLinks"))));
        p.Children.Add(Card("\uE707", Loc.S("SettingPhotoLocation"), Loc.S("SettingPhotoLocationInfo"),
            Toggle(S.RemovePhotoLocation, Model.SetRemovePhotoLocation, Loc.S("SettingPhotoLocation"))));
        p.Children.Add(Card("\uE71B", Loc.S("SettingCleanLinks"), Loc.S("SettingCleanLinksInfo"),
            Toggle(S.CleanLinks, v => { S.CleanLinks = v; Model.SaveSettings(); }, Loc.S("SettingCleanLinks"))));
        AddReceiveLimits(p);

        if (Model.RemoteAvailable)
        {
            p.Children.Add(Section(Loc.S("Remote_Section")));
            p.Children.Add(Card("\uE774", Loc.S("Remote_Toggle"), Loc.S("Remote_Body"),
                Toggle(S.RemoteEnabled, v => Model.SetRemoteEnabled(v), Loc.S("Remote_Toggle"))));
            _remote = new StackPanel { Spacing = 4 };
            p.Children.Add(_remote);
            RefreshRemote();
        }

        p.Children.Add(Section("Windows"));
        p.Children.Add(Card("\uE7E8", Loc.S("Gen_OpenAtLogin"), Loc.S("Gen_OpenAtLoginBody"), Toggle(Startup.IsEnabled, v => Startup.Set(v), Loc.S("Gen_OpenAtLogin"))));
        p.Children.Add(ShortcutCard("\uE765", Loc.S("Gen_Shortcut"), Loc.S("Gen_ShortcutBody"), () => Host.HistoryKeys, () => Host.HotKeyRegistered, Host.SetHistoryKeys));
        p.Children.Add(ShortcutCard("\uE8FD", Loc.S("QueueShortcut"), Loc.S("QueueShortcutInfo"), () => S.QueueHotKey, () => Host.QueueKeysRegistered, Host.SetQueueKeys, removable: true));
        p.Children.Add(Card("\uEA8F", Loc.S("Gen_Toasts"), Loc.S("Gen_ToastsBody"),
            Toggle(S.ShowToasts, v => { S.ShowToasts = v; Model.SaveSettings(); }, Loc.S("Gen_Toasts"))));

        p.Children.Add(Section(Loc.S("Gen_Appearance")));
        var theme = new ComboBox { MinWidth = 220 };
        theme.Items.Add(Loc.S("Gen_ThemeSystem"));
        theme.Items.Add(Loc.S("Gen_ThemeLight"));
        theme.Items.Add(Loc.S("Gen_ThemeDark"));
        theme.SelectedIndex = S.Theme switch { "light" => 1, "dark" => 2, _ => 0 };
        AutomationProperties.SetName(theme, Loc.S("Gen_Theme"));
        theme.SelectionChanged += (_, _) =>
        {
            S.Theme = theme.SelectedIndex switch { 1 => "light", 2 => "dark", _ => "system" };
            Model.SaveSettings();
            Host.ApplyTheme();
        };
        p.Children.Add(Card("\uE790", Loc.S("Gen_Theme"), "", theme));
        var lang = new ComboBox { MinWidth = 220 };
        lang.Items.Add(Loc.S("Gen_LangSystem"));
        // Each language in its own name; the codes match Strings\<code>\Resources.resw.
        (string Code, string Name)[] languages =
        [
            ("en-US", "English"), ("ko-KR", "한국어"), ("ja-JP", "日本語"), ("zh-Hans", "简体中文"),
            ("zh-Hant", "繁體中文"), ("es-ES", "Español"), ("de-DE", "Deutsch"),
        ];
        foreach (var (code, label) in languages) lang.Items.Add(new ComboBoxItem { Content = label, Language = code });
        lang.SelectedIndex = Array.FindIndex(languages, l => l.Code == S.Language) + 1;
        AutomationProperties.SetName(lang, Loc.S("Gen_Language"));
        _restartBar = new InfoBar { IsClosable = false, IsOpen = false, Severity = InfoBarSeverity.Informational, Message = Loc.S("Gen_RestartNeeded"), Margin = new Thickness(0, 4, 0, 0) };
        var restart = new Button { Content = Loc.S("Gen_RestartNow") };
        restart.Click += (_, _) => Host.Restart("--show settings:general");
        _restartBar.ActionButton = restart;
        lang.SelectionChanged += (_, _) =>
        {
            S.Language = lang.SelectedIndex > 0 ? languages[lang.SelectedIndex - 1].Code : "";
            Model.SaveSettings();
            _restartBar.IsOpen = true;
        };
        p.Children.Add(Card("\uF2B7", Loc.S("Gen_Language"), "", lang));
        p.Children.Add(_restartBar);
        return p;
    }

    /// <summary>A shortcut that works in every app. A click on the button takes new keys.</summary>
    /// <param name="works">Whether Windows gave Nearclip the current keys.</param>
    /// <param name="set">False: the new ones are in use.</param>
    static SettingsCard ShortcutCard(string glyph, string title, string info, Func<HotKey> current, Func<bool> works, Func<HotKey, bool> set, bool removable = false)
    {
        var button = new Button { MinWidth = 160 };
        // Removing it is a button at the end of the field, so that the fields of all shortcuts line up.
        var remove = new Button
        {
            Style = (Style)Application.Current.Resources["SubtleIconButton"], Content = new FontIcon { Glyph = "\uE711", FontSize = 12 },
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 1, 0),
        };
        if (removable) button.Padding = new Thickness(34, 5, 34, 6);
        AutomationProperties.SetName(remove, Loc.S("ShortcutRemove") + ", " + title);
        ToolTipService.SetToolTip(remove, Loc.S("ShortcutRemove"));
        var content = new Grid();
        content.Children.Add(button);
        content.Children.Add(remove);
        var card = Card(glyph, title, "", content);
        void Show(bool free)
        {
            button.Content = current().IsSet ? current().ToString() : Loc.S("ShortcutSet");
            AutomationProperties.SetName(button, title + ", " + button.Content);
            remove.Visibility = removable && current().IsSet ? Visibility.Visible : Visibility.Collapsed;
            card.Description = free ? info : Loc.S("Gen_ShortcutTaken");
        }
        Show(works() || !current().IsSet);
        var recording = false;
        button.Click += (_, _) =>
        {
            recording = true;
            Host.SuspendHotKeys();
            button.Content = Loc.S("Gen_TypeShortcut");
        };
        remove.Click += (_, _) => Show(set(default));
        void Stop()
        {
            if (!recording) return;
            recording = false;
            Host.ResumeHotKeys();
            Show(works() || !current().IsSet);
        }
        button.LostFocus += (_, _) => Stop();
        button.PreviewKeyDown += (_, e) =>
        {
            if (!recording) return;
            e.Handled = true;
            if (e.Key == VirtualKey.Escape) { Stop(); return; }
            var keys = ShortcutInput.Read(e.Key);
            if (!keys.IsSet)
            {
                button.Content = ShortcutInput.Incomplete(keys);
                return;
            }
            if (!ShortcutInput.HasModifier(keys)) return;
            recording = false;
            Show(set(keys));
        };
        return card;
    }

    /// <summary>A pause that ends by itself says when (DESIGN.md §8.4).</summary>
    void RefreshPause()
    {
        if (_pause is null || _pauseCard is null) return;
        _pause.IsOn = S.Paused;
        _pauseCard.Description = Model.IsPausedForAWhile ? Model.PausedText : Loc.S("Gen_PauseBody");
    }

    /// <summary>Remote-connection status and actions (DESIGN.md §4.7).</summary>
    void RefreshRemote()
    {
        if (_remote is null) return;
        _remote.Children.Clear();
        if (!S.RemoteEnabled) return;
        var st = Model.Tailnet;
        string title;
        var description = "";
        var tone = "IconSecondary";
        var busy = false;
        Button? action = null;
        var signOut = false;
        if (S.Paused)
        {
            // Pausing stops the remote connection with everything else; it starts again when syncing resumes.
            title = Loc.S("Remote_Paused");
            description = Loc.S("Remote_PausedHint");
        }
        else if (st.IsRunning)
        {
            title = st.Account is { Length: > 0 } acct ? Loc.F("Remote_OnAccount", acct) : Loc.S("Remote_On");
            description = (st.Ip is { } ip ? Loc.F("Remote_ThisDevice", ip) + "\n" : "") + Loc.S("Remote_Hint");
            tone = "IconOnline";
            signOut = true;
        }
        else if (st.State == "needsLogin")
        {
            title = Loc.S(Model.TailnetSigningIn ? "Remote_Waiting" : "Remote_NeedsLogin");
            tone = "IconWarning";
            busy = Model.TailnetSigningIn;
            action = new Button { Content = Loc.S("Remote_SignIn"), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            action.Click += async (_, _) => await Model.SignInToTailscaleAsync();
        }
        else if (st.State == "needsApproval")
        {
            title = Loc.S("Remote_NeedsApproval");
            tone = "IconWarning";
            signOut = true;
        }
        else if (st.State == "error")
        {
            title = Loc.F("Remote_Error", st.Error ?? "");
            tone = "IconError";
            action = new Button { Content = Loc.S("Remote_Retry") };
            action.Click += (_, _) => Model.RetryRemote();
        }
        else
        {
            title = Loc.S("Remote_Starting");
            busy = true;
        }
        if (signOut)
        {
            action = new Button { Content = Loc.S("Remote_SignOut") };
            action.Click += (_, _) => Model.SignOutOfTailscale();
        }
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        if (busy) content.Children.Add(new ProgressRing { IsActive = true, Width = 18, Height = 18 });
        if (action is not null) content.Children.Add(action);
        var card = Card("\uE774", title, description, content);
        card.GlyphStyle = St(tone);
        AutomationProperties.SetAutomationId(card, "remote.status");
        _remote.Children.Add(card);
    }

    // ------------------------------------------------------------------ Devices

    FrameworkElement Devices()
    {
        var p = Page(Loc.S("Page_Devices"));
        p.Children.Add(Section(Loc.S("ThisPC")));
        var rename = new Button { Content = Loc.S("Rename_Ellipsis") };
        rename.Click += async (_, _) =>
        {
            var box = new TextBox { Text = Model.DeviceName, MaxLength = 64, SelectionStart = 0, SelectionLength = Model.DeviceName.Length, IsSpellCheckEnabled = false };
            var d = Dialog(Loc.S("Rename_Title"), "", Loc.S("Rename"));
            d.Content = box;
            d.DefaultButton = ContentDialogButton.Primary;
            if (await d.ShowAsync() == ContentDialogResult.Primary) Model.Rename(box.Text);
        };
        _selfCard = Card("\uE7F4", Model.DeviceName, "", rename);
        p.Children.Add(_selfCard);
        _address = new TextBlock { IsTextSelectionEnabled = true, Style = St("TextSecondary"), VerticalAlignment = VerticalAlignment.Center };
        p.Children.Add(Card("\uE968", Loc.S("Dev_Address"), Loc.S("Dev_AddressBody"), _address));
        _firewallState = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = Loc.Strong };
        _firewallButton = new Button { Content = Loc.S("Firewall_Allow"), Visibility = Visibility.Collapsed };
        _firewallButton.Click += async (_, _) =>
        {
            _firewallButton.IsEnabled = false;
            await Task.Run(() => Firewall.RequestAllow(Startup.ExePath));
            _firewallButton.IsEnabled = true;
            await RefreshFirewall();
        };
        var fw = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        fw.Children.Add(_firewallState);
        fw.Children.Add(_firewallButton);
        _firewallCard = Card("\uEA18", Loc.S("Firewall_Title"), Loc.S("Firewall_Body"), fw);
        p.Children.Add(_firewallCard);
        p.Children.Add(RuleCard());

        var header = new Grid { Margin = new Thickness(0, 22, 0, 6) };
        header.Children.Add(new TextBlock
        {
            Text = Loc.S("MyDevices"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], FontWeight = Loc.Strong,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 0, 0),
        });
        var add = new Button { Style = (Style)Application.Current.Resources["AccentButtonStyle"], HorizontalAlignment = HorizontalAlignment.Right };
        var addContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        addContent.Children.Add(new FontIcon { Glyph = "\uE710", FontSize = 12 });
        addContent.Children.Add(new TextBlock { Text = Loc.S("AddDevice_Ellipsis") });
        add.Content = addContent;
        add.Click += (_, _) => Host.ShowAddDevice();
        header.Children.Add(add);
        p.Children.Add(header);
        _members = new StackPanel { Spacing = 4 };
        p.Children.Add(_members);
        p.Children.Add(NearbyCards());
        _checkButton = new Button { Content = Loc.S("CheckTitle"), Margin = new Thickness(0, 8, 0, 0) };
        _checkButton.Click += (_, _) => _ = CheckConnectionAsync();
        p.Children.Add(_checkButton);

        p.Children.Add(Section(Loc.S("Advanced")));
        _leaveButton = new Button { Content = Loc.S("Dev_LeaveButton") };
        _leaveButton.Click += async (_, _) =>
        {
            var d = Dialog(Loc.S("Dev_LeaveConfirmTitle"), Loc.S("Dev_LeaveConfirmBody"), Loc.S("Dev_Leave"));
            if (await d.ShowAsync() == ContentDialogResult.Primary) Model.LeaveGroup();
        };
        p.Children.Add(Card("\uE89B", Loc.S("Dev_LeaveTitle"), Loc.S("Dev_LeaveBody"), _leaveButton));
        RefreshDevices();
        _ = RefreshFirewall();
        return p;
    }

    void RefreshDevices()
    {
        if (_members is null) return;
        if (_selfCard is not null)
        {
            _selfCard.Header = Model.DeviceName + "  ·  " + Loc.S("ThisPC");
            var me = Model.Me;
            _selfCard.Description = "Windows PC" + (me?.Model is { Length: > 0 } m ? " · " + m : "");
        }
        RefreshRuleCard();
        RefreshNearby();
        if (_address is not null)
        {
            var addr = Model.Addresses.FirstOrDefault();
            _address.Text = addr is not null && Model.Port > 0 ? Loc.F("Add_Address", addr, Model.Port) : (S.Paused ? Model.PausedText : "—");
        }
        _members.Children.Clear();
        var others = Model.OtherMembers.OrderBy(m => Model.IsOnline(m.Id) ? 0 : 1).ThenBy(m => m.AddedAt).ToList();
        if (others.Count == 0)
        {
            _members.Children.Add(Card("\uE8EA", Loc.S("Dev_EmptyTitle"), Loc.S("Dev_EmptyBody")));
        }
        foreach (var m in others) _members.Children.Add(MemberRow(m));
        if (Model.SuggestsRemote)
        {
            var link = new HyperlinkButton { Content = Loc.S("Remote_Suggest"), Margin = new Thickness(0, 4, 0, 0) };
            link.Click += (_, _) => _window.Navigate("general");
            _members.Children.Add(link);
        }
        if (_leaveButton is not null) _leaveButton.IsEnabled = others.Count > 0;
        if (_checkButton is not null) _checkButton.IsEnabled = others.Count > 0;
    }

    async Task CheckConnectionAsync()
    {
        await ConnectionCheckDialog.ShowAsync(_window.DialogRoot, ((FrameworkElement)_window.Content).ActualTheme, () =>
        {
            _window.Navigate("general");
            _window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _remote?.StartBringIntoView());
        });
        await RefreshFirewall(); // it may be allowed now
    }

    FrameworkElement MemberRow(MemberRecord m)
    {
        var online = Model.IsOnline(m.Id) && !S.Paused;
        var g = new Grid { Padding = new Thickness(16, 12, 10, 12), ColumnSpacing = 14, MinHeight = 64 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(8), Style = St(online ? "TileIris" : "TileSubtle") };
        tile.Child = new FontIcon { Glyph = Format.PlatformGlyph(m.Platform, m.Model), FontSize = 17, FontFamily = (FontFamily)Application.Current.Resources["Icons"], Style = St(online ? "IconIris" : "IconSecondary") };
        g.Children.Add(tile);
        // A member that missed a key change or uses another key (PROTOCOL.md §12.8, DESIGN.md §7.2).
        var repair = Model.Repair.GetValueOrDefault(m.Id);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        text.Children.Add(new TextBlock { Text = m.Name.Length > 0 ? m.Name : Format.PlatformName(m.Platform, m.Model), FontWeight = Loc.Strong, TextTrimming = TextTrimming.CharacterEllipsis });
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        status.Children.Add(new Ellipse { Width = 7, Height = 7, Style = St(repair is not null ? "DotWarning" : online ? "DotOnline" : "DotOffline"), VerticalAlignment = VerticalAlignment.Center });
        var statusText = repair is not null ? Loc.S("Repair_Title")
            : online ? Model.ConnectionText(m.Id) : Format.LastSeen(Model.LastSeen.TryGetValue(m.Id, out var seen) ? seen : null);
        // Its battery (DESIGN.md §8.7).
        var battery = online && repair is null ? Model.Batteries.GetValueOrDefault(m.Id) : null;
        var level = battery is null ? "" : "· " + battery.Level + "%";
        var remote = online && Model.Route(m.Id) == PeerRoute.Remote;
        status.Children.Add(new TextBlock
        {
            Text = remote || battery is null ? statusText : statusText + " " + level, FontSize = 12, Style = St(repair is not null ? "TextWarning" : "TextSecondary"),
        });
        if (remote)
        {
            status.Children.Add(new FontIcon { Glyph = "\uE774", FontSize = 11, Style = St("IconOnline"), VerticalAlignment = VerticalAlignment.Center });
            if (battery is not null) status.Children.Add(new TextBlock { Text = level, FontSize = 12, Style = St("TextSecondary") });
        }
        if (battery is not null)
        {
            status.Children.Add(new FontIcon { Glyph = Format.BatteryGlyph(battery), FontSize = 14, Style = St("IconSecondary"), VerticalAlignment = VerticalAlignment.Center });
            statusText += ", " + Format.BatteryText(battery);
        }
        text.Children.Add(status);
        // What it gets, when that is not everything (DESIGN.md §9.12).
        if (Model.RuleText(m.Id, m.Platform) is { } rule)
        {
            text.Children.Add(new TextBlock { Text = rule, FontSize = 12, Style = St("TextSecondary"), TextWrapping = TextWrapping.Wrap });
            statusText += ", " + rule;
        }
        if (repair is not null)
        {
            text.Children.Add(new TextBlock
            {
                Text = Loc.S(repair == "mismatch" ? "Repair_Mismatch" : "Repair_Rekey"), FontSize = 12, TextWrapping = TextWrapping.WrapWholeWords,
                Style = St("TextSecondary"),
            });
            tile.Style = St("TileSubtle");
            ((FontIcon)tile.Child).Style = St("IconWarning");
        }
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        if (repair is not null)
        {
            var again = new Button { Content = Loc.S("Repair_Button"), VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            again.Click += (_, _) => Host.ShowAddDevice();
            Grid.SetColumn(again, 2);
            g.Children.Add(again);
        }
        else
        {
            var platform = new TextBlock { Text = Format.PlatformName(m.Platform, m.Model), FontSize = 12, Style = St("TextTertiary"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(platform, 2);
            g.Children.Add(platform);
        }
        var more = new Button { Style = (Style)Application.Current.Resources["SubtleIconButton"], Content = new FontIcon { Glyph = "\uE712", FontSize = 14 } };
        AutomationProperties.SetName(more, Loc.S("More") + " " + m.Name);
        var menu = new MenuFlyout();
        var sync = new MenuFlyoutItem { Text = Loc.S("SyncSettings_Title"), Icon = new FontIcon { Glyph = "\uE713" } };
        sync.Click += (_, _) => _ = EditSyncAsync(m);
        menu.Items.Add(sync);
        if (!online)
        {
            var check = new MenuFlyoutItem { Text = Loc.S("CheckTitle"), Icon = new FontIcon { Glyph = "\uE9D9" } };
            check.Click += (_, _) => _ = CheckConnectionAsync();
            menu.Items.Add(check);
        }
        var remove = new MenuFlyoutItem { Text = Loc.S("Remove_Ellipsis"), Icon = new FontIcon { Glyph = "\uE738" } };
        remove.Click += async (_, _) =>
        {
            var d = Dialog(Loc.F("Remove_Title", m.Name), Loc.S("Remove_Body"), Loc.S("Remove"));
            if (await d.ShowAsync() == ContentDialogResult.Primary) Model.Remove(m);
        };
        menu.Items.Add(remove);
        more.Flyout = menu;
        Grid.SetColumn(more, 3);
        g.Children.Add(more);
        AutomationProperties.SetName(g, $"{m.Name}, {statusText}, {(repair is null ? Format.PlatformName(m.Platform, m.Model) : Loc.S(repair == "mismatch" ? "Repair_Mismatch" : "Repair_Rekey"))}");
        return new Border { Child = g, CornerRadius = new CornerRadius(4), Style = St("CardBorder"), ContextFlyout = menu };
    }

    async Task RefreshFirewall()
    {
        var status = await Task.Run(() => Firewall.Check(Startup.ExePath));
        if (_firewallState is null || _firewallButton is null || _firewallCard is null) return;
        var (text, style, showButton) = status.State switch
        {
            Firewall.State.Allowed => (Loc.S("Allowed"), "TextOnline", false),
            Firewall.State.Off => (Loc.S("Firewall_Off"), "TextOnline", false),
            Firewall.State.Blocked => (Loc.S("Firewall_Blocked"), "TextWarning", true),
            Firewall.State.NotAllowedYet => (Loc.S("Firewall_NotYet"), "TextWarning", true),
            _ => (Loc.S("Firewall_AskedWhenNeeded"), "TextSecondary", false),
        };
        if (style == "TextOnline") Emphasis.Check(_firewallState, text);
        else _firewallState.Text = text;
        _firewallState.Style = St(style);
        _firewallButton.Visibility = showButton ? Visibility.Visible : Visibility.Collapsed;
        _firewallCard.Description = Firewall.Describe(status);
    }

    // ------------------------------------------------------------------ Privacy

    FrameworkElement Privacy()
    {
        var p = Page(Loc.S("Page_Privacy"));
        // Sensitive text and App lock (DESIGN.md §7.3).
        var clear = Toggle(S.ClearSensitive, v => { S.ClearSensitive = v; Model.SaveSettings(); }, Loc.S("SettingClearSensitive"), enabled: S.DetectSensitive);
        p.Children.Add(Card("\uED1A", Loc.S("Detect_Title"), Loc.S("Detect_Body"),
            Toggle(S.DetectSensitive, v =>
            {
                S.DetectSensitive = v;
                Model.SaveSettings();
                clear.Children.OfType<ToggleSwitch>().First().IsEnabled = v;
            }, Loc.S("Detect_Title"))));
        // Nothing is found to clear while that is off (DESIGN.md §9.18).
        p.Children.Add(Card("\uE75C", Loc.S("SettingClearSensitive"), Loc.S("SettingClearSensitiveInfo"), clear));
        p.Children.Add(Card("\uE7F4", Loc.S("SettingHideCapture"), Loc.S("SettingHideCaptureInfo"),
            Toggle(S.HideInCapture, Host.SetHideInCapture, Loc.S("SettingHideCapture"))));
        p.Children.Add(AppLockCards());
        p.Children.Add(Section(Loc.S("Priv_PasswordManagers")));
        p.Children.Add(Card("\uE8D7", Loc.S("Priv_Skip"), Loc.S("Priv_SkipBody"), Toggle(true, _ => { }, Loc.S("Priv_Skip"), enabled: false)));
        p.Children.Add(Section(Loc.S("Priv_Ignore")));
        var list = new StackPanel { Spacing = 4 };
        void Rebuild()
        {
            list.Children.Clear();
            foreach (var app in S.IgnoredApps.ToList())
            {
                var remove = new Button { Style = (Style)Application.Current.Resources["SubtleIconButton"], Content = new FontIcon { Glyph = "\uE738", FontSize = 13 } };
                AutomationProperties.SetName(remove, Loc.S("Remove") + " " + app);
                ToolTipService.SetToolTip(remove, Loc.S("Remove"));
                remove.Click += (_, _) =>
                {
                    S.IgnoredApps.Remove(app);
                    Model.SaveSettings();
                    Rebuild();
                };
                list.Children.Add(Card("\uECAA", System.IO.Path.GetFileNameWithoutExtension(app), app, remove));
            }
            var add = new Button { Margin = new Thickness(0, 6, 0, 0) };
            var addContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            addContent.Children.Add(new FontIcon { Glyph = "\uE710", FontSize = 12 });
            addContent.Children.Add(new TextBlock { Text = Loc.S("Priv_AddApp") });
            add.Content = addContent;
            add.Click += async (_, _) =>
            {
                var picker = new Windows.Storage.Pickers.FileOpenPicker();
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHelper.Hwnd(_window));
                picker.FileTypeFilter.Add(".exe");
                picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder;
                var file = await picker.PickSingleFileAsync();
                if (file is null || S.IgnoredApps.Contains(file.Name, StringComparer.OrdinalIgnoreCase)) return;
                S.IgnoredApps.Add(file.Name);
                Model.SaveSettings();
                Rebuild();
            };
            list.Children.Add(add);
        }
        Rebuild();
        p.Children.Add(list);
        p.Children.Add(Section(Loc.S("Priv_Encryption")));
        p.Children.Add(Card("\uE72E", Loc.S("Onb_E2eTitle"), Loc.S("Priv_EncryptionBody")));
        return p;
    }

    /// <summary>"App lock" with Windows Hello and "Lock after"; the switch is off and disabled until Windows Hello is set up.</summary>
    FrameworkElement AppLockCards()
    {
        var panel = new StackPanel { Spacing = 4 };
        var label = new TextBlock { Text = Loc.S(S.AppLock ? "On" : "Off"), VerticalAlignment = VerticalAlignment.Center, Style = St("TextSecondary") };
        var sw = BareSwitch.New(S.AppLock);
        sw.IsEnabled = false;
        AutomationProperties.SetName(sw, Loc.S("Lock_Title"));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(label);
        row.Children.Add(sw);
        var card = Card("\uE72E", Loc.S("Lock_Title"), Loc.S("Lock_Body"), row);
        panel.Children.Add(card);
        int[] minutes = [0, 1, 5, 15, 60];
        var after = new ComboBox { MinWidth = 180, IsEnabled = S.AppLock };
        foreach (var key in new[] { "Lock_Immediately", "Lock_1Min", "Lock_5Min", "Lock_15Min", "Lock_1Hour" }) after.Items.Add(Loc.S(key));
        after.SelectedIndex = Math.Max(0, Array.IndexOf(minutes, S.LockAfterMinutes));
        AutomationProperties.SetName(after, Loc.S("Lock_After"));
        after.SelectionChanged += (_, _) =>
        {
            S.LockAfterMinutes = minutes[Math.Max(0, after.SelectedIndex)];
            Model.SaveSettings();
        };
        panel.Children.Add(Card("\uE823", Loc.S("Lock_After"), "", after));
        var applying = false;
        sw.Toggled += async (_, _) =>
        {
            if (applying) return;
            var wanted = sw.IsOn;
            sw.IsEnabled = false;
            var done = await Model.SetAppLockAsync(wanted, WindowHelper.Hwnd(_window));
            if (!done)
            {
                applying = true;
                sw.IsOn = S.AppLock;
                applying = false;
            }
            sw.IsEnabled = true;
            label.Text = Loc.S(S.AppLock ? "On" : "Off");
            after.IsEnabled = S.AppLock;
        };
        _ = CheckHelloAsync();
        return panel;

        async Task CheckHelloAsync()
        {
            var available = await AppLock.IsAvailableAsync();
            // Without Windows Hello the switch cannot be turned on (it can still be turned off).
            sw.IsEnabled = available || S.AppLock;
            if (!available) card.Description = Loc.S("Lock_SetUp");
        }
    }

    // ------------------------------------------------------------------ History

    FrameworkElement History()
    {
        var p = Page(Loc.S("Page_History"));
        p.Children.Add(EarlierCard());
        p.Children.Add(Section(Loc.S("Page_History")));
        p.Children.Add(Card("\uE81C", Loc.S("RetentionText"), Loc.S("Hist_KeepBody"),
            Retention(Loc.S("RetentionText"), Model.RetentionText, days => Model.SetRetention(days, Model.RetentionImages))));
        p.Children.Add(Card("\uE91B", Loc.S("RetentionImages"), "",
            Retention(Loc.S("RetentionImages"), Model.RetentionImages, days => Model.SetRetention(Model.RetentionText, days))));
        p.Children.Add(Card("\uE721", Loc.S("SettingImageSearch"), Loc.S("SettingImageSearchInfo"),
            Toggle(S.SearchImages, Model.SetSearchImages, Loc.S("SettingImageSearch"))));
        _clipCount = new TextBlock { Style = St("TextSecondary") };
        _pinCount = new TextBlock { Style = St("TextSecondary") };
        p.Children.Add(Card("\uE8C8", Loc.S("Hist_Clips"), "", _clipCount));
        p.Children.Add(Card("\uE840", Loc.S("Section_Pinned"), "", _pinCount));
        AddRules(p);
        AddBackup(p);
        p.Children.Add(Section(Loc.S("Hist_ClearSection")));
        _clearButton = new Button { Content = Loc.S("Hist_ClearButton") };
        _clearButton.Click += async (_, _) =>
        {
            var d = Dialog(Loc.S("Hist_ClearConfirmTitle"), Loc.S("Hist_ClearConfirmBody"), Loc.S("Hist_ClearConfirm"));
            if (await d.ShowAsync() == ContentDialogResult.Primary) Model.ClearHistory();
        };
        p.Children.Add(Card("\uE74D", Loc.S("Hist_Clear"), Loc.S("Hist_ClearBody"), _clearButton));

        // Storage on this PC (DESIGN.md §7.3, PROTOCOL.md §12.9).
        p.Children.Add(Section(Loc.S("Storage_Title")));
        _storageFiles = new TextBlock { Style = St("TextSecondary"), VerticalAlignment = VerticalAlignment.Center };
        _deleteFiles = new Button { Content = Loc.S("Storage_DeleteButton") };
        _deleteFiles.Click += async (_, _) =>
        {
            var d = Dialog("", Loc.S("Storage_DeleteConfirm"), Loc.S("Delete"));
            d.Title = null;
            if (await d.ShowAsync() != ContentDialogResult.Primary) return;
            Model.DeleteReceivedFiles();
            RefreshCounts();
        };
        var files = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        files.Children.Add(_storageFiles);
        files.Children.Add(_deleteFiles);
        p.Children.Add(Card("\uE8B7", Loc.S("Storage_Files"), "", files));
        _storageImages = new TextBlock { Style = St("TextSecondary") };
        p.Children.Add(Card("\uE91B", Loc.S("Storage_Images"), "", _storageImages));
        RefreshCounts();
        return p;
    }

    /// <summary>How long to keep something: a day, a week, a month or forever (DESIGN.md §9.10).</summary>
    static ComboBox Retention(string name, int current, Action<int> changed)
    {
        int[] days = [1, 7, 30, 0];
        var keep = new ComboBox { MinWidth = 180 };
        foreach (var key in new[] { "Hist_1Day", "Hist_7Days", "Hist_30Days", "Hist_Forever" }) keep.Items.Add(Loc.S(key));
        keep.SelectedIndex = Math.Max(0, Array.IndexOf(days, current));
        AutomationProperties.SetName(keep, name);
        keep.SelectionChanged += (_, _) => changed(days[Math.Max(0, keep.SelectedIndex)]);
        return keep;
    }

    void RefreshCounts()
    {
        if (_clipCount is null || _pinCount is null || _clearButton is null) return;
        _clipCount.Text = Model.Items.Count.ToString("N0");
        _pinCount.Text = Model.History.PinnedCount.ToString("N0");
        _clearButton.IsEnabled = Model.Items.Count > 0;
        if (_storageFiles is null || _storageImages is null || _deleteFiles is null) return;
        var usage = Model.Usage();
        _storageFiles.Text = Loc.F("Storage_FilesValue", usage.Files.ToString("N0"), Format.Bytes(usage.FileBytes));
        _storageImages.Text = Loc.F("Storage_ImagesValue", usage.Images.ToString("N0"), Format.Bytes(usage.ImageBytes));
        _deleteFiles.IsEnabled = usage.Files > 0;
    }

    // ------------------------------------------------------------------ About

    static FrameworkElement About()
    {
        var p = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 36, 0, 0) };
        p.Children.Add(new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/win-256.png")), Width = 96, Height = 96 });
        p.Children.Add(new TextBlock { Text = "Nearclip", FontSize = 28, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
        p.Children.Add(new TextBlock { Text = Loc.S("Tagline"), FontSize = 16, Style = St("TextSecondary"), HorizontalAlignment = HorizontalAlignment.Center });
        p.Children.Add(new TextBlock { Text = Loc.F("About_Version", AppHost.AppVersion), Style = St("TextTertiary"), HorizontalAlignment = HorizontalAlignment.Center });
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 8) };
        foreach (var (glyph, text) in new[] { ("\uE8AB", Loc.S("About_Direct")), ("\uE72E", Loc.S("Onb_E2eTitle")) })
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            chip.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13, Style = St("IconIris") });
            chip.Children.Add(new TextBlock { Text = text, FontSize = 13 });
            chips.Children.Add(new Border { Child = chip, Padding = new Thickness(12, 6, 12, 6), CornerRadius = new CornerRadius(14), Style = St("ChipIris") });
        }
        p.Children.Add(chips);
        var licenses = new StackPanel { Spacing = 4, MinWidth = 420 };
        licenses.Children.Add(new TextBlock
        {
            Text = Loc.S("About_OpenSource"), Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], FontWeight = Loc.Strong, Margin = new Thickness(1, 12, 0, 4),
        });
        foreach (var (name, license) in new[] { ("Windows App SDK / WinUI 3", "MIT"), (".NET", "MIT"), ("QRCoder", "MIT"),
                     ("ZXing.Net", "Apache-2.0"), ("Tailscale (tsnet)", "BSD-3-Clause"), ("wireguard-go", "MIT"), ("gVisor", "Apache-2.0"), ("Go, golang.org/x", "BSD-3-Clause") })
            licenses.Children.Add(Card("", name, "", new TextBlock { Text = license, Style = St("TextSecondary") }));
        // Every module inside the embedded Tailscale node with its license text (copied next to Nearclip.exe).
        var notices = System.IO.Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.txt");
        if (File.Exists(notices))
        {
            var link = new HyperlinkButton { Content = Loc.S("About_LicenseTexts"), Margin = new Thickness(-10, 4, 0, 0) };
            link.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(notices) { UseShellExecute = true }); }
                catch (Exception e) { Log.Write("open notices failed: " + e.Message); }
            };
            licenses.Children.Add(link);
        }
        p.Children.Add(licenses);
        p.Children.Add(new TextBlock { Text = "© 2026 ivLis Studio · MIT License", FontSize = 12, Style = St("TextTertiary"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) });
        return p;
    }
}
