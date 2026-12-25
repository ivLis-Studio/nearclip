using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Nearclip.App.Platform;

namespace Nearclip.App.Controls;

/// <summary>Keyed theme-aware styles from App.xaml for elements built in code.</summary>
/// <remarks>
/// Never read a brush from <c>Application.Current.Resources</c> in code: that returns the brush of the application
/// theme (the Windows theme), not of the window's Light/Dark choice, and it never follows theme changes. A style whose
/// setters use <c>{ThemeResource}</c> is resolved per element, like the built-in control styles.
/// </remarks>
internal static class Themed
{
    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    /// <summary>In a contrast theme a list gives each row its color, and another one while it is selected or under the pointer. Behind anything
    /// that has a color of its own Windows puts a plate, which ends where a text is cut off with "…": the rest could not be read.</summary>
    /// <param name="parts">The texts and icons of the row that have their own colors, and the tile behind an icon.</param>
    public static void FollowRow(UIElement row, IEnumerable<DependencyObject> parts)
    {
        if (!Native.IsHighContrast()) return;
        row.HighContrastAdjustment = ElementHighContrastAdjustment.None;
        foreach (var part in parts)
        {
            if (part is FrameworkElement element) element.Style = null;
            part.ClearValue(part switch
            {
                TextBlock => TextBlock.ForegroundProperty,
                IconElement => IconElement.ForegroundProperty,
                Border => Border.BackgroundProperty,
                _ => TextElement.ForegroundProperty,
            });
        }
    }
}
