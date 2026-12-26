using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>"Let go to copy", for as long as the keys of the shortcut are down (DESIGN.md §12.5).</summary>
public sealed partial class HoldHint : StackPanel
{
    readonly FontIcon _sign = new() { FontSize = 13, FontFamily = (FontFamily)Application.Current.Resources["Icons"], Style = Themed.Style("IconIris") };
    readonly TextBlock _text = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Style = Themed.Style("TextIris") };

    public HoldHint()
    {
        (Orientation, Spacing) = (Orientation.Horizontal, 8);
        Children.Add(_sign);
        Children.Add(_text);
    }

    /// <param name="pastes">What letting go does with the item; false: it copies it.</param>
    internal void Say(bool pastes) => (_sign.Glyph, _text.Text) = (pastes ? "\uE77F" : "\uE8C8", Loc.S(pastes ? "HoldPaste" : "HoldCopy"));
}
