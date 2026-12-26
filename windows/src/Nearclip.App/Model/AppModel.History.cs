using Microsoft.UI.Dispatching;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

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
        History.Renew(ids);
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
        Raise(ModelChange.History | ModelChange.Notice);
        return true;
    }

    void EndDeletion(bool forget)
    {
        _undoTimer.Stop();
        _commit = null;
        DeletedText = null;
        if (!forget) return;
        var back = _deleting.Concat(_leavingFolder).ToList();
        _deleting.Clear();
        _leavingFolder.Clear();
        History.Renew(back);
    }

    // ------------------------------------------------------------------ folders for pinned items (§9.5)

    /// <summary>These clips are in another folder now, or have other keywords, a title or a picture.</summary>
    void Update(IReadOnlyList<StoredClip> clips)
    {
        History.Put(clips.Where(c => History.Find(c.Id) is not null).ToList());
        Raise(ModelChange.History);
    }

    /// <summary>The names in the order of the user's language.</summary>
    public IReadOnlyList<string> Folders => History.Folders;

    /// <summary>Also clips that are not pinned now: once they are again, they return to it.</summary>
    List<string> InFolder(string folder) => History.IdsIn(folder);

    /// <summary>Moves items into a folder, or out of theirs with an empty name. What is not pinned yet is pinned with it.</summary>
    public void MoveTo(IReadOnlyCollection<ClipItem> items, string folder)
    {
        CommitDeletion();
        // A new folder is open, also when it has the name of one that was closed.
        if (folder.Length > 0 && !Folders.Contains(folder) && Settings.ClosedFolders.Remove(folder)) Settings.Save();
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
        Raise(ModelChange.Folders);
    }

    /// <summary>The rules of folders that fill themselves, in the order in which they were made (§11.4).</summary>
    public IReadOnlyList<FolderRule> FolderRules { get; private set; } = [];

    /// <summary>What a rule asks for in one line: "Links · github.com · Safari".</summary>
    public string SummaryOf(FolderRule rule) => string.Join(" · ",
        new[] { rule.Kinds?.Select(KindWords.Name), rule.Words, rule.Apps, rule.Sources?.Select(NameOf) }.Select(list => string.Join(", ", list ?? [])).Where(list => list.Length > 0));

    /// <param name="sorts">What is in the history already goes into the folder as well.</param>
    public void SaveRule(FolderRule rule, bool sorts)
    {
        if (_node.SetFolderRule(rule) && sorts) _ = Task.Run(() => _node.SortHistory(rule.Id));
    }

    /// <summary>A folder that comes into being through a rule is closed at first.</summary>
    void TakeFolderRules(IReadOnlyList<FolderRule> rules)
    {
        var known = Folders.Concat(FolderRules.Select(r => r.Folder)).Concat(Settings.ClosedFolders).ToHashSet();
        var added = rules.Select(r => r.Folder).Where(known.Add).ToList();
        FolderRules = rules;
        if (added.Count > 0)
        {
            Settings.ClosedFolders.AddRange(added);
            Settings.Save();
        }
        Raise(ModelChange.FolderRules);
    }

    // ------------------------------------------------------------------ filters and search (§9.4, §10.2, §11.5)

    readonly HistoryFinder _finder = new();

    /// <summary>The items for a list. All of them, the pinned ones and a folder are known at once, and everything else is looked for in the background. Null: the next search has
    /// begun meanwhile.</summary>
    public Task<IHistoryItems?> FindAsync(HistoryQuestion question)
    {
        if (question.IsQuick)
        {
            _finder.Forget();
            return Task.FromResult<IHistoryItems?>(History);
        }
        var devices = Members.Where(m => m.Name.Length > 0).ToDictionary(m => m.Id, m => m.Name);
        devices[DeviceId] = Loc.Raw("ThisPC");
        // Sensitive texts are not older than this.
        var since = Clock.NowMs() - Wire.SensitiveLifetimeMs;
        var masked = Items.TakeWhile(i => i.Time > since).Where(IsMasked).ToDictionary(i => i.Key, i => Loc.Plain(Format.SensitiveTitle(i.Clip.Clip)));
        return _finder.FindAsync(question, Items.ToArray(), new HistoryWords(Loc.Raw("Kind_Image"), Loc.Raw("AnotherDevice"), devices, masked, _revealed.ToHashSet(), Settings.SearchImages));
    }

    /// <summary>Finds out what the texts are before anybody asks. The first filter by kind would have to do it for all of them (§11.5).</summary>
    void LookAhead()
    {
        var items = Items.ToArray();
        new Thread(() =>
        {
            foreach (var item in items) _ = (item.Kind, ItemKinds.Of(item.Clip.Clip));
        }) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "kinds of items" }.Start();
    }

    /// <summary>Every device that has something in the history, this one first. Looks through all of it in the background.</summary>
    public async Task<List<HistoryDevice>> HistoryDevicesAsync()
    {
        var items = Items.ToArray();
        var clips = await Task.Run(() => items.SelectMany(i => i.Copies).DistinctBy(c => c.Clip.Src).ToList());
        return clips.Select(c => new HistoryDevice(c.Clip.Src, SourceName(c))).OrderBy(d => d.Id == DeviceId ? 0 : 1).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The apps that something was copied in, those with the most copies first. In the background as well.</summary>
    public Task<List<string>> HistoryAppsAsync()
    {
        var items = Items.ToArray();
        return Task.Run(() => items.SelectMany(i => i.Copies).Select(c => c.Clip.App).OfType<string>().CountBy(app => app)
            .OrderByDescending(app => app.Value).ThenBy(app => app.Key, StringComparer.CurrentCultureIgnoreCase).Select(app => app.Key).ToList());
    }

    /// <summary>The days that have items. In the background as well.</summary>
    public Task<HashSet<DateOnly>> HistoryDatesAsync()
    {
        var items = Items.ToArray();
        return Task.Run(() =>
        {
            var days = new LocalDays();
            return items.SelectMany(i => i.Copies).Select(c => days.Of(c.OrderingTs)).ToHashSet();
        });
    }

    // ------------------------------------------------------------------ keywords (§10.1)

    /// <summary>Gives every copy of an item these keywords. With any it gets pinned, so that it stays.</summary>
    public void SetKeywords(ClipItem item, IReadOnlyList<string> keywords) => _node.SetKeywords((History.ItemOf(item.Id) ?? item).Ids, keywords);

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
        var earlier = History.SameAs(sc).Where(c => c.Id != sc.Id).ToList();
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
