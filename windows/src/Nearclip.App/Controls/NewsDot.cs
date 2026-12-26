using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Controls;

/// <summary>The dot on what leads to a new version (DESIGN.md §12.3).</summary>
internal static class NewsDot
{
    public static InfoBadge New() => new() { Style = Themed.Style("NewsDot") };

    /// <summary>"Nearclip 1.10.1 is available", or null.</summary>
    public static string? News => AppHost.Current.Updates.New is { } version ? Loc.F("UpdateAvailable", version) : null;

    /// <summary>The gear in the history has the dot for as long as there is a new version, and says so. It lives as long as the app.</summary>
    /// <param name="name">What it is called without that.</param>
    public static void Follow(Button gear, string name)
    {
        var dot = New();
        (dot.HorizontalAlignment, dot.VerticalAlignment, dot.Margin) = (HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0, -4, -4, 0));
        var (icon, both) = ((UIElement)gear.Content, new Grid());
        gear.Content = both;
        both.Children.Add(icon);
        both.Children.Add(dot);
        AppHost.Current.Updates.Changed += Show;
        Show();

        void Show()
        {
            var news = News;
            dot.Visibility = news is null ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(gear, Loc.Plain(news is null ? name : name + ", " + news));
            ToolTipService.SetToolTip(gear, news ?? name);
        }
    }
}
