using Microsoft.UI.Xaml.Controls;

namespace Nearclip.App.Views;

/// <summary>Over the history while something is dragged onto it: dropping text, pictures or files sends them (DESIGN.md §7.1).</summary>
public sealed partial class DropOverlay : UserControl
{
    public DropOverlay() => InitializeComponent();
}
