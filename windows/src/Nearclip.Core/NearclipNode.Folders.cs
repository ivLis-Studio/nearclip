using System.Text;
using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>Folders for pinned items (PROTOCOL.md §14.3) and titles of links (§14.4): names that travel with a clip.</summary>
public sealed partial class NearclipNode
{
    // ================================================================ folders (§14.3)

    /// <summary>Puts clips into a folder on every device that has them, or out of theirs with an empty name. A folder is only a name:
    /// renaming or deleting one is a change of every clip in it.</summary>
    public void SetFolder(IEnumerable<string> ids, string name)
    {
        var list = ids.Select(Ids.Norm).Distinct().ToList();
        var folder = GroupRules.FolderName(name);
        Q.Post(() =>
        {
            var changed = new List<StoredClip>();
            foreach (var id in list)
                if (_store.Get(id) is { Clip.IsPinnable: true } sc && sc.Folder != folder &&
                    _store.Replace(sc with { Folder = folder, FolderTs = TimeOfChange(sc.FolderTs) }) is { } updated) changed.Add(updated);
            if (changed.Count == 0) return;
            Emit(new NodeEvent.FoldersChanged(changed));
            SendFolders(changed, null);
        });
    }

    /// <summary>Folder changes to every <c>folder1</c> session that may receive the clip.</summary>
    void SendFolders(IReadOnlyList<StoredClip> clips, PeerSession? except)
    {
        foreach (var s in _online.Values.ToList())
        {
            if (s == except || !s.IsMember || !s.SupportsFolders) continue;
            foreach (var items in clips.Where(c => c.FolderTs > 0 && c.Clip.IsPinnable && MayShare(c, s)).Select(c => (c.Id, c.Folder, c.FolderTs)).Chunk(Wire.MaxFolderItems))
                s.SendJson(Folder(items));
        }
    }

    static (string Name, long Ts)? ReadFolder(JsonElement o) =>
        Str(o, "name") is { } name && ChangeTime(o, "ts") is { } ts ? (GroupRules.FolderName(name), ts) : null;

    void HandleFolder(JsonElement o, PeerSession s)
    {
        if (!s.SupportsFolders) return;
        var changed = new List<StoredClip>();
        foreach (var item in Arr(o, "items").Take(PendingLimit))
            if (item.ValueKind == JsonValueKind.Object && Guid.TryParseExact(Str(item, "id"), "D", out var id) && ReadFolder(item) is var (name, ts) &&
                ApplyFolder(id.ToString("D"), name, ts) is { } updated) changed.Add(updated);
        FoldersApplied(changed, s);
    }

    void FoldersApplied(IReadOnlyList<StoredClip> changed, PeerSession from)
    {
        if (changed.Count == 0) return;
        Emit(new NodeEvent.FoldersChanged(changed));
        // Winning items go on to the other folder1 sessions.
        SendFolders(changed, from);
    }

    /// <summary>The newer change wins. Of two at the same time it is the greater name in UTF-8, so that every device keeps the same.</summary>
    internal static bool FolderWins(string name, long ts, string currentName, long currentTs) =>
        ts > currentTs || (ts == currentTs && Encoding.UTF8.GetBytes(name).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(currentName)) > 0);

    /// <summary>Applies a folder item that wins. Items for clips that are not here yet are remembered like pins (§12.4). Returns the
    /// changed clip.</summary>
    StoredClip? ApplyFolder(string id, string name, long ts)
    {
        if (_store.Get(id) is not { } sc)
        {
            var pending = _store.State.PendingFolders;
            if (_store.IsDeleted(id) || (pending.GetValueOrDefault(id) is { } known && !FolderWins(name, ts, known.Name, known.Ts))) return null;
            pending[id] = new PendingFolder(name, ts, Now());
            KeepNewest(pending, p => p.At);
            return null;
        }
        if (sc.GroupId != GroupId || sc.LocalOnly || !sc.Clip.IsPinnable || !FolderWins(name, ts, sc.Folder, sc.FolderTs)) return null;
        return _store.Replace(sc with { Folder = name, FolderTs = ts });
    }

    // ================================================================ titles of links (§14.4)

    /// <summary>Stores the title of a link that this device read and tells the other devices. False: it says no more than the link, or
    /// the clip is gone, is no link or has a title already.</summary>
    public bool SetTitle(string id, string title) => Q.Invoke(() =>
    {
        if (_store.Get(Ids.Norm(id)) is not { Clip.Text: { } link } sc || KeepTitle(sc.Id, LinkTitles.Clean(title, link)) is not { } updated) return false;
        TitlesKept([updated], null);
        return true;
    });

    StoredClip? KeepTitle(string id, string title) =>
        title.Length > 0 && _store.Get(id) is { Title: null, Clip: { IsText: true, Text: { } text } } sc && sc.GroupId == GroupId && GroupRules.IsLink(text)
            ? _store.Replace(sc with { Title = title }) : null;

    void TitlesKept(IReadOnlyList<StoredClip> clips, PeerSession? from)
    {
        if (clips.Count == 0) return;
        Emit(new NodeEvent.TitlesStored(clips));
        foreach (var s in _online.Values.ToList())
            if (s != from) SendTitles(clips, s);
        foreach (var sc in clips) SortAgain(sc);
    }

    /// <summary>The titles among <paramref name="clips"/> that this peer may have.</summary>
    void SendTitles(IEnumerable<StoredClip> clips, PeerSession s)
    {
        if (!s.IsMember || !s.SupportsTitles) return;
        foreach (var items in clips.Where(c => c.Title is not null && MayShare(c, s)).Select(c => (c.Id, c.Title!)).Chunk(Wire.MaxTitleItems))
            s.SendJson(Title(items));
    }

    void HandleTitle(JsonElement o, PeerSession s)
    {
        if (!s.SupportsTitles || !IsRegistered(s)) return;
        var kept = new List<StoredClip>();
        foreach (var item in Arr(o, "items").Take(Wire.MaxTitleItems))
            if (item.ValueKind == JsonValueKind.Object && Str(item, "title") is { } title && KeepTitle(Ids.Norm(Str(item, "id")), LinkTitles.CleanTitle(title)) is { } updated)
                kept.Add(updated);
        TitlesKept(kept, s);
    }
}
