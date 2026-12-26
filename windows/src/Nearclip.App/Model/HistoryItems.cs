using System.Globalization;
using System.Runtime.CompilerServices;
using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>Items in the orders that the lists have: newest first, or the best results of a search, and the pinned ones by folder.</summary>
internal interface IHistoryItems
{
    IReadOnlyList<ClipItem> All { get; }
    /// <summary>The folders with pinned items, by name in the order of the user's language.</summary>
    IReadOnlyList<string> Folders { get; }
    /// <summary>What is pinned in a folder, newest first; "": in none.</summary>
    IReadOnlyList<ClipItem> In(string folder);
}

/// <summary>The history as the app shows it. It follows the engine clip by clip, so a change of one of ten thousand is worked out for that one alone and not for all of them
/// (DESIGN.md §11.2). UI thread only.</summary>
/// <param name="device">The id of this PC.</param>
/// <param name="hidden">Clips that are about to be deleted. They do not show any more.</param>
/// <param name="leaving">Clips whose folder is about to be deleted.</param>
internal sealed class HistoryItems(string device, IReadOnlySet<string> hidden, IReadOnlySet<string> leaving) : IHistoryItems
{
    /// <summary>The copies of one content, newest first, and what shows of them. Null: nothing does.</summary>
    sealed class Content(string key)
    {
        public string Key { get; } = key;
        public List<StoredClip> Copies { get; } = [];
        public ClipItem? Item { get; set; }
    }

    static readonly ConditionalWeakTable<Clip, string> Keys = [];

    readonly Dictionary<string, Content> _clips = [], _contents = [];
    /// <summary>The new clip by the one that it replaces (PROTOCOL.md §14.1).</summary>
    readonly Dictionary<string, string> _edits = [];
    readonly List<ClipItem> _all = [];
    readonly Dictionary<string, List<ClipItem>> _folders = [];
    List<string>? _names;
    string _group = "";

    public IReadOnlyList<ClipItem> All => _all;
    public IReadOnlyList<string> Folders => _names ??= Sorted(_folders.Keys);
    public IReadOnlyList<ClipItem> In(string folder) => _folders.GetValueOrDefault(folder) ?? [];
    public int PinnedCount => _folders.Values.Sum(items => items.Count);

    public static List<string> Sorted(IEnumerable<string> folders) =>
        folders.Where(name => name.Length > 0).Order(StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true)).ToList();

    /// <summary>What a clip holds. That is known from then on, and a text can have megabytes, so it is asked for in the background before. Any thread.</summary>
    public static string KeyOf(StoredClip sc) => Keys.GetValue(sc.Clip, clip => ContentKey.Of(clip) ?? clip.Id);

    public StoredClip? Find(string? id) => id is not null && _clips.TryGetValue(id, out var content) ? content.Copies.Find(c => c.Id == id) : null;

    /// <summary>The item that a clip is a copy of. Null: it is gone, or about to be.</summary>
    public ClipItem? ItemOf(string id) => _clips.TryGetValue(id, out var content) && content.Item is { } item && item.Ids.Contains(id) ? item : null;

    public StoredClip? EditOf(string id) => Find(_edits.GetValueOrDefault(id));

    /// <summary>Every copy of the same content, also those that do not show.</summary>
    public IReadOnlyList<StoredClip> SameAs(StoredClip sc) => _contents.GetValueOrDefault(KeyOf(sc))?.Copies ?? [];

    /// <summary>Where an item stands in <see cref="All"/>, or null.</summary>
    public int? PlaceOf(string id) => ItemOf(id) is { } item ? PlaceOf(_all, item) : null;

    /// <summary>The clips that belong to a folder, also those that are not pinned now: once they are again, they return to it. The user is doing something with the folder
    /// itself, and this only compares a name.</summary>
    public List<string> IdsIn(string folder) => _contents.Values.SelectMany(c => c.Copies).Where(c => c.Folder == folder).Select(c => c.Id).ToList();

    // ------------------------------------------------------------------ changes

    /// <summary>All of the history, at the start and when the engine does not tell what has changed in it. What has not keeps its item.</summary>
    /// <param name="group">What became of an item on another device only counts in the group that it was sent in.</param>
    public void Load(IReadOnlyList<StoredClip> history, string group)
    {
        if (group != _group)
        {
            _group = group;
            Remove(_clips.Keys.ToList());
        }
        var ids = history.Select(c => c.Id).ToHashSet();
        Remove(_clips.Keys.Where(id => !ids.Contains(id)).ToList());
        Put(history.Where(c => !ReferenceEquals(Find(c.Id), c)).ToList());
    }

    /// <summary>New clips, or known ones that something is new about. Of the same time the first one comes first.</summary>
    public void Put(IReadOnlyList<StoredClip> clips)
    {
        var changed = new List<Content>();
        for (var i = clips.Count - 1; i >= 0; i--)
        {
            var clip = clips[i];
            if (!_clips.TryGetValue(clip.Id, out var content))
            {
                var key = KeyOf(clip);
                if (!_contents.TryGetValue(key, out content)) _contents[key] = content = new(key);
                _clips[clip.Id] = content;
            }
            if (content.Copies.FindIndex(c => c.Id == clip.Id && c.OrderingTs == clip.OrderingTs) is >= 0 and var known) content.Copies[known] = clip;
            else
            {
                content.Copies.RemoveAll(c => c.Id == clip.Id);
                var at = content.Copies.FindIndex(c => c.OrderingTs <= clip.OrderingTs);
                content.Copies.Insert(at < 0 ? content.Copies.Count : at, clip);
            }
            if (clip.Clip.Replaces is { } edited) _edits[edited] = clip.Id;
            changed.Add(content);
        }
        changed.Reverse();
        Renew(changed);
    }

    public void Remove(IReadOnlyCollection<string> ids)
    {
        var changed = new List<Content>();
        foreach (var id in ids)
        {
            if (!_clips.Remove(id, out var content)) continue;
            content.Copies.RemoveAll(c => c.Id == id);
            changed.Add(content);
        }
        Renew(changed);
    }

    /// <summary>These clips are hidden now or show again, or are about to leave their folder.</summary>
    public void Renew(IEnumerable<string> ids) => Renew(ids.Select(id => _clips.GetValueOrDefault(id)).OfType<Content>());

    void Renew(IEnumerable<Content> contents)
    {
        var changes = new List<(ClipItem? Old, ClipItem? New)>();
        foreach (var content in contents.Distinct())
        {
            var old = content.Item;
            content.Item = NewItem(content);
            if (content.Copies.Count == 0) _contents.Remove(content.Key);
            changes.Add((old, content.Item));
        }
        Exchange(_all, changes);
        foreach (var folder in changes.SelectMany(c => new[] { FolderOf(c.Old), FolderOf(c.New) }).OfType<string>().ToHashSet())
        {
            if (!_folders.TryGetValue(folder, out var items)) (_folders[folder], _names) = (items = [], null);
            Exchange(items, changes.Select(c => (FolderOf(c.Old) == folder ? c.Old : null, FolderOf(c.New) == folder ? c.New : null)).ToList());
            if (items.Count > 0) continue;
            _folders.Remove(folder);
            _names = null;
        }

        // Null: it is not pinned.
        static string? FolderOf(ClipItem? item) => item is { Pinned: true } ? item.Folder : null;
    }

    ClipItem? NewItem(Content content)
    {
        var copies = content.Copies.Where(c => !hidden.Contains(c.Id)).ToArray();
        if (copies.Length == 0) return null;
        var folder = copies.Where(c => c.Pinned && !leaving.Contains(c.Id)).Select(c => c.Folder).FirstOrDefault(f => f.Length > 0) ?? "";
        Dictionary<string, StoredClip>? receipts = null;
        foreach (var sc in copies)
            if (sc.GroupId == _group && sc.Clip.Src == device && sc.Clip.Receipt == true && sc.Clip.Recipients is [var target]) (receipts ??= []).TryAdd(target, sc);
        return new ClipItem(content.Key, copies, folder, receipts);
    }

    // ------------------------------------------------------------------ lists in the order of time

    static void Exchange(List<ClipItem> items, List<(ClipItem? Old, ClipItem? New)> changes)
    {
        var (gone, come) = (new HashSet<ClipItem>(), new List<ClipItem>());
        foreach (var (old, item) in changes)
        {
            if (old is not null && item is not null && old.Time == item.Time) items[PlaceOf(items, old)] = item;
            else
            {
                if (old is not null) gone.Add(old);
                if (item is not null) come.Add(item);
            }
        }
        // When everything is deleted, each one of them would move all that come after it.
        if (gone.Count > 100) items.RemoveAll(gone.Contains);
        else foreach (var item in gone) items.RemoveAt(PlaceOf(items, item));
        var at = 0;
        foreach (var item in come.OrderByDescending(i => i.Time))
        {
            at = PlaceFor(items, item.Time, at);
            items.Insert(at++, item);
        }
    }

    /// <summary>The first place from here on where something of this time can stand.</summary>
    static int PlaceFor(List<ClipItem> items, long time, int from = 0)
    {
        for (var to = items.Count; from < to;)
        {
            var middle = (from + to) / 2;
            if (items[middle].Time > time) from = middle + 1;
            else to = middle;
        }
        return from;
    }

    static int PlaceOf(List<ClipItem> items, ClipItem item) => items.IndexOf(item, PlaceFor(items, item.Time));
}

/// <summary>What the filters or a search have found.</summary>
internal sealed class FoundItems : IHistoryItems
{
    readonly ILookup<string, ClipItem> _pinned;

    public FoundItems(IReadOnlyList<ClipItem> items)
    {
        All = items;
        _pinned = items.Where(i => i.Pinned).ToLookup(i => i.Folder);
        Folders = HistoryItems.Sorted(_pinned.Select(folder => folder.Key));
    }

    public IReadOnlyList<ClipItem> All { get; }
    public IReadOnlyList<string> Folders { get; }
    public IReadOnlyList<ClipItem> In(string folder) => _pinned[folder].ToList();
}
