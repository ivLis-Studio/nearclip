using System.Globalization;
using Microsoft.UI.Dispatching;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

internal enum HistoryDays { Any, Today, Yesterday, Week, Day }

/// <summary>The filters by device and date (DESIGN.md §9.4). They come on top of the kind and the search.</summary>
/// <param name="Device">The id of a device; null: all.</param>
/// <param name="Day">The day of <see cref="HistoryDays.Day"/>.</param>
internal sealed record HistoryScope(string? Device = null, HistoryDays Days = HistoryDays.Any, DateOnly Day = default)
{
    public static readonly HistoryScope All = new();

    public static DateOnly DayOf(StoredClip sc) => DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(sc.OrderingTs).LocalDateTime);

    public bool Contains(StoredClip sc)
    {
        if (Device is not null && sc.Clip.Src != Device) return false;
        if (Days == HistoryDays.Any) return true;
        var day = DayOf(sc);
        var today = DateOnly.FromDateTime(DateTime.Now);
        return Days switch
        {
            HistoryDays.Today => day >= today,
            HistoryDays.Yesterday => day == today.AddDays(-1),
            HistoryDays.Week => day > today.AddDays(-7),
            _ => day == Day,
        };
    }
}

/// <summary>The history of 1.7: folders for pinned items, filters by device and date, and taking back a deletion (DESIGN.md §9.4, §9.5,
/// §9.9).</summary>
internal sealed partial class AppModel
{
    // ------------------------------------------------------------------ taking back a deletion (§9.9)

    readonly DispatcherQueueTimer _undoTimer;
    /// <summary>Clips that are about to be deleted. They do not show any more.</summary>
    readonly HashSet<string> _deleting = [];
    /// <summary>Clips whose folder is about to be deleted.</summary>
    readonly HashSet<string> _leavingFolder = [];
    Action? _commit;

    /// <summary>"Deleted", for as long as that can be taken back.</summary>
    public string? DeletedText { get; private set; }

    /// <summary>Hides the items at once and deletes them on every device a moment later.</summary>
    public void Delete(IEnumerable<ClipItem> items)
    {
        var list = items.ToList();
        if (list.Count == 0) return;
        var ids = list.SelectMany(i => i.Ids).ToList();
        DeleteLater(list.Count == 1 ? Loc.S("DeletedOne") : Loc.F("DeletedMany", list.Count), _deleting, ids, () => _node.Delete(ids));
    }

    /// <summary>Deletes a folder of pinned items, which stay pinned.</summary>
    public void RemoveFolder(string folder)
    {
        // What another device moves meanwhile stays where that put it.
        DeleteLater(Loc.S("FolderDeleted") + ". " + Loc.S("FolderDeleteInfo"), _leavingFolder, InFolder(folder), () => _node.SetFolder(InFolder(folder), ""));
    }

    void DeleteLater(string text, HashSet<string> hidden, List<string> ids, Action commit)
    {
        CommitDeletion();
        hidden.UnionWith(ids);
        _commit = commit;
        DeletedText = text;
        _undoTimer.Start();
        RebuildItems();
        Raise(ModelChange.History | ModelChange.Notice);
    }

    /// <summary>Time is up, something else is deleted, or Nearclip quits.</summary>
    public void CommitDeletion()
    {
        if (_commit is not { } commit) return;
        // The engine reports it in a moment. Until then nothing of it may show up again.
        EndDeletion(forget: false);
        commit();
        Raise(ModelChange.Notice);
    }

    public bool UndoDeletion()
    {
        if (_commit is null) return false;
        EndDeletion(forget: true);
        RebuildItems();
        Raise(ModelChange.History | ModelChange.Notice);
        return true;
    }

    void EndDeletion(bool forget)
    {
        _undoTimer.Stop();
        _commit = null;
        DeletedText = null;
        if (!forget) return;
        _deleting.Clear();
        _leavingFolder.Clear();
    }

    // ------------------------------------------------------------------ folders for pinned items (§9.5)

    /// <summary>These clips are in another folder now, or have other keywords, a title or a picture.</summary>
    void Update(IReadOnlyList<StoredClip> clips)
    {
        var changed = clips.ToDictionary(c => c.Id);
        for (var i = 0; i < History.Count; i++)
            if (changed.TryGetValue(History[i].Id, out var clip)) History[i] = clip;
        RebuildItems();
        Raise(ModelChange.History);
    }

    /// <summary>The names in the order of the user's language.</summary>
    public List<string> Folders => Items.Where(i => i.Folder.Length > 0).Select(i => i.Folder).Distinct()
        .Order(StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true)).ToList();

    string FolderOf(StoredClip sc) => sc.Pinned && !_leavingFolder.Contains(sc.Id) ? sc.Folder : "";

    /// <summary>Also clips that are not pinned now: once they are again, they return to it.</summary>
    List<string> InFolder(string folder) => History.Where(c => c.Folder == folder).Select(c => c.Id).ToList();

    /// <summary>Moves items into a folder, or out of theirs with an empty name. What is not pinned yet is pinned with it.</summary>
    public void MoveTo(IReadOnlyCollection<ClipItem> items, string folder)
    {
        CommitDeletion();
        var pinnable = items.Where(i => i.Pinned || i.CanPin).ToList();
        foreach (var item in pinnable.Where(i => !i.Pinned)) TogglePin(item);
        var ids = pinnable.SelectMany(i => i.Ids).ToList();
        _leavingFolder.ExceptWith(ids);
        _node.SetFolder(ids, folder);
    }

    public void RenameFolder(string folder, string name)
    {
        name = GroupRules.FolderName(name);
        if (name.Length == 0 || name == folder) return;
        CommitDeletion();
        if (Settings.ClosedFolders.Remove(folder) && !Folders.Contains(name)) Settings.ClosedFolders.Add(name);
        Settings.Save();
        _node.SetFolder(InFolder(folder), name);
    }

    public bool IsFolderOpen(string folder) => !Settings.ClosedFolders.Contains(folder);

    public void SetFolderOpen(string folder, bool open)
    {
        if (open == IsFolderOpen(folder)) return;
        if (open) Settings.ClosedFolders.Remove(folder);
        else Settings.ClosedFolders.Add(folder);
        Settings.Save();
        Raise(ModelChange.History);
    }

    // ------------------------------------------------------------------ filters (§9.4)

    /// <summary>Every device that has items in the history, this one first.</summary>
    public List<(string Id, string Name)> HistoryDevices => Items.Select(i => i.Clip).DistinctBy(c => c.Clip.Src).Select(c => (Id: c.Clip.Src, Name: SourceName(c)))
        .OrderBy(d => d.Id == DeviceId ? 0 : 1).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The days that have items.</summary>
    public HashSet<DateOnly> HistoryDates => Items.Select(i => HistoryScope.DayOf(i.Clip)).ToHashSet();

    // ------------------------------------------------------------------ search and keywords (§10.1, §10.2)

    readonly HistorySearch _search = new();

    /// <summary>The items of a filter, newest first, or what a search finds among them, the best ones first. That is known at once unless the search has
    /// something new to go through. Null: the list was wanted once more meanwhile.</summary>
    public async Task<List<ClipItem>?> ItemsAsync(HistoryFilter filter, string query, HistoryScope scope)
    {
        var items = Items.Where(i => i.Matches(filter) && scope.Contains(i.Clip)).ToList();
        var searches = query.Trim().Length > 0;
        if (await _search.FindAsync(query, searches ? Searched(items).ToList() : []) is not { } results) return null;
        foreach (var item in items) (item.Search, item.Found) = (null, null);
        if (!searches) return items;
        var found = items.Zip(results).Where(i => i.Second.Rank is not null).OrderBy(i => i.Second.Rank).ToList();
        foreach (var (item, result) in found) (item.Search, item.Found) = (_search.Query, result.Line);
        return found.Select(i => i.First).ToList();
    }

    /// <summary>What the search goes through (PROTOCOL.md §15.4). A masked item is found by what it shows, so that a search cannot reveal it.</summary>
    IEnumerable<HistorySearch.Item> Searched(IEnumerable<ClipItem> items)
    {
        // Once for all of them, because reading a text of the app takes a moment.
        var (image, thisDevice) = (Loc.Raw("Kind_Image"), Loc.Raw("ThisPC"));
        foreach (var item in items)
        {
            var clip = item.Clip.Clip;
            string?[] fields = [item.Title, clip.App, item.Folder, clip.Src == DeviceId ? thisDevice : Loc.Plain(SourceName(item.Clip)), clip.IsImage ? image : null,
                LegibleAddress(item), IsMasked(item) ? Loc.Plain(Format.SensitiveTitle(clip)) : clip.Text];
            yield return new(item.Id, item.Keywords, fields.OfType<string>().ToList(), Settings.SearchImages ? item.Clip.ImageText : null);
        }
    }

    /// <summary>A link with letters in place of their codes. Null when that is no other text.</summary>
    string? LegibleAddress(ClipItem item) =>
        item.Link is not null && !IsMasked(item) && LinkTitles.Legible(item.Text) is var address && address != item.Text ? address : null;

    /// <summary>Gives every copy of an item these keywords. With any it gets pinned, so that it stays.</summary>
    public void SetKeywords(ClipItem item, IReadOnlyList<string> keywords) =>
        _node.SetKeywords((Items.Find(i => i.Ids.Contains(item.Id)) ?? item).Ids, keywords);

    // ------------------------------------------------------------------ previews of links and QR codes (§10.3, §9.8)

    public LinkPreviewReader Previews { get; }

    public QrCodeReader QrCodes { get; }

    /// <summary>The page behind a link that was just copied here is opened once for its title and its picture. What an earlier copy has goes with this
    /// one, and a page that was read before is not opened again (PROTOCOL.md §15.3).</summary>
    async Task ReadPreviewAsync(StoredClip sc)
    {
        // A page can be here before the history of the app has the clip.
        bool Wanted() => Settings is { LinkTitles: true, Paused: false } && _node.Has(sc.Id);
        if (!Settings.LinkTitles || sc.StaysHere || sc.Clip is not { IsText: true, IsSensitive: false, IsCode: false, Text: { } link }) return;
        if (LinkTitles.AddressToRead(link) is not { } address) return;
        var key = KeyOf(sc);
        var earlier = History.Where(c => c.Id != sc.Id && KeyOf(c) == key).ToList();
        if (earlier.Find(c => c.Title is not null) is { Title: { } known }) _node.SetTitle(sc.Id, known);
        if (earlier.Where(c => c.LinkPicture is not null).Select(c => c.HasLinkPicture ? _node.ReadBlob(c.Id) : []).FirstOrDefault(p => p is not null) is { } read)
        {
            Keep(read);
            return;
        }

        if (await Previews.ReadPageAsync(address, Wanted) is not var (title, source) || !Wanted()) return;
        _node.SetTitle(sc.Id, title);
        if (source is null)
        {
            Keep([]);
            return;
        }
        // When the network fails it is not known whether there is one.
        if (await Previews.ReadPictureAsync(source) is not { } data) return;
        var jpeg = await Task.Run(() => ImageCodec.PreviewAsync(data));
        if (Wanted()) Keep(jpeg ?? []);

        // Empty: there is none.
        void Keep(byte[] picture)
        {
            if (picture.Length == 0) _node.SetNoLinkPicture(sc.Id);
            else _node.SetLinkPicture(sc.Id, picture);
        }
    }

    /// <summary>Copies what a QR code in an image says, on this PC only.</summary>
    public async Task CopyQrCodeAsync(string content)
    {
        if (await CopyHereAsync(content)) Show(Loc.S("QrCopied"), NoticeTone.Success);
    }
}
