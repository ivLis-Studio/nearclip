using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nearclip.App.Views;

/// <summary>What becomes of an item that is chosen (DESIGN.md §10.5): it goes onto the clipboard, or into the text of another app.</summary>
public sealed partial class ChoicePicture : UserControl
{
    internal ChoicePicture(bool pastes)
    {
        InitializeComponent();
        (pastes ? (UIElement)Document : Clipboard).Visibility = Visibility.Visible;
    }
}
