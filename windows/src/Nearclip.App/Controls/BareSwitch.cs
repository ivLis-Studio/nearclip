using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nearclip.App.Controls;

/// <summary>A switch without the texts beside it. It would keep 12 free for them at its right, not end where other controls do, and have the
/// frame of the focus around that as well.</summary>
internal static class BareSwitch
{
    public static ToggleSwitch New(bool on) => new()
    {
        IsOn = on, OnContent = "", OffContent = "", MinWidth = 0, Margin = new Thickness(0, 0, -12, 0), FocusVisualMargin = new Thickness(-7, -3, 5, -3),
    };
}
