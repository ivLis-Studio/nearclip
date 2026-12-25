using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Nearclip.App.Views;

/// <summary>The upper edge of the row along the bottom of the screen, which can be dragged (DESIGN.md §10.4). The pointer shows that.</summary>
public sealed partial class BarEdge : Grid
{
    public BarEdge()
    {
        // Else it could only be taken by the grip on it.
        Background = new SolidColorBrush(Colors.Transparent);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthSouth);
    }
}
