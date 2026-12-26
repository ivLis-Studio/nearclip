using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nearclip.App.Controls;

/// <summary>Keys that are pressed together, one next to the other.</summary>
internal static class KeyCaps
{
    public static StackPanel New(params string[] keys)
    {
        var caps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        foreach (var key in keys)
            caps.Children.Add(new Border { Style = Themed.Style("KeyCap"), Child = new TextBlock { Text = key, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center } });
        return caps;
    }
}
