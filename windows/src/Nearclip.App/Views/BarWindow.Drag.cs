using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Graphics.Imaging;

namespace Nearclip.App.Views;

// Dragging a card (DESIGN.md §10.4): onto a folder, which pins it there, or into another app.
public sealed partial class BarWindow
{
    /// <summary>A card has left the row when it is this far away from it.</summary>
    const double Away = 26;

    ClipItem? _dragged;
    /// <summary>With the mouse, and not with a finger or a pen.</summary>
    bool _byMouse;
    /// <summary>It was dropped on a folder.</summary>
    bool _isPinned;
    /// <summary>The row made room for the card.</summary>
    volatile bool _isAside;

    async void Card_DragStarting(UIElement sender, DragStartingEventArgs e)
    {
        if ((sender as IClipView)?.Item is not { } item || !Pack(e.Data, item))
        {
            e.Cancel = true;
            return;
        }
        (_dragged, _byMouse, _isPinned, _isAside) = (item, Native.MouseButtonDown(), false, false);
        e.AllowedOperations = DataPackageOperation.Copy;
        foreach (var pill in Pills) pill.Wait(item.CanPin);
        ShowNews();
        var (area, away, isStill) = (Area, (int)(Away * _scale), _below.IsScreen || !Motion.IsOn);
        _ = Task.Run(() => MakeRoom(area, away, isStill));
        var deferral = e.GetDeferral();
        try { e.DragUI.SetContentFromSoftwareBitmap(await PictureOfAsync(item), new Windows.Foundation.Point(24 * _scale, 29 * _growth * _scale)); }
        catch (Exception ex) { Log.Write("picture of a card: " + ex.Message); } // then all of the card hangs on the pointer
        finally { deferral.Complete(); }
    }

    /// <summary>The card as one line, which hides less of what it is dragged over.</summary>
    async Task<SoftwareBitmap> PictureOfAsync(ClipItem item)
    {
        var card = new ClipRowView { IsCard = true, Height = 58 * _growth, RequestedTheme = Root.ActualTheme, Item = item };
        card.HideShortcut();
        Workshop.Children.Add(card);
        try
        {
            Workshop.UpdateLayout();
            var picture = new RenderTargetBitmap();
            await picture.RenderAsync(card);
            return SoftwareBitmap.CreateCopyFromBuffer(await picture.GetPixelsAsync(), BitmapPixelFormat.Bgra8, picture.PixelWidth, picture.PixelHeight, BitmapAlphaMode.Premultiplied);
        }
        finally { Workshop.Children.Remove(card); }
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

    void PinIn(string folder)
    {
        if (_dragged is not { } item) return;
        _isPinned = true;
        Model.MoveTo([item], folder);
        Model.Show(Loc.F("FolderPinned", folder), NoticeTone.Success);
    }

    /// <summary>The folder under the mouse, if it can take the card. None while the row is out of the way.</summary>
    string? FolderAtMouse()
    {
        if (!_byMouse || _isAside) return null;
        Native.GetCursorPos(out var pointer);
        var at = new Windows.Foundation.Point((pointer.X - Area.X) / _scale, (pointer.Y - Area.Y) / _scale);
        return VisualTreeHelper.FindElementsInHostCoordinates(at, Root).SelectMany(Tree.Around).OfType<FolderPill>().FirstOrDefault(pill => pill.IsWaiting)?.Folder;
    }

    /// <summary>Taken by another app, the card has been pasted and the history is done, unless it stays open. Else it comes back.</summary>
    void Card_DropCompleted(UIElement sender, DropCompletedEventArgs e)
    {
        // Once in a while Windows tells the folder nothing, and says here that nobody took the card. It counts where the user has let go of it. With Esc the button is still down.
        if (e.DropResult == DataPackageOperation.None && !_isPinned && !Native.MouseButtonDown() && FolderAtMouse() is { } folder) PinIn(folder);
        var isTaken = e.DropResult != DataPackageOperation.None && !_isPinned;
        _dragged = null;
        foreach (var pill in Pills) pill.Wait(false);
        EndDrag();
        ShowNews();
        if (!IsOpen) return;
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
