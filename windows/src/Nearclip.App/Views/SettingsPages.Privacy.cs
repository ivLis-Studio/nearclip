using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;

namespace Nearclip.App.Views;

/// <summary>What stays out of the history, and what is hidden (DESIGN.md §7.3, §8.8, §12.2).</summary>
internal sealed partial class SettingsPages
{
    void AddPrivacy(StackPanel p)
    {
        p.Children.Add(Section(Loc.S("GroupSensitive")));
        ToggleSwitch? clear = null;
        AddSwitch(p, SettingsItem.Sensitive, S.DetectSensitive, Saved(on =>
        {
            S.DetectSensitive = on;
            clear!.IsEnabled = on;
        }));
        // Nothing is found to clear while that is off (DESIGN.md §9.18).
        (_, clear) = AddSwitch(p, SettingsItem.ClearSensitive, S.ClearSensitive, Saved(on => S.ClearSensitive = on), enabled: S.DetectSensitive);
        AddSwitch(p, SettingsItem.HideInCapture, S.HideInCapture, Host.SetHideInCapture);
        p.Children.Add(Gap());
        AddAppLock(p);

        p.Children.Add(Section(SettingsItem.Ignored.Title));
        p.Children.Add(Row(SettingsItem.Ignored, IgnoredApps()));
        p.Children.Add(Section(Loc.S("Priv_PasswordManagers")));
        AddSwitch(p, SettingsItem.Private, true, _ => { }, enabled: false);
        p.Children.Add(Section(Loc.S("Priv_Encryption")));
        Add(p, SettingsItem.Encryption);
    }

    /// <summary>Copies made in these apps are left alone.</summary>
    StackPanel IgnoredApps()
    {
        var list = new StackPanel { Spacing = 4 };
        Rebuild();
        return list;

        void Rebuild()
        {
            list.Children.Clear();
            foreach (var app in S.IgnoredApps.ToList())
            {
                var remove = new Button { Style = St("SubtleIconButton"), Content = new FontIcon { Glyph = "\uE738", FontSize = 13 } };
                AutomationProperties.SetName(remove, Loc.S("Remove") + " " + app);
                ToolTipService.SetToolTip(remove, Loc.S("Remove"));
                remove.Click += (_, _) =>
                {
                    S.IgnoredApps.Remove(app);
                    Model.SaveSettings();
                    Rebuild();
                };
                list.Children.Add(Card("\uECAA", Path.GetFileNameWithoutExtension(app), app, remove));
            }
            var add = new Button { Content = Plus(Loc.S("Priv_AddApp")), Margin = new Thickness(0, 6, 0, 0) };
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
    }

    /// <summary>"App lock" with Windows Hello and "Lock after"; the switch is off and disabled until Windows Hello is set up.</summary>
    void AddAppLock(StackPanel p)
    {
        var label = new TextBlock { Text = Loc.S(S.AppLock ? "On" : "Off"), VerticalAlignment = VerticalAlignment.Center, Style = St("TextSecondary") };
        var sw = BareSwitch.New(S.AppLock);
        sw.IsEnabled = false;
        AutomationProperties.SetName(sw, Loc.Plain(SettingsItem.AppLock.Title));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(label);
        row.Children.Add(sw);
        var card = Add(p, SettingsItem.AppLock, row);
        int[] minutes = [0, 1, 5, 15, 60];
        var names = new[] { "Lock_Immediately", "Lock_1Min", "Lock_5Min", "Lock_15Min", "Lock_1Hour" }.Select(Loc.S);
        var after = Choice(SettingsItem.LockAfter.Title, 180, names, Array.IndexOf(minutes, S.LockAfterMinutes), chosen =>
        {
            S.LockAfterMinutes = minutes[chosen];
            Model.SaveSettings();
        });
        after.IsEnabled = S.AppLock;
        Add(p, SettingsItem.LockAfter, after);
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

        async Task CheckHelloAsync()
        {
            var available = await AppLock.IsAvailableAsync();
            // Without Windows Hello the switch cannot be turned on (it can still be turned off).
            sw.IsEnabled = available || S.AppLock;
            if (!available) card.Description = Loc.S("Lock_SetUp");
        }
    }
}
