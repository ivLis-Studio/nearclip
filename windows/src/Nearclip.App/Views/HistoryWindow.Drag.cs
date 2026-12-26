using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Nearclip.App.Views;

// Dragging (DESIGN.md §7.1): items out of the history or onto a folder, which pins them there (§10.4, §12.1), and text, pictures and files onto it.
public abstract partial class HistoryWindow
{
    // ------------------------------------------------------------------ out of it

    /// <summary>An item of the history is being dragged. It is not sent when it is let go of here.</summary>
    private protected volatile bool _draggingOut;
    /// <summary>The one that is being dragged.</summary>
    private protected ClipItem? _dragged;
    /// <summary>With the mouse, and not with a finger or a pen.</summary>
    bool _byMouse;
    /// <summary>It was dropped on a folder.</summary>
    bool _isPinned;
    /// <summary>Esc ends that, and does nothing else until it is up again.</summary>
    bool _escIsSpent;
    /// <summary>What an item looks like while it is being dragged is made here, outside of the window.</summary>
    readonly Canvas _workshop = new() { Width = 0, Height = 0, Margin = new Thickness(-4000, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };

    /// <summary>The row of an item can be dragged from now on. The row itself, and not the view in it: what can be dragged holds the pointer while a mouse button is down, and a row
    /// drops its click when something in it lets go of the pointer.</summary>
    void LetDrag(SelectorItem row)
    {
        row.CanDrag = true;
        row.DragStarting += (_, e) => BeginDrag(row.Content as ClipItem, e);
        row.DropCompleted += (_, e) => EndDrag(e.DropResult);
    }

    async void BeginDrag(ClipItem? item, DragStartingEventArgs e)
    {
        if (item is null || !Pack(e.Data, item))
        {
            e.Cancel = true;
            return;
        }
        (_dragged, _byMouse, _isPinned) = (item, Native.MouseButtonDown(), false);
        e.AllowedOperations = DataPackageOperation.Copy;
        foreach (var pill in Pills) pill.Wait(item.CanPin);
        ShowNews();
        DragBegins();
        var scale = WindowHelper.Scale(this);
        var deferral = e.GetDeferral();
        try { e.DragUI.SetContentFromSoftwareBitmap(await PictureOfAsync(item), new Point(24 * scale, AbovePointer * scale)); }
        catch (Exception ex) { Log.Write("picture of an item: " + ex.Message); } // then all of it hangs on the pointer
        finally { deferral.Complete(); }
    }

    /// <summary>How much of the picture is empty: above the pointer, where Windows writes the name of the folder, and below it, so that the folder can be seen, or the place in a text.</summary>
    const double AbovePointer = 29, BelowPointer = 22;

    /// <summary>The item as a card of one line that hangs below the pointer.</summary>
    async Task<SoftwareBitmap> PictureOfAsync(ClipItem item)
    {
        var card = new ClipRowView { IsCard = true, Height = 58 * WindowHelper.Growth, RequestedTheme = _root.ActualTheme, Item = item };
        card.HideShortcut();
        var all = new Grid { Padding = new Thickness(0, AbovePointer + BelowPointer, 0, 0), Children = { card } };
        _workshop.Children.Add(all);
        try
        {
            _workshop.UpdateLayout();
            var picture = new RenderTargetBitmap();
            await picture.RenderAsync(all);
            return SoftwareBitmap.CreateCopyFromBuffer(await picture.GetPixelsAsync(), BitmapPixelFormat.Bgra8, picture.PixelWidth, picture.PixelHeight, BitmapAlphaMode.Premultiplied);
        }
        finally { _workshop.Children.Remove(all); }
    }

    /// <summary>The item was dropped on a folder.</summary>
    void PinIn(string folder)
    {
        if (_dragged is not { } item) return;
        _isPinned = true;
        Model.MoveTo([item], folder);
        Model.Show(Loc.F("FolderPinned", folder), NoticeTone.Success);
    }

    /// <summary>The folder under the mouse, if it can take the item.</summary>
    string? FolderAtMouse()
    {
        if (!_byMouse) return null;
        Native.GetCursorPos(out var pointer);
        Native.ScreenToClient(WindowHelper.Hwnd(this), ref pointer);
        var scale = WindowHelper.Scale(this);
        return VisualTreeHelper.FindElementsInHostCoordinates(new Point(pointer.X / scale, pointer.Y / scale), _root).SelectMany(Tree.Around).OfType<FolderPill>()
            .FirstOrDefault(pill => pill.IsWaiting)?.Folder;
    }

    /// <summary>The item was let go of.</summary>
    void EndDrag(DataPackageOperation result)
    {
        // Once in a while Windows tells the folder nothing, and says here that nobody took the item. It counts where the user has let go of it. With Esc the button is still down.
        if (result == DataPackageOperation.None && !_isPinned && !Native.MouseButtonDown() && FolderAtMouse() is { } folder) PinIn(folder);
        (_dragged, _draggingOut) = (null, false);
        _escIsSpent |= Native.GetAsyncKeyState(Native.VK_ESCAPE) < 0;
        foreach (var pill in Pills) pill.Wait(false);
        Refresh(isChanged: false);
        ShowNews();
        if (IsOpen) DragEnds(isTaken: result != DataPackageOperation.None && !_isPinned);
    }

    private protected virtual void DragBegins() { }

    /// <param name="isTaken">Another app has the item now.</param>
    private protected abstract void DragEnds(bool isTaken);

    /// <summary>Puts an item into what is being dragged. False: there is nothing to give away.</summary>
    private protected bool Pack(DataPackage data, ClipItem item)
    {
        if (Model.IsLocked || item.Clip.IsExpired(Clock.NowMs())) return false;
        _draggingOut = true;
        data.RequestedOperation = DataPackageOperation.Copy;
        var c = Model.Filled(Model.Node.WithFormats(item.Clip).Clip);
        if (c.IsText)
        {
            data.SetText(c.Text ?? "");
            if (c.Html is { } html) data.SetHtmlFormat(HtmlFormatHelper.CreateHtmlFormat(html));
            if (B64u.Decode(c.Rtf) is { Length: > 0 } rtf) data.SetRtf(System.Text.Encoding.UTF8.GetString(rtf));
        }
        if (!c.IsImage) return true;
        // The picture as a bitmap and as a file; both are made when the drop needs them.
        data.SetDataProvider(StandardDataFormats.Bitmap, request => Provide(request, async () =>
        {
            if (Model.Node.ReadBlob(c.Id) is not { } blob) return null;
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(blob.AsBuffer());
            stream.Seek(0);
            return RandomAccessStreamReference.CreateFromStream(stream);
        }));
        data.SetDataProvider(StandardDataFormats.StorageItems, request => Provide(request, async () =>
        {
            var time = DateTimeOffset.FromUnixTimeMilliseconds(item.Clip.OrderingTs).LocalDateTime.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture);
            var path = Path.Combine(AppModel.DragFolder(c.Id), "Nearclip " + time + (c.Mime == "image/jpeg" ? ".jpg" : ".png"));
            if (!File.Exists(path) && Model.Node.ReadBlob(c.Id) is { } blob) await File.WriteAllBytesAsync(path, blob);
            return new IStorageItem[] { await StorageFile.GetFileFromPathAsync(path) };
        }));
        return true;

        static async void Provide(DataProviderRequest request, Func<Task<object?>> make)
        {
            var deferral = request.GetDeferral();
            try
            {
                if (await make() is { } made) request.SetData(made);
            }
            catch (Exception e) { Log.Write("drag: " + e.Message); }
            finally { deferral.Complete(); }
        }
    }

    // ------------------------------------------------------------------ onto it

    /// <summary>A mouse button went down outside while the history was open: maybe a drag towards it.</summary>
    bool _watchingDrag;
    bool _dropped;

    void TakeDrops()
    {
        _root.AllowDrop = true;
        _root.DragOver += Root_DragOver;
        _root.DragLeave += (_, _) => _dropOverlay.Visibility = Visibility.Collapsed;
        _root.Drop += Root_Drop;
    }

    /// <summary>The history lost the keys while a mouse button was down: it stays until the button comes up, so something dragged from another window can be
    /// dropped on it, then closes unless it was used.</summary>
    async Task WatchForDropAsync()
    {
        if (_watchingDrag) return;
        _watchingDrag = true;
        _dropped = false;
        try
        {
            while (Native.MouseButtonDown() && IsOpen) await Task.Delay(80);
            await Task.Delay(150);
        }
        finally { _watchingDrag = false; }
        if (!_dropped)
        {
            HideUnlessViewing();
            return;
        }
        // Back to normal: with the keys, and closing when the user moves on.
        _shownAt = DateTime.UtcNow;
        TakeKeys();
    }

    /// <summary>Only while syncing and unlocked, and not an item of this history.</summary>
    bool TakesDrops => !Model.IsLocked && !Model.Settings.Paused && !_draggingOut;

    void Root_DragOver(object sender, DragEventArgs e)
    {
        var view = e.DataView;
        if (!TakesDrops || !(view.Contains(StandardDataFormats.StorageItems) || view.Contains(StandardDataFormats.Bitmap) || view.Contains(StandardDataFormats.Text)))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Loc.Plain(Loc.S("Drop_Overlay"));
        _dropOverlay.Visibility = Visibility.Visible;
    }

    async void Root_Drop(object sender, DragEventArgs e)
    {
        _dropOverlay.Visibility = Visibility.Collapsed;
        if (!TakesDrops) return;
        _dropped = true;
        var deferral = e.GetDeferral();
        try
        {
            var view = e.DataView;
            if (view.Contains(StandardDataFormats.StorageItems))
            {
                // Files go to the other computers as a copied batch (PROTOCOL.md §12.7).
                var items = await view.GetStorageItemsAsync();
                Model.SendDroppedFiles(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList());
            }
            else if (view.Contains(StandardDataFormats.Bitmap))
            {
                var reference = await view.GetBitmapAsync();
                using var stream = await reference.OpenReadAsync();
                var bytes = new byte[stream.Size];
                using (var reader = new DataReader(stream.GetInputStreamAt(0)))
                {
                    await reader.LoadAsync((uint)stream.Size);
                    reader.ReadBytes(bytes);
                }
                var (bgra, w, h) = await ImageCodec.DecodeAsync(bytes);
                Model.SendDroppedImage(await ImageCodec.EncodeAsync(bgra, w, h, jpeg: false), w, h);
            }
            else if (view.Contains(StandardDataFormats.Text))
            {
                var text = await view.GetTextAsync();
                string? html = null;
                if (view.Contains(StandardDataFormats.Html))
                    html = CfHtml.Fragment(System.Text.Encoding.UTF8.GetBytes(await view.GetHtmlFormatAsync()));
                Model.SendDroppedText(text, html);
            }
        }
        catch (Exception ex) { Log.Write("drop: " + ex.Message); }
        finally { deferral.Complete(); }
    }
}
