using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nearclip.App.Views;

/// <summary>How the history opens on the desktop (DESIGN.md §10.4): as a list in a small window, or as a row of cards.</summary>
public sealed partial class LookPicture : UserControl
{
    internal LookPicture(bool isBar)
    {
        InitializeComponent();
        // As many as the widest picture has room for, and one that is cut off.
        if (isBar) Cards.ItemsSource = new List<object>(new object[12].Select(_ => new object()));
        (isBar ? Bar : Popup).Visibility = Visibility.Visible;
    }
}
