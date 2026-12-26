using System.Diagnostics;
using System.Text;
using Microsoft.UI.Dispatching;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>What a clip from another device replaced on this PC's clipboard (DESIGN.md §8.3).</summary>
/// <param name="Earlier">The history item that was there.</param>
/// <param name="By">The one that took its place.</param>
/// <param name="Device">Name of the device it came from.</param>
internal sealed record ReplacedClip(string Earlier, string By, string Device);

/// <summary>What a person can do with items of the history (DESIGN.md §8.1–8.3, 8.5).</summary>
internal sealed partial class AppModel
{
    /// <summary>The longest text shown as a QR code (DESIGN.md §8.1).</summary>
    const int MaxQrBytes = 1000;

    // ------------------------------------------------------------------ this PC's clipboard

    readonly DispatcherQueueTimer _replacedTimer;
    /// <summary>The history item this PC's clipboard holds, as far as Nearclip knows.</summary>
    string? _onClipboard;

    /// <summary>What the newest clip from another device replaced here, while it can be put back.</summary>
    public ReplacedClip? Replaced { get; private set; }

    /// <summary>Whether "Undo" puts back what this clip replaced.</summary>
    public bool CanUndo(StoredClip sc) => Replaced?.By == sc.Id;

    /// <summary>The clipboard holds something else now. An offer to put something back ends with it.</summary>
    public void ClipboardChanged() => SetClipboard(null);

    void SetClipboard(string? id, ReplacedClip? replaced = null)
    {
        _onClipboard = IsCollecting ? null : id;
        if (replaced == Replaced) return;
        Replaced = replaced;
        _replacedTimer.Stop();
        if (replaced is not null) _replacedTimer.Start();
        Raise(ModelChange.Notice);
    }

    /// <summary>Writes a clip from another device to the clipboard and remembers what it replaced. False when the same was
    /// there already.</summary>
    async Task<bool> ApplyAsync(StoredClip sc, byte[]? blob)
    {
        var earlier = _onClipboard;
        if (WriteClipboard is not { } write) return true;
        if (!await write(_node.WithFormats(sc).Clip, blob, false))
        {
            _onClipboard ??= sc.Id;
            return false;
        }
        // Codes are gone after three minutes, and what Nearclip skipped or did not read is unknown.
        var known = earlier != sc.Id && ReplacedKnownContent?.Invoke() == true && History.Find(earlier) is { Clip.IsCode: false } there && !there.IsExpired(Clock.NowMs());
        SetClipboard(sc.Id, known ? new ReplacedClip(earlier!, sc.Id, SourceName(sc)) : null);
        return true;
    }

    /// <summary>"Undo": puts back what a clip from another device replaced, on this PC only.</summary>
    public async Task<bool> UndoReplacedAsync()
    {
        if (Replaced is { } r && History.Find(r.Earlier) is { } earlier && await PutAsync(earlier)) return true;
        SetClipboard(_onClipboard);
        return false;
    }

    // ------------------------------------------------------------------ taking back (DESIGN.md §11.11, PROTOCOL.md §16.8)

    /// <summary>For so long an item can be taken back.</summary>
    const long TakeBackMs = 60 * 60_000;

    /// <summary>Takes what the clipboard holds off it, if that is still what Nearclip knows.</summary>
    public Func<bool>? ClearClipboard { get; set; }

    /// <summary>The copies of an item from the last hour, wherever they were made.</summary>
    public List<string> RecentCopies(ClipItem item) =>
        (History.ItemOf(item.Id) ?? item).Copies.Where(c => c.OrderingTs > Clock.NowMs() - TakeBackMs).Select(c => c.Id).ToList();

    /// <summary>Deletes them on all devices at once, and takes them off the clipboards.</summary>
    public void TakeBack(ClipItem item)
    {
        if (RecentCopies(item) is not { Count: > 0 } ids) return;
        _node.Delete(ids, back: true);
        if (OlderDevices(NearclipNode.FolderRulesVersion) is { } names) Show(Loc.F("TakenBackOld", names), NoticeTone.Warning);
        else Show(Loc.S("TakenBack"), NoticeTone.Success);
    }

    /// <summary>Something was taken back, here or elsewhere. When this clipboard still holds it, nothing stays there, or what was there before comes back.</summary>
    async Task TookBackAsync(IReadOnlyList<string> ids)
    {
        if (_onClipboard is not { } held || !ids.Contains(held)) return;
        var earlier = Replaced is { } replaced && replaced.By == held ? History.Find(replaced.Earlier) : null;
        if (ClearClipboard?.Invoke() == true && earlier is not null) await PutAsync(earlier);
    }

    /// <summary>Pasting in order (DESIGN.md §9.1). While a list is open, what is copied in Nearclip goes into it like any other copy.</summary>
    public PasteInOrder? InOrder { get; set; }

    bool IsCollecting => InOrder?.IsCollecting == true;

    /// <summary>A list for pasting in order takes the clipboard over. Returns the history item that is on it, as far as that is
    /// known.</summary>
    public string? HandOverClipboard()
    {
        var id = _onClipboard;
        SetClipboard(null);
        return id;
    }

    /// <summary>What was on the clipboard before the list comes back. False when it is gone. Codes and sensitive text, which would have
    /// been cleared meanwhile, count as gone.</summary>
    public async Task<bool> PutBackAsync(string? id) =>
        History.Find(id) is { } earlier && !_deleting.Contains(earlier.Id) && !earlier.Clip.IsCode &&
        !(earlier.Clip.IsSensitive && Settings.ClearSensitive) && await PutAsync(earlier, pastList: true);

    /// <summary>Writes a clip of the history to this PC's clipboard only, even when the same text is there.</summary>
    /// <param name="pastList">On the clipboard itself, although a list for pasting in order may be open.</param>
    public async Task<bool> PutAsync(StoredClip sc, bool pastList = false)
    {
        if (sc.IsExpired(Clock.NowMs())) return false;
        var blob = sc.Clip.IsImage ? _node.ReadBlob(sc.Id) : null;
        if (sc.Clip.IsImage && blob is null) return false;
        var written = await WriteAsync(Filled(_node.WithFormats(sc).Clip), blob, pastList);
        _node.NoteClipboardWritten();
        if (written) SetClipboard(sc.Id);
        return written;
    }

    async Task<bool> WriteAsync(Clip clip, byte[]? blob, bool pastList = false)
    {
        if (!pastList && InOrder is { IsCollecting: true } list) return await list.WriteAsync(clip, blob);
        return WriteClipboard is { } write && await write(clip, blob, true);
    }

    /// <summary>Text that was found in an image, on this PC's clipboard only and marked as Nearclip's own, so that it is not sent.</summary>
    async Task<bool> CopyHereAsync(string text)
    {
        var sensitive = Settings.DetectSensitive ? SensitiveText.Detect(text) : null;
        if (!await WriteAsync(new Clip(Ids.New(), Clock.NowMs(), DeviceId, "text", Text: text, Sensitive: sensitive), null)) return false;
        _node.NoteClipboardWritten();
        return true;
    }

    // ------------------------------------------------------------------ ways to copy

    /// <summary>A link without its tracking parameters when "Remove tracking from links" is on; null when nothing changes.</summary>
    string? Cleaned(string text) => Settings.CleanLinks ? TextTools.CleanLink(text) : null;

    /// <summary>A snippet as it is copied, dragged or sent: with its placeholders filled in. Other clips stay as they are.</summary>
    public Clip Filled(Clip clip) => clip is { IsSnippet: true, Text: { } text } && TextTools.HasPlaceholder(text)
        ? clip with { Text = TextTools.Fill(text, TextTools.PlaceholderValues(DateTime.Now, Format.Regional, _node.NewestText())) }
        : clip;

    /// <summary>Writes a history item to this PC's clipboard.</summary>
    public Task<bool> CopyAsync(ClipItem item) => PutAsync(item.Clip);

    /// <summary>The pinned item with this clip, for its shortcut (DESIGN.md §9.2).</summary>
    public StoredClip? FindPinned(string id) => History.Find(id) is { Pinned: true } sc && !_deleting.Contains(id) ? sc : null;

    /// <summary>"Copy" on a code offer: to this PC's clipboard only.</summary>
    public Task CopyCodeAsync(StoredClip sc) => PutAsync(sc);

    /// <summary>Without the HTML and RTF it was copied with.</summary>
    public Task<bool> CopyPlainAsync(ClipItem item) => PutAsync(item.Clip with { HasFormats = false });

    /// <summary>Something made from an item: its link without tracking, or its color written another way.</summary>
    public async Task<bool> CopyValueAsync(ClipItem item, string value)
    {
        if (!await PutAsync(item.Clip with { Clip = item.Clip.Clip with { Text = value, Snippet = null }, HasFormats = false })) return false;
        ClipboardChanged();
        return true;
    }

    /// <summary>Joins the texts in the order they were selected, copies the result here and sends it like a new copy. Images are
    /// left out.</summary>
    public async Task<bool> CopyTogetherAsync(IReadOnlyList<ClipItem> items)
    {
        var clips = items.Where(i => i.Clip.Clip.IsText).Select(i => Filled(i.Clip.Clip)).ToList();
        if (clips.Count == 0) return false;
        var text = string.Join("\r\n", clips.Select(c => c.Text));
        var sensitive = clips.Select(c => c.Sensitive).FirstOrDefault(s => s is { Length: > 0 });
        if (!await WriteAsync(new Clip(Ids.New(), Clock.NowMs(), DeviceId, "text", Text: text, Sensitive: sensitive), null)) return false;
        _node.NoteClipboardWritten();
        Show(Loc.F("CopiedTogether", clips.Count) + (clips.Count < items.Count ? " · " + Loc.S("ImagesLeftOut") : ""), NoticeTone.Success);
        LocalCopy(new CopiedContent.Text(text, ContentKey.Text(text)));
        return true;
    }

    /// <summary>Codes and hidden sensitive text cannot be selected (DESIGN.md §8.2).</summary>
    public bool CanSelect(ClipItem item) => !item.Clip.Clip.IsCode && !IsMasked(item);

    /// <summary>The lines or cells of a text, to be pasted one after another (DESIGN.md §11.8). Nobody does that with a text of megabytes.</summary>
    public List<string> Pieces(ClipItem item) =>
        CanSelect(item) && Filled(item.Clip.Clip).Text is { } text && Encoding.UTF8.GetByteCount(text) <= 1_000_000 ? ItemKinds.Pieces(text).ToList() : [];

    /// <summary>The text to show as a QR code: short enough for one, and nothing sensitive.</summary>
    public string? QrText(ClipItem item) =>
        item.Clip.Clip is { IsText: true, IsCode: false, IsSensitive: false } clip && Filled(clip).Text is { Length: > 0 } text &&
        Encoding.UTF8.GetByteCount(text) <= MaxQrBytes ? text : null;

    // ------------------------------------------------------------------ links on other devices (PROTOCOL.md §13.2)

    /// <summary>Connected devices that open links and that this PC sends to.</summary>
    public IEnumerable<MemberRecord> OpenTargets => OtherMembers.Where(m => IsOnline(m.Id) && _node.SupportsOpen(m.Id) && _node.PolicyFor(m.Id).Send);

    /// <summary>Opens a web or phone link on another device and says what became of it.</summary>
    public async Task OpenOnAsync(string url, MemberRecord device)
    {
        var (text, tone) = await _node.OpenLinkAsync(url, device.Id) switch
        {
            OpenResult.Opened => ("OpenOnDone", NoticeTone.Success),
            OpenResult.Tap => ("OpenOnTap", NoticeTone.Info),
            OpenResult.Refused => ("OpenOnRefused", NoticeTone.Warning),
            _ => ("OpenOnFailed", NoticeTone.Warning),
        };
        Show(Loc.F(text, DeviceNameOf(device.Id)), tone);
    }

    /// <summary>Another device asks this PC to open a link. The engine has checked the request; nothing but web links opens here
    /// all the same.</summary>
    async Task OpenRequestedAsync(NodeEvent.OpenRequest request)
    {
        var opened = Uri.TryCreate(request.Url, UriKind.Absolute, out var link) &&
            (link.Scheme == Uri.UriSchemeHttp || link.Scheme == Uri.UriSchemeHttps) && OpenLink is { } open && await open(link);
        _node.AnswerOpen(request.Id, opened ? OpenResult.Opened : OpenResult.Failed);
        if (opened) OnLinkOpened?.Invoke(request.From, link!);
    }

    // ------------------------------------------------------------------ calendar

    static string CalendarFolder() => SharedFolder("Calendar");

    /// <summary>Hands an event to the user's calendar app, which shows it before it is saved.</summary>
    public static Task AddToCalendarAsync(CalendarEvent e) => Task.Run(() =>
    {
        try
        {
            // The calendar app has read the event before by now.
            DeleteFolder(CalendarFolder());
            var folder = Directory.CreateDirectory(CalendarFolder()).FullName;
            var file = Path.Combine(folder, Ids.New() + ".ics");
            File.WriteAllText(file, e.ToIcs(DateTime.UtcNow));
            // Without a calendar app Windows itself says so.
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true, ErrorDialog = true });
        }
        catch (Exception ex) { Log.Write("calendar event: " + ex.Message); }
    });

    // ------------------------------------------------------------------ text in images (PROTOCOL.md §13.4)

    public ImageTextReader ImageReader { get; }
}
