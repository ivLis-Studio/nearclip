using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;

namespace Nearclip.App.Views;

/// <summary>"Nearby over Bluetooth" on the devices page (DESIGN.md §11.12): the switch, and a line under it with what keeps it from working, or that it is looking.</summary>
internal sealed partial class SettingsPages
{
    StackPanel? _nearby;
    /// <summary>The text of the line that shows. It is built again only when it changes, so that its button keeps the focus.</summary>
    string? _nearbyLine;

    StackPanel NearbyCards()
    {
        var toggle = Toggle(S.Nearby, Model.SetNearby, Loc.S("NearbyTitle") + ", " + Loc.S("Beta"));
        AutomationProperties.SetAutomationId(toggle.Children.OfType<ToggleSwitch>().First(), "nearby.toggle");
        toggle.Children.Insert(0, new Border
        {
            Style = St("TileIris"), CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = Loc.S("Beta"), FontSize = 11, FontWeight = Loc.Strong, Style = St("TextIris") },
        });
        _nearby = new StackPanel { Spacing = 4, Margin = new Thickness(0, 8, 0, 0) };
        _nearby.Children.Add(Card("\uE702", Loc.S("NearbyTitle"), Loc.S("NearbyInfo"), toggle));
        _nearbyLine = null;
        return _nearby;
    }

    void RefreshNearby()
    {
        if (_nearby is null) return;
        var problem = S.Nearby ? Model.NearbyProblem : null;
        var line = problem switch
        {
            BluetoothProblem.Off => "NearbyOff",
            BluetoothProblem.Denied => "NearbyDenied",
            BluetoothProblem.Unsupported => "NearbyUnsupported",
            _ => S.Nearby && !S.Paused && Model.ConnectedCount < Model.OtherMembers.Count() ? "NearbyLooking" : null,
        };
        if (line == _nearbyLine) return;
        _nearbyLine = line;
        if (_nearby.Children.Count > 1) _nearby.Children.RemoveAt(1);
        if (line is null) return;
        FrameworkElement? action = problem is null ? new ProgressRing { IsActive = true, Width = 18, Height = 18 } : null;
        if (problem == BluetoothProblem.Denied)
        {
            var open = new Button { Content = Loc.S("FixOpenSettings") };
            open.Click += (_, _) => Host.OpenUrl(new Uri("ms-settings:privacy-radios"));
            action = open;
        }
        var card = Card(problem is null ? "\uE702" : "\uE7BA", Loc.S(line), "", action);
        card.GlyphStyle = St(problem is null ? "IconSecondary" : "IconWarning");
        AutomationProperties.SetAutomationId(card, "nearby.status");
        _nearby.Children.Add(card);
        // The focus is on the switch.
        if (_nearby.IsLoaded && problem is not null) Narration.Say(card, card.Header);
    }
}
