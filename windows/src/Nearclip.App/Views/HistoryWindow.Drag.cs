using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Nearclip.App.Views;

// Dragging (DESIGN.md §7.1): items out of the history, and text, pictures and files onto it.
public abstract partial class HistoryWindow
{
    // ------------------------------------------------------------------ out of it

    /// <summary>An item of the history is being dragged. It is not sent when it is let go of here.</summary>
    private protected volatile bool _draggingOut;
    /// <summary>Esc ends that, and does nothing else until it is up again.</summary>
    bool _escIsSpent;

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

    /// <summary>The item was let go of.</summary>
    private protected void EndDrag()
    {
        _draggingOut = false;
        _escIsSpent |= Native.GetAsyncKeyState(Native.VK_ESCAPE) < 0;
        Refresh(isChanged: false);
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
