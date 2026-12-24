using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Dispatching;
using Nearclip.Core;

namespace Nearclip.App.Platform;

internal abstract record CopiedContent
{
    /// <param name="Key">What the text holds (<see cref="ContentKey"/>).</param>
    /// <param name="Html">The CF_HTML fragment and <paramref name="Rtf"/> the Rich Text Format that came with the text
    /// (PROTOCOL.md §12.5).</param>
    public sealed record Text(string Value, string Key, string? Html = null, byte[]? Rtf = null) : CopiedContent;
    /// <param name="Announced">The id from <see cref="ClipboardService.ImageStarting"/> (PROTOCOL.md §6.6), if announced.</param>
    public sealed record Image(byte[] Data, string Mime, int Width, int Height, string? Announced = null) : CopiedContent;
    /// <summary>Files and folders copied in File Explorer (CF_HDROP), sent as a copied batch (PROTOCOL.md §12.7).</summary>
    public sealed record Files(IReadOnlyList<string> Paths, long CopiedAt) : CopiedContent;
}

/// <summary>Watches the Windows clipboard (AddClipboardFormatListener) and writes clips that arrive from other devices.
/// Clips written by Nearclip carry a private marker format so they are never sent back out (DESIGN.md §4.3), and
/// content that password managers exclude from clipboard history / monitoring is never read (PROTOCOL.md §8).
/// The clipboard set again to what it already holds is not a new copy: a screenshot tool that puts its picture there
/// twice, or a phone link that puts back the text Nearclip just wrote, would otherwise send it again — and around again.
/// Likewise a clip that the clipboard already holds is not written again. Text travels with its HTML and RTF
/// (PROTOCOL.md §12.5); files copied in File Explorer are a copied batch, and a received batch is written as files
/// (§12.7).</summary>
internal sealed class ClipboardService
{
    static readonly uint MarkerFormat = Native.RegisterClipboardFormat("Nearclip.ClipId");
    static readonly uint PngFormat = Native.RegisterClipboardFormat("PNG");
    static readonly uint JfifFormat = Native.RegisterClipboardFormat("JFIF");
    static readonly uint ExcludeFormat = Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    static readonly uint HistoryFormat = Native.RegisterClipboardFormat("CanIncludeInClipboardHistory");
    static readonly uint CloudFormat = Native.RegisterClipboardFormat("CanUploadToCloudClipboard");
    static readonly uint ViewerIgnoreFormat = Native.RegisterClipboardFormat("Clipboard Viewer Ignore");
    static readonly uint HtmlFormat = Native.RegisterClipboardFormat("HTML Format");
    static readonly uint RtfFormat = Native.RegisterClipboardFormat("Rich Text Format");
    static readonly uint DropEffectFormat = Native.RegisterClipboardFormat("Preferred DropEffect");

    readonly MessageWindow _window;
    readonly DispatcherQueueTimer _debounce;
    uint _lastSeq;
    uint _ownSeq;
    /// <summary>Bumped on every clipboard change: an image still being encoded when a newer copy comes is dropped, so the
    /// newest copy always wins.</summary>
    int _generation;
    /// <summary>What the clipboard holds as far as Nearclip knows (<see cref="ContentKey"/>; null: something it did not
    /// read), and the clipboard sequence number at which that was true.</summary>
    string? _lastKey;
    uint _lastKeySeq;

    public Func<bool> IsPaused { get; set; } = () => false;
    public Func<IReadOnlyCollection<string>> IgnoredApps { get; set; } = () => [];
    /// <summary>An image copy is about to be encoded: returns an announcement id (PROTOCOL.md §6.6) or null.</summary>
    public Func<string?> ImageStarting { get; set; } = () => null;
    /// <summary>The announced image will not be sent (unreadable, or replaced by a newer copy).</summary>
    public Action<string?> ImageCancelled { get; set; } = _ => { };
    public event Action<CopiedContent>? Copied;
    /// <summary>The clipboard holds something else than before, whether Nearclip copied it, read it or skipped it.</summary>
    public event Action? Changed;
    /// <summary>Whether the last write replaced what Nearclip had last read or written: false when something was there that it
    /// skipped or had not looked at yet.</summary>
    public bool ReplacedKnownContent { get; private set; }

    public ClipboardService(MessageWindow window, DispatcherQueue ui)
    {
        _window = window;
        _debounce = ui.CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(120);
        _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => _ = ReadAsync();
        _window.ClipboardChanged += () => { _debounce.Stop(); _debounce.Start(); };
        _lastSeq = Native.GetClipboardSequenceNumber();
    }

    bool Open()
    {
        for (var i = 0; i < 12; i++)
        {
            if (Native.OpenClipboard(_window.Handle)) return true;
            Thread.Sleep(15);
        }
        return false;
    }

    static byte[]? Read(uint format)
    {
        var h = Native.GetClipboardData(format);
        if (h == IntPtr.Zero) return null;
        var p = Native.GlobalLock(h);
        if (p == IntPtr.Zero) return null;
        try
        {
            var size = (int)(ulong)Native.GlobalSize(h);
            var data = new byte[size];
            Marshal.Copy(p, data, 0, size);
            return data;
        }
        finally { Native.GlobalUnlock(h); }
    }

    static bool DwordIsZero(uint format)
    {
        if (!Native.IsClipboardFormatAvailable(format)) return false;
        var d = Read(format);
        return d is { Length: >= 4 } && BitConverter.ToUInt32(d, 0) == 0;
    }

    /// <summary>The paths of a CF_HDROP list (clipboard open).</summary>
    static List<string> ReadFileList()
    {
        var list = new List<string>();
        var h = Native.GetClipboardData(Native.CF_HDROP);
        if (h == IntPtr.Zero) return list;
        var count = Native.DragQueryFile(h, 0xFFFFFFFF, null, 0);
        for (uint i = 0; i < count && i < 1000; i++)
        {
            var length = Native.DragQueryFile(h, i, null, 0);
            if (length == 0) continue;
            var buffer = new char[length + 1];
            if (Native.DragQueryFile(h, i, buffer, length + 1) > 0) list.Add(new string(buffer, 0, (int)length));
        }
        return list;
    }

    /// <summary>What a list of copied files holds: their paths, sizes and times, so the same copy is not sent twice.</summary>
    static string FilesKey(IEnumerable<string> paths)
    {
        var sb = new StringBuilder();
        foreach (var p in paths)
        {
            sb.Append(p).Append('|');
            try
            {
                var info = new FileInfo(p);
                if (info.Exists) sb.Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks);
            }
            catch (Exception) { }
            sb.Append('\n');
        }
        return "d:" + Hex.Encode(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>Rich Text Format without its terminating NUL; null when it does not look like RTF.</summary>
    static byte[]? RtfBytes(byte[]? data)
    {
        if (data is null) return null;
        var end = Array.IndexOf(data, (byte)0);
        var bytes = end < 0 ? data : data[..end];
        return bytes.Length > 5 && bytes.AsSpan().StartsWith("{\\rtf"u8) ? bytes : null;
    }

    string? OwnerProcessName()
    {
        var owner = Native.GetClipboardOwner();
        var hwnd = owner != IntPtr.Zero ? owner : Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(hwnd, out var pid);
        var path = pid == 0 ? null : Native.ProcessPath(pid);
        return path is null ? null : Path.GetFileName(path);
    }

    async Task ReadAsync()
    {
        var seq = Native.GetClipboardSequenceNumber();
        if (seq == _lastSeq || seq == _ownSeq) return;
        _lastSeq = seq;
        var generation = ++_generation;
        if (IsPaused())
        {
            Remember(null, seq);
            return;
        }
        var owner = OwnerProcessName();
        if (owner is not null && IgnoredApps().Any(a => string.Equals(a, owner, StringComparison.OrdinalIgnoreCase)))
        {
            Remember(null, seq);
            Log.Write("clipboard: skipped copy from ignored app " + owner);
            return;
        }
        string? text = null;
        string? html = null;
        byte[]? rtf = null;
        List<string>? files = null;
        byte[]? png = null, dib = null;
        if (!Open())
        {
            Remember(null, seq);
            Log.Write("clipboard: busy");
            return;
        }
        try
        {
            // A clip of Nearclip's, set again by another app together with its marker (a clipboard manager restoring
            // it): never sent back out. Which one it is, is not known.
            if (Native.IsClipboardFormatAvailable(MarkerFormat))
            {
                Remember(null, seq);
                return;
            }
            if (Native.IsClipboardFormatAvailable(ExcludeFormat) || Native.IsClipboardFormatAvailable(ViewerIgnoreFormat) ||
                DwordIsZero(HistoryFormat) || DwordIsZero(CloudFormat))
            {
                Remember(null, seq);
                Log.Write("clipboard: skipped private item");
                return;
            }
            if (Native.IsClipboardFormatAvailable(Native.CF_HDROP))
            {
                files = ReadFileList();
            }
            else
            {
                var formats = new List<uint>();
                for (uint f = 0; (f = Native.EnumClipboardFormats(f)) != 0 && formats.Count < 64;) formats.Add(f);
                var hasText = formats.Contains(Native.CF_UNICODETEXT);
                var hasImage = formats.Contains(PngFormat) || formats.Contains(Native.CF_DIB) || formats.Contains(Native.CF_DIBV5);
                var first = formats.Count > 0 ? formats[0] : 0;
                var imageFirst = first == PngFormat || first is Native.CF_DIB or Native.CF_DIBV5 or Native.CF_BITMAP;
                if (hasImage && (imageFirst || !hasText))
                {
                    if (formats.Contains(PngFormat)) png = Read(PngFormat);
                    if (png is null || !ImageCodec.IsPng(png))
                    {
                        png = null;
                        dib = formats.Contains(Native.CF_DIBV5) ? Read(Native.CF_DIBV5) : Read(Native.CF_DIB);
                    }
                }
                if (png is null && dib is null && hasText)
                {
                    var raw = Read(Native.CF_UNICODETEXT);
                    if (raw is not null)
                    {
                        var s = Encoding.Unicode.GetString(raw);
                        var nul = s.IndexOf('\0');
                        text = nul >= 0 ? s[..nul] : s;
                    }
                    // The same text with formatting: the CF_HTML fragment and RTF (PROTOCOL.md §12.5).
                    if (formats.Contains(HtmlFormat)) html = CfHtml.Fragment(Read(HtmlFormat));
                    if (formats.Contains(RtfFormat)) rtf = RtfBytes(Read(RtfFormat));
                }
            }
        }
        finally { Native.CloseClipboard(); }

        if (files is not null)
        {
            var key = files.Count == 0 ? null : FilesKey(files);
            if (key is null || key == _lastKey)
            {
                Remember(key, seq);
                return;
            }
            Remember(key, seq);
            Copied?.Invoke(new CopiedContent.Files(files, Clock.NowMs()));
            return;
        }

        string? announced = null;
        try
        {
            if (text is { Length: > 0 })
            {
                var key = ContentKey.Text(text);
                if (key == _lastKey)
                {
                    Remember(key, seq);
                    Log.Write("clipboard: the same text again, not a new copy");
                    return;
                }
                Remember(key, seq);
                Copied?.Invoke(new CopiedContent.Text(text, key, html, rtf));
                return;
            }
            if (png is null && dib is null)
            {
                Remember(null, seq);
                return;
            }
            // The pixels first: the same picture set again (as a bitmap, then as PNG) is not a new copy, and is not even
            // announced to the other devices.
            var pixels = dib is not null ? ImageCodec.DibToBgra(dib) : await ImageCodec.DecodeAsync(png!);
            if (generation != _generation) return;
            if (pixels is not { } bmp)
            {
                Remember(null, seq);
                return;
            }
            var imageKey = ContentKey.Pixels(bmp.Bgra, bmp.W, bmp.H);
            if (imageKey == _lastKey)
            {
                Remember(imageKey, seq);
                Log.Write("clipboard: the same image again, not a new copy");
                return;
            }
            Remember(imageKey, seq);
            // Large images: the other devices show "Receiving…" while this PC is still encoding.
            announced = ImageStarting();
            png ??= await ImageCodec.EncodeAsync(bmp.Bgra, bmp.W, bmp.H, jpeg: false);
            if (generation != _generation)
            {
                ImageCancelled(announced);
                return;
            }
            Copied?.Invoke(new CopiedContent.Image(png, "image/png", bmp.W, bmp.H, announced));
        }
        catch (Exception e)
        {
            ImageCancelled(announced);
            Log.Write("clipboard: image conversion failed: " + e.Message);
        }
    }

    void Remember(string? key, uint seq)
    {
        if (key is null || key != _lastKey) Changed?.Invoke();
        _lastKey = key;
        _lastKeySeq = seq;
    }

    /// <summary>Writes a clip to the clipboard, marked so Nearclip never picks it up again. Returns false when nothing
    /// was written: the clipboard already holds the same content, or it could not be opened.</summary>
    /// <param name="always">Writes it even when the same content is there: the user chose it, and the same text can be there
    /// with or without its formats.</param>
    public async Task<bool> WriteAsync(Clip clip, byte[]? blob, bool always = false)
    {
        if (clip.IsExpired(Clock.NowMs())) return false;
        byte[]? dib = null;
        string? key;
        if (clip.IsImage)
        {
            if (blob is null) return false;
            key = null;
            try
            {
                var d = await ImageCodec.DecodeAsync(blob);
                key = ContentKey.Pixels(d.Bgra, d.W, d.H);
                dib = ImageCodec.BgraToDibV5(d.Bgra, d.W, d.H);
            }
            catch (Exception e) { Log.Write("clipboard: decode failed: " + e.Message); }
            key ??= ContentKey.Of(clip);
        }
        else
        {
            key = ContentKey.Text(clip.Text ?? "");
        }
        if (!always && key is not null && key == _lastKey && Native.GetClipboardSequenceNumber() == _lastKeySeq)
        {
            Log.Write("clipboard: already holds this clip, not written again");
            return false;
        }
        if (!Open())
        {
            Log.Write("clipboard: could not open for writing");
            return false;
        }
        ReplacedKnownContent = _lastKey is not null && Native.GetClipboardSequenceNumber() == _lastKeySeq;
        try
        {
            Native.EmptyClipboard();
            if (clip.IsText)
            {
                SetData(Native.CF_UNICODETEXT, Encoding.Unicode.GetBytes((clip.Text ?? "") + "\0"));
                // Every format the clip carries (PROTOCOL.md §12.5); codes carry none.
                if (!clip.IsCode && clip.Html is { } h) SetData(HtmlFormat, CfHtml.Envelope(h));
                if (!clip.IsCode && B64u.Decode(clip.Rtf) is { Length: > 0 } r) SetData(RtfFormat, [.. r, 0]);
            }
            else if (blob is not null)
            {
                SetData(clip.Mime == "image/jpeg" ? JfifFormat : PngFormat, blob);
                if (dib is not null) SetData(Native.CF_DIBV5, dib);
            }
            SetData(MarkerFormat, Encoding.UTF8.GetBytes(clip.Id));
            if (clip.IsCode) {
                SetData(ExcludeFormat, new byte[4]);
                SetData(HistoryFormat, new byte[4]);
                SetData(CloudFormat, new byte[4]);
            }
            else if (clip.IsSensitive)
            {
                // Sensitive text stays out of Windows clipboard history and the cloud clipboard (PROTOCOL.md §12.6).
                SetData(HistoryFormat, new byte[4]);
                SetData(CloudFormat, new byte[4]);
            }
        }
        finally
        {
            Native.CloseClipboard();
            _ownSeq = Native.GetClipboardSequenceNumber();
            _lastSeq = _ownSeq;
            _generation++;
            Remember(key, _ownSeq);
        }
        if (clip.IsCode) _ = ExpireCodeAsync(clip, _ownSeq);
        return true;
    }

    /// <summary>Text recognized on this device (Copy text), marked as Nearclip's own write so it is not sent.</summary>
    public Task<bool> WriteTextAsync(string text) => WriteAsync(new Clip(Ids.New(), Clock.NowMs(), "", "text", Text: text), null, always: true);

    /// <summary>A copied batch from another computer as files (CF_HDROP, copy), marked as Nearclip's own write so it is
    /// not sent back (PROTOCOL.md §12.7).</summary>
    public bool WriteFiles(string batch, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return false;
        var key = FilesKey(paths);
        if (!Open())
        {
            Log.Write("clipboard: could not open for writing files");
            return false;
        }
        try
        {
            Native.EmptyClipboard();
            SetData(Native.CF_HDROP, DropFiles(paths));
            SetData(DropEffectFormat, BitConverter.GetBytes(1u)); // DROPEFFECT_COPY
            SetData(MarkerFormat, Encoding.UTF8.GetBytes(batch));
        }
        finally
        {
            Native.CloseClipboard();
            _ownSeq = Native.GetClipboardSequenceNumber();
            _lastSeq = _ownSeq;
            _generation++;
            Remember(key, _ownSeq);
        }
        return true;
    }

    /// <summary>DROPFILES followed by the NUL-terminated UTF-16 paths and a final NUL.</summary>
    static byte[] DropFiles(IReadOnlyList<string> paths)
    {
        var list = Encoding.Unicode.GetBytes(string.Concat(paths.Select(p => p + "\0")) + "\0");
        var data = new byte[20 + list.Length];
        BitConverter.GetBytes(20).CopyTo(data, 0);   // pFiles
        BitConverter.GetBytes(1).CopyTo(data, 16);   // fWide
        list.CopyTo(data, 20);
        return data;
    }

    async Task ExpireCodeAsync(Clip clip, uint written) {
        await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(clip.Ts + 180_000 - Clock.NowMs(), 0, 240_000)));
        // Only our original clipboard write may be cleared. A newer copy, even of the same digits, wins.
        if (Native.GetClipboardSequenceNumber() != written || !Open()) return;
        try {
            if (Native.GetClipboardSequenceNumber() != written) return;
            var raw = Read(Native.CF_UNICODETEXT);
            if (raw is not null && Encoding.Unicode.GetString(raw).TrimEnd('\0') == clip.Text) Native.EmptyClipboard();
        } finally { Native.CloseClipboard(); }
    }

    static void SetData(uint format, byte[] data)
    {
        var h = Native.GlobalAlloc(Native.GMEM_MOVEABLE, (UIntPtr)Math.Max(1, data.Length));
        if (h == IntPtr.Zero) return;
        var p = Native.GlobalLock(h);
        Marshal.Copy(data, 0, p, data.Length);
        Native.GlobalUnlock(h);
        if (Native.SetClipboardData(format, h) == IntPtr.Zero) Native.GlobalFree(h);
    }
}
