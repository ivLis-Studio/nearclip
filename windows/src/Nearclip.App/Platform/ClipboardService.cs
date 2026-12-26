using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Dispatching;
using Nearclip.Core;

namespace Nearclip.App.Platform;

internal abstract record CopiedContent
{
    /// <summary>The name of the app it was copied from (DESIGN.md §9.6), if known.</summary>
    public string? App { get; init; }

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
/// (§12.7). For pasting in order (DESIGN.md §9.1) an item is only promised: Windows asks for it when an app takes it.</summary>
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

    /// <summary>Codes (PROTOCOL.md §11) and sensitive text (§14.8) leave the clipboard after this time.</summary>
    public const long ClearAfterMs = 180_000;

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
    Task _reading = Task.CompletedTask;
    /// <summary>The formats of a promised item that nobody has asked for yet.</summary>
    Dictionary<uint, byte[]>? _promise;
    /// <summary>What the promised item holds (<see cref="ContentKey"/>).</summary>
    string? _promisedKey;
    /// <summary>The item whose turn is next, and its formats.</summary>
    (QueuedClip Item, Task<List<(uint Format, byte[] Data)>> Formats)? _prepared;
    /// <summary>A change of the clipboard that nobody announced, seen when an item was about to be promised.</summary>
    uint _unannounced;

    public Func<bool> IsPaused { get; set; } = () => false;
    public Func<IReadOnlyCollection<string>> IgnoredApps { get; set; } = () => [];
    /// <summary>The kind of sensitive information a text is (PROTOCOL.md §12.6); null: none, or the user does not want to know.</summary>
    public Func<string, string?> DetectSensitive { get; set; } = _ => null;
    /// <summary>"Clear them from the clipboard too" (PROTOCOL.md §14.8).</summary>
    public Func<bool> ClearsSensitive { get; set; } = () => false;
    /// <summary>The open list for pasting in order. It gets every copy, also those that are not sent: while syncing is paused, and the
    /// same text again.</summary>
    public ICopyList? List { get; set; }
    /// <summary>An image copy is about to be encoded: returns an announcement id (PROTOCOL.md §6.6) or null.</summary>
    public Func<string?> ImageStarting { get; set; } = () => null;
    /// <summary>The announced image will not be sent (unreadable, or replaced by a newer copy).</summary>
    public Action<string?> ImageCancelled { get; set; } = _ => { };
    public event Action<CopiedContent>? Copied;
    /// <summary>The clipboard holds something else than before, whether Nearclip copied it, read it or skipped it.</summary>
    public event Action? Changed;
    /// <summary>An app took a format of the promised item; true: the last one.</summary>
    public event Action<bool>? Taken;
    /// <summary>Whether the last write replaced what Nearclip had last read or written: false when something was there that it
    /// skipped or had not looked at yet.</summary>
    public bool ReplacedKnownContent { get; private set; }

    public ClipboardService(MessageWindow window, DispatcherQueue ui)
    {
        _window = window;
        _debounce = ui.CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(120);
        _debounce.IsRepeating = false;
        // The items of a list keep their order, even when a picture takes long to read and a text is copied meanwhile.
        _debounce.Tick += (_, _) => _reading = List is null ? ReadAsync() : ReadAfterAsync(_reading);
        _window.ClipboardChanged += () => { _debounce.Stop(); _debounce.Start(); };
        _window.RenderFormat += Render;
        _window.RenderAllFormats += RenderAll;
        _window.ClipboardTaken += () => _promise = null;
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

    async Task ReadAfterAsync(Task earlier)
    {
        await Task.WhenAny(earlier); // whatever became of it
        await ReadAsync();
    }

    async Task ReadAsync()
    {
        var seq = Native.GetClipboardSequenceNumber();
        if (seq == _lastSeq || seq == _ownSeq) return;
        _lastSeq = seq;
        var generation = ++_generation;
        var paused = IsPaused();
        if (paused && List is null)
        {
            Remember(null, seq);
            return;
        }
        var program = SourceApp.Path();
        var owner = Path.GetFileName(program);
        if (owner is not null && IgnoredApps().Any(a => string.Equals(a, owner, StringComparison.OrdinalIgnoreCase)))
        {
            Remember(null, seq);
            // A password manager also takes back what it had put there.
            if (Native.CountClipboardFormats() == 0) List?.Emptied();
            else List?.LeaveOut(files: false);
            Log.Write("clipboard: skipped copy from ignored app " + owner);
            return;
        }
        string? text = null;
        string? html = null;
        byte[]? rtf = null;
        List<string>? files = null;
        byte[]? png = null, dib = null;
        bool own, isPrivate;
        if (!Open())
        {
            Remember(null, seq);
            List?.LeaveOut(files: false);
            Log.Write("clipboard: busy");
            return;
        }
        try
        {
            // A clip of Nearclip's, set again by another app together with its marker (a clipboard manager restoring
            // it): never sent back out. Which one it is, is not known. A list takes it like any copy.
            own = Native.IsClipboardFormatAvailable(MarkerFormat);
            if (own && List is null)
            {
                Remember(null, seq);
                return;
            }
            isPrivate = Native.IsClipboardFormatAvailable(ExcludeFormat) || Native.IsClipboardFormatAvailable(ViewerIgnoreFormat) ||
                DwordIsZero(HistoryFormat) || DwordIsZero(CloudFormat);
            if (isPrivate && !own)
            {
                Remember(null, seq);
                List?.LeaveOut(files: false);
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
                if (formats.Count == 0)
                {
                    Remember(null, seq);
                    List?.Emptied();
                    return;
                }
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
            // Content that an app only promised counts as a change once it is read.
            _lastSeq = seq = Native.GetClipboardSequenceNumber();
        }
        finally { Native.CloseClipboard(); }

        var send = !paused && !own;
        var app = send ? SourceApp.Name(program) : null;
        if (files is not null)
        {
            List?.LeaveOut(files: true);
            var key = files.Count == 0 ? null : FilesKey(files);
            if (key is null || key == _lastKey || !send)
            {
                Remember(send ? key : null, seq);
                return;
            }
            Remember(key, seq);
            Copied?.Invoke(new CopiedContent.Files(files, Clock.NowMs()));
            return;
        }

        string? announced = null;
        var listed = List is null;
        try
        {
            if (text is { Length: > 0 })
            {
                var key = ContentKey.Text(text);
                var sensitive = DetectSensitive(text);
                if (sensitive is not null && send && ClearsSensitive()) _ = ClearAsync(text, seq, ClearAfterMs, ClearsSensitive);
                Listed(new QueuedClip(new Clip(Ids.New(), Clock.NowMs(), "", "text", Text: text, Html: html, Rtf: rtf is null ? null : B64u.Encode(rtf),
                    Sensitive: sensitive), key, expiresAt: sensitive is null ? null : Clock.NowMs() + Wire.SensitiveLifetimeMs));
                if (!send)
                {
                    Remember(null, seq);
                    return;
                }
                if (key == _lastKey)
                {
                    Remember(key, seq);
                    Log.Write("clipboard: the same text again, not a new copy");
                    return;
                }
                Remember(key, seq);
                Copied?.Invoke(new CopiedContent.Text(text, key, html, rtf) { App = app });
                return;
            }
            if (png is null && dib is null)
            {
                Remember(null, seq);
                Listed(null);
                return;
            }
            // The pixels first: the same picture set again (as a bitmap, then as PNG) is not a new copy, and is not even
            // announced to the other devices.
            var pixels = dib is not null ? ImageCodec.DibToBgra(dib) : await ImageCodec.DecodeAsync(png!);
            if (generation != _generation && listed) return;
            if (pixels is not { } bmp)
            {
                Remember(null, seq);
                Listed(null);
                return;
            }
            var imageKey = ContentKey.Pixels(bmp.Bgra, bmp.W, bmp.H);
            var again = imageKey == _lastKey;
            // Large images: the other devices show "Receiving…" while this PC is still encoding.
            if (send && !again) announced = ImageStarting();
            Task<byte[]>? encoding = null;
            if (!listed || (send && !again)) encoding = png is null ? ImageCodec.EncodeAsync(bmp.Bgra, bmp.W, bmp.H, jpeg: false) : Task.FromResult(png);
            Listed(new QueuedClip(new Clip(Ids.New(), Clock.NowMs(), "", "image", Mime: "image/png", W: bmp.W, H: bmp.H), imageKey, encoding));
            if (!send)
            {
                Remember(null, seq);
                return;
            }
            if (again)
            {
                Remember(imageKey, seq);
                Log.Write("clipboard: the same image again, not a new copy");
                return;
            }
            Remember(imageKey, seq);
            png = await encoding!;
            if (generation != _generation)
            {
                ImageCancelled(announced);
                return;
            }
            Copied?.Invoke(new CopiedContent.Image(png, "image/png", bmp.W, bmp.H, announced) { App = app });
        }
        catch (Exception e)
        {
            ImageCancelled(announced);
            Listed(null);
            Log.Write("clipboard: image conversion failed: " + e.Message);
        }

        // Every copy is one item of the list. Something private is only taken back when it is the list's own, put there again.
        void Listed(QueuedClip? item)
        {
            if (listed) return;
            listed = true;
            if (item is null || (isPrivate && item.Key != _promisedKey)) List?.LeaveOut(files: false);
            else List?.Add(item);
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
            (dib, key) = await BitmapAsync(blob);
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
            foreach (var (format, data) in Formats(clip, blob, dib)) SetData(format, data);
            SetData(MarkerFormat, Encoding.UTF8.GetBytes(clip.Id));
            if (clip.IsCode) KeepPrivate();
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
        if (clip.IsCode) _ = ClearAsync(clip.Text, _ownSeq, Math.Clamp(clip.Ts + ClearAfterMs - Clock.NowMs(), 0, 240_000), () => true);
        else if (clip.IsSensitive && ClearsSensitive()) _ = ClearAsync(clip.Text, _ownSeq, ClearAfterMs, ClearsSensitive);
        return true;
    }

    /// <summary>The pixels of a picture as a bitmap for the clipboard, and what it shows.</summary>
    static async Task<(byte[]? Dib, string? Key)> BitmapAsync(byte[] blob)
    {
        try
        {
            return await Task.Run(async () =>
            {
                var d = await ImageCodec.DecodeAsync(blob);
                return (ImageCodec.BgraToDibV5(d.Bgra, d.W, d.H), ContentKey.Pixels(d.Bgra, d.W, d.H));
            });
        }
        catch (Exception e)
        {
            Log.Write("clipboard: decode failed: " + e.Message);
            return (null, null);
        }
    }

    /// <summary>Every format a clip carries (PROTOCOL.md §12.5); codes carry none but the text.</summary>
    static IEnumerable<(uint Format, byte[] Data)> Formats(Clip clip, byte[]? blob, byte[]? dib)
    {
        if (clip.IsText)
        {
            yield return (Native.CF_UNICODETEXT, Encoding.Unicode.GetBytes((clip.Text ?? "") + "\0"));
            if (!clip.IsCode && clip.Html is { } h) yield return (HtmlFormat, CfHtml.Envelope(h));
            if (!clip.IsCode && B64u.Decode(clip.Rtf) is { Length: > 0 } r) yield return (RtfFormat, [.. r, 0]);
        }
        else if (blob is not null)
        {
            yield return (clip.Mime == "image/jpeg" ? JfifFormat : PngFormat, blob);
            if (dib is not null) yield return (Native.CF_DIBV5, dib);
        }
    }

    /// <summary>Away from the Windows clipboard history, the cloud and other clipboard managers (PROTOCOL.md §8).</summary>
    static void KeepPrivate()
    {
        SetData(ExcludeFormat, new byte[4]);
        SetData(HistoryFormat, new byte[4]);
        SetData(CloudFormat, new byte[4]);
    }

    // ------------------------------------------------------------------ promises (DESIGN.md §9.1)

    /// <summary>Gets an item ready before its turn, because a large picture takes longer than it takes from Ctrl to V. Null: forgets it.</summary>
    public void Prepare(QueuedClip? item)
    {
        if (item is null) _prepared = null;
        else _ = PrepareAsync(item);
    }

    Task<List<(uint Format, byte[] Data)>> PrepareAsync(QueuedClip item)
    {
        if (_prepared is not { } ready || ready.Item != item) _prepared = ready = (item, FormatsAsync(item));
        return ready.Formats;
    }

    static async Task<List<(uint Format, byte[] Data)>> FormatsAsync(QueuedClip item)
    {
        byte[]? blob = null, dib = null;
        if (item.Picture is { } picture)
        {
            blob = await picture;
            (dib, var key) = await BitmapAsync(blob);
            // The same picture put back by another app is known by its pixels.
            if (key is not null) item.Key = key;
        }
        return Formats(item.Clip, blob, dib).ToList();
    }

    /// <summary>Puts an item on the clipboard without its content: Windows asks this window for a format at the moment an app takes it
    /// (delayed rendering). False: not now, because the clipboard is busy, holds a copy that has not been read yet, or something else is
    /// wanted meanwhile. Then it is worth another try a moment later.</summary>
    /// <param name="put">Called when the item is there, before any app can ask for it.</param>
    public async Task<bool> PromiseAsync(QueuedClip item, Func<bool> wanted, Action put)
    {
        var formats = await PrepareAsync(item);
        if (!wanted() || !Native.OpenClipboard(_window.Handle)) return false;
        try
        {
            var seq = Native.GetClipboardSequenceNumber();
            if (seq != _lastSeq && seq != _ownSeq && (_debounce.IsRunning || seq != _unannounced))
            {
                // Windows announces a copy a moment after it was made. Without an announcement it only counts a promise that another app
                // kept, and there is nothing to read.
                _unannounced = seq;
                return false;
            }
            Native.EmptyClipboard();
            foreach (var (format, _) in formats) Native.SetClipboardData(format, IntPtr.Zero);
            SetData(MarkerFormat, Encoding.UTF8.GetBytes(item.Clip.Id));
            KeepPrivate();
            _promise = formats.ToDictionary(f => f.Format, f => f.Data);
            _promisedKey = item.Key;
            _prepared = null;
            put();
        }
        finally { Native.CloseClipboard(); }
        _ownSeq = _lastSeq = Native.GetClipboardSequenceNumber();
        return true;
    }

    /// <summary>An app takes a promised format and waits for it, with the clipboard open.</summary>
    void Render(uint format)
    {
        if (_promise is not { } promise || !promise.Remove(format, out var data)) return;
        SetData(format, data);
        // This counts as a change, though not as one that is announced.
        _ownSeq = _lastSeq = Native.GetClipboardSequenceNumber();
        Taken?.Invoke(promise.Count == 0);
    }

    /// <summary>Takes the item of a list off the clipboard. False: something else is there by now, or the clipboard is busy.</summary>
    public bool Withdraw() => Empty(() => Native.GetClipboardOwner() == _window.Handle);

    /// <summary>The same for what Nearclip read or wrote last, because it was taken back (PROTOCOL.md §16.8).</summary>
    public bool Clear() => Empty(() => _lastKey is not null && Native.GetClipboardSequenceNumber() == _lastKeySeq);

    bool Empty(Func<bool> isStillThere)
    {
        if (!Open()) return false;
        try
        {
            if (!isStillThere()) return false;
            Native.EmptyClipboard();
        }
        finally { Native.CloseClipboard(); }
        // The list must not take this for a password manager that cleared the clipboard, and go on.
        _ownSeq = _lastSeq = Native.GetClipboardSequenceNumber();
        Remember(null, _ownSeq);
        return true;
    }

    /// <summary>Nearclip quits: the item stays on the clipboard with its content.</summary>
    void RenderAll()
    {
        if (_promise is not { Count: > 0 } promise || !Open()) return;
        try
        {
            if (Native.GetClipboardOwner() == _window.Handle)
                foreach (var (format, data) in promise) SetData(format, data);
        }
        finally { Native.CloseClipboard(); }
        _promise = null;
    }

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

    /// <summary>Takes a code or sensitive text off the clipboard when its time is up (PROTOCOL.md §14.8).</summary>
    /// <param name="written">The sequence number of the clipboard while it held the text.</param>
    async Task ClearAsync(string? text, uint written, long after, Func<bool> still)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(after));
        // Only that copy may be cleared. A newer one, even of the same text, wins.
        if (!still() || Native.GetClipboardSequenceNumber() != written || !Open()) return;
        try
        {
            if (Native.GetClipboardSequenceNumber() != written) return;
            var raw = Read(Native.CF_UNICODETEXT);
            if (raw is null) return;
            var held = Encoding.Unicode.GetString(raw);
            var nul = held.IndexOf('\0');
            if ((nul >= 0 ? held[..nul] : held) == text) Native.EmptyClipboard();
        }
        finally { Native.CloseClipboard(); }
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
