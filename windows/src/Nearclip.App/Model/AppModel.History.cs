using System.Globalization;
using Microsoft.UI.Dispatching;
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

    /// <summary>These clips are in another folder now, or have a title.</summary>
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

    // ------------------------------------------------------------------ titles and QR codes (§9.7, §9.8)

    public LinkTitleReader TitleReader { get; }

    public QrCodeReader QrCodes { get; }

    /// <summary>The page behind a link that was just copied here is opened once, unless its title is known from an earlier copy.</summary>
    async Task ReadTitleAsync(StoredClip sc)
    {
        bool Wanted() => Settings is { LinkTitles: true, Paused: false } && History.Any(c => c.Id == sc.Id && c.Title is null);
        if (!Settings.LinkTitles || sc.StaysHere || sc.Clip is not { IsText: true, IsSensitive: false, IsCode: false, Text: { } link }) return;
        if (LinkTitles.AddressToRead(link) is not { } address) return;
        var key = KeyOf(sc);
        var title = History.FirstOrDefault(c => c.Title is not null && KeyOf(c) == key)?.Title ?? await TitleReader.ReadAsync(address, Wanted);
        if (title is { Length: > 0 } && Settings.LinkTitles) _node.SetTitle(sc.Id, title);
    }

    /// <summary>Copies what a QR code in an image says, on this PC only.</summary>
    public async Task CopyQrCodeAsync(string content)
    {
        if (await CopyHereAsync(content)) Show(Loc.S("QrCopied"), NoticeTone.Success);
    }
}
