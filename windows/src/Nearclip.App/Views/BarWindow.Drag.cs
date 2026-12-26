using Nearclip.App.Controls;
using Nearclip.App.Platform;
using Windows.Graphics;

namespace Nearclip.App.Views;

// The row makes room for a card that is dragged into another app (DESIGN.md §10.4).
public sealed partial class BarWindow
{
    /// <summary>A card has left the row when it is this far away from it.</summary>
    const double Away = 26;

    /// <summary>The row made room for the card.</summary>
    volatile bool _isAside;

    private protected override void DragBegins()
    {
        _isAside = false;
        var (area, away, isStill) = (Area, (int)(Away * _scale), _below.IsScreen || !Motion.IsOn);
        _ = Task.Run(() => MakeRoom(area, away, isStill));
    }

    /// <summary>What a card is for can be under the row, like the text field of a chat at the lower edge of the screen. So the row goes out of the way once the
    /// card has left it. In the background, as Windows keeps the window busy meanwhile.</summary>
    void MakeRoom(RectInt32 area, int away, bool isStill)
    {
        while (_draggingOut)
        {
            Native.GetCursorPos(out var card);
            if (card.X < area.X - away || card.X > area.X + area.Width + away || card.Y < area.Y - away || card.Y > area.Y + area.Height + away)
            {
                _isAside = true;
                Slide(isIn: false, Interlocked.Increment(ref _way), area, isStill);
                return;
            }
            Thread.Sleep(15);
        }
    }

    /// <summary>Taken by another app, the card has been pasted and the history is done, unless it stays open. Else it comes back.</summary>
    private protected override void DragEnds(bool isTaken)
    {
        if (isTaken)
        {
            // The user goes on where the card is now.
            Native.GetCursorPos(out var pointer);
            Native.SetForegroundWindow(Native.GetAncestor(Native.WindowFromPoint(pointer), Native.GA_ROOT));
            if (!StaysOpen)
            {
                Hide();
                return;
            }
        }
        if (_isAside) _ = SlideAsync(isIn: true);
        if (!isTaken) TakeKeys();
    }
}
