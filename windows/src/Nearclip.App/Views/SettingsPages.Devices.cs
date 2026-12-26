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

namespace Nearclip.App.Views;

/// <summary>The devices, what connects them, and this PC (DESIGN.md §4.5, §12.2).</summary>
internal sealed partial class SettingsPages
{
    StackPanel? _members;
    TextBlock? _address, _firewallState;
    Button? _firewallButton, _leaveButton, _checkButton;
    SettingsCard? _firewallCard;

    void AddDevices(StackPanel p)
    {
        var header = new Grid { Margin = new Thickness(0, 22, 0, 6) };
        header.Children.Add(new TextBlock
        {
            Text = SettingsItem.Devices.Title, Style = St("BodyStrongTextBlockStyle"), FontWeight = Loc.Strong, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 0, 0),
        });
        var add = new Button { Content = Plus(Loc.S("AddDevice_Ellipsis")), Style = St("AccentButtonStyle"), HorizontalAlignment = HorizontalAlignment.Right };
        add.Click += (_, _) => Host.ShowAddDevice();
        header.Children.Add(add);
        p.Children.Add(header);
        _members = new StackPanel { Spacing = 4 };
        p.Children.Add(Row(SettingsItem.Devices, _members));

        p.Children.Add(Section(Loc.S("GroupConnection")));
        if (Model.RemoteAvailable) AddRemote(p);
        AddNearby(p);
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
        _firewallCard = Add(p, SettingsItem.Firewall, fw);
        _checkButton = new Button { Content = Loc.S("CheckTitle") };
        _checkButton.Click += (_, _) => _ = CheckConnectionAsync();
        Add(p, SettingsItem.Check, _checkButton);

        p.Children.Add(Section(Loc.S("ThisPC")));
        var name = new TextBox { Text = Model.DeviceName, Width = 260, MaxLength = 64, IsSpellCheckEnabled = false };
        AutomationProperties.SetName(name, Loc.S("Gen_Name"));
        name.LostFocus += (_, _) => Model.Rename(name.Text);
        name.KeyDown += (_, e) => { if (e.Key == VirtualKey.Enter) Model.Rename(name.Text); };
        Add(p, SettingsItem.Name, name);
        _address = new TextBlock { IsTextSelectionEnabled = true, Style = St("TextSecondary"), VerticalAlignment = VerticalAlignment.Center };
        Add(p, SettingsItem.Address, _address);
        AddOwnRule(p);
        _leaveButton = new Button { Content = Loc.S("Dev_LeaveButton") };
        _leaveButton.Click += async (_, _) =>
        {
            var d = Dialog(Loc.S("Dev_LeaveConfirmTitle"), Loc.S("Dev_LeaveConfirmBody"), Loc.S("Dev_Leave"));
            if (await d.ShowAsync() == ContentDialogResult.Primary) Model.LeaveGroup();
        };
        Add(p, SettingsItem.Leave, _leaveButton);
        RefreshDevices();
        _ = RefreshFirewall();
    }

    void RefreshDevices()
    {
        if (_members is null) return;
        RefreshOwnRule();
        RefreshNearby();
        if (_address is not null)
        {
            var addr = Model.Addresses.FirstOrDefault();
            _address.Text = addr is not null && Model.Port > 0 ? Loc.F("Add_Address", addr, Model.Port) : (S.Paused ? Model.PausedText : "—");
        }
        _members.Children.Clear();
        _members.Children.Add(ThisPcRow());
        var others = Model.OtherMembers.OrderBy(m => Model.IsOnline(m.Id) ? 0 : 1).ThenBy(m => m.AddedAt).ToList();
        if (others.Count == 0)
        {
            _members.Children.Add(Card("\uE8EA", Loc.S("Dev_EmptyTitle"), Loc.S("Dev_EmptyBody")));
        }
        foreach (var m in others) _members.Children.Add(MemberRow(m));
        if (Model.SuggestsRemote)
        {
            var link = new HyperlinkButton { Content = Loc.S("Remote_Suggest"), Margin = new Thickness(0, 4, 0, 0) };
            link.Click += (_, _) => _window.Lead(SettingsItem.Remote);
            _members.Children.Add(link);
        }
        if (_leaveButton is not null) _leaveButton.IsEnabled = others.Count > 0;
        if (_checkButton is not null) _checkButton.IsEnabled = others.Count > 0;
    }

    async Task CheckConnectionAsync()
    {
        await ConnectionCheckDialog.ShowAsync(_window.DialogRoot, ((FrameworkElement)_window.Content).ActualTheme,
            // The dialog gives the focus back to its button first.
            () => _window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => _window.Lead(SettingsItem.Remote)));
        await RefreshFirewall(); // it may be allowed now
    }

    /// <summary>A device with its sign and its name. What there is to say about it goes below that.</summary>
    static (Grid Row, StackPanel Text, Border Tile) DeviceRow(string name, string platform, string? model, bool online)
    {
        var g = new Grid { Padding = new Thickness(16, 12, 10, 12), ColumnSpacing = 14, MinHeight = 64 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tile = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(8), Style = St(online ? "TileIris" : "TileSubtle") };
        tile.Child = new FontIcon { Glyph = Format.PlatformGlyph(platform, model), FontSize = 17, FontFamily = (FontFamily)Application.Current.Resources["Icons"], Style = St(online ? "IconIris" : "IconSecondary") };
        g.Children.Add(tile);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        text.Children.Add(new TextBlock { Text = name.Length > 0 ? name : Format.PlatformName(platform, model), FontWeight = Loc.Strong, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        return (g, text, tile);
    }

    static Border ThisPcRow()
    {
        var model = Model.Me?.Model;
        var (g, text, _) = DeviceRow(Model.DeviceName, Model.Platform, model, online: true);
        text.Children.Add(new TextBlock { Text = Loc.S("ThisPC") + (model is { Length: > 0 } ? " · " + model : ""), FontSize = 12, Style = St("TextSecondary"), TextWrapping = TextWrapping.Wrap });
        return new Border { Child = g, CornerRadius = new CornerRadius(4), Style = St("CardBorder") };
    }

    Border MemberRow(MemberRecord m)
    {
        var online = Model.IsOnline(m.Id) && !S.Paused;
        var (g, text, tile) = DeviceRow(m.Name, m.Platform, m.Model, online);
        // A member that missed a key change or uses another key (PROTOCOL.md §12.8, DESIGN.md §7.2).
        var repair = Model.Repair.GetValueOrDefault(m.Id);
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
            var again = new Button { Content = Loc.S("Repair_Button"), VerticalAlignment = VerticalAlignment.Center, Style = St("AccentButtonStyle") };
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
        var more = new Button { Style = St("SubtleIconButton"), Content = new FontIcon { Glyph = "\uE712", FontSize = 14 } };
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
}
