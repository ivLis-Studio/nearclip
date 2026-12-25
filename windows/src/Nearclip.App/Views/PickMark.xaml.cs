using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Platform;

namespace Nearclip.App.Views;

/// <summary>While items are being selected: whether this one is, and when it was, as the order matters (DESIGN.md §8.2, §9.1).</summary>
public sealed partial class PickMark : UserControl
{
    public PickMark()
    {
        InitializeComponent();
        // It stays round when text is larger.
        var size = 20 * WindowHelper.Growth;
        (Mark.MinWidth, Mark.MinHeight, PickFill.CornerRadius) = (size, size, new CornerRadius(size / 2));
    }

    /// <param name="turn">1 for the item that was selected first; 0: it is not selected.</param>
    public void Show(int turn)
    {
        PickFill.Visibility = turn > 0 ? Visibility.Visible : Visibility.Collapsed;
        PickNumber.Text = turn.ToString();
    }
}
