using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nearclip.App.Views;

/// <summary>App lock (DESIGN.md §7.3): nothing of the history shows until Windows Hello unlocks it.</summary>
public sealed partial class LockedView : UserControl
{
    public LockedView() => InitializeComponent();

    public event Action? Unlock;

    /// <summary>Side by side, where there is no room for one below the other.</summary>
    public bool IsLow
    {
        get => Parts.Orientation == Orientation.Horizontal;
        set
        {
            Parts.Orientation = value ? Orientation.Horizontal : Orientation.Vertical;
            Parts.Spacing = value ? 14 : 10;
            Logo.Width = Logo.Height = value ? 40 : 56;
            UnlockButton.Margin = new Thickness(0, value ? 0 : 6, 0, 0);
        }
    }

    public void TakeFocus() => UnlockButton.Focus(FocusState.Programmatic);

    void Unlock_Click(object sender, RoutedEventArgs e) => Unlock?.Invoke();
}
