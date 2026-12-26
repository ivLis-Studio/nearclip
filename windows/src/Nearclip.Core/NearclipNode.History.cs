using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

public sealed partial class NearclipNode
{
    /// <summary>Changes that are remembered for clips that are not here yet, and items of a message that are looked at.</summary>
    const int PendingLimit = 1000;
    Dictionary<string, string> _repair = new();
    HashSet<string> _waiting = [];

    // ================================================================ clearing history (§12.2)

    /// <summary>Clears history on every device: every unpinned clip of the group, including clips this device never
    /// received, goes everywhere (PROTOCOL.md §12.2). Pinned clips stay.</summary>
    public void ClearHistory() => Q.Post(() =>
    {
        ApplyMarker(new ClearMarker(Ids.New(), Now(), GroupId), null);
        // Clips of earlier groups are never advertised: they only go here.
        var old = _store.Remove(_store.History.Where(c => c.GroupId != GroupId && !c.Pinned).Select(c => c.Id).ToList());
        if (old.Count > 0) Emit(new NodeEvent.ClipsDeleted(old));
    });

    /// <summary>The group's clear marker, dropped after a year (§16.3) or when the group changed.</summary>
    ClearMarker? CurrentMarker()
    {
        if (_store.State.Clear is not { } marker) return null;
        if (marker.GroupId == GroupId && Now() - marker.At <= Wire.KeptMs) return marker;
        _store.State.Clear = null;
        _store.SaveSoon();
        return null;
    }

    /// <summary>A clip with this local ordering time was cleared: it is not requested or stored again.</summary>
    bool IsCleared(long order) => CurrentMarker() is { } marker && order <= marker.At;

    /// <summary>A del from an inventory leaves a clip that is pinned here and at or before the clear marker: such a
    /// tombstone comes from a clear on a device that had not seen the pin (PROTOCOL.md §12.2). A live del still deletes it
    /// (§6.3).</summary>
    bool KeptByMarker(string id) => _store.Get(id) is { Pinned: true } sc && IsCleared(sc.OrderingTs);

    void HandleClear(JsonElement o, PeerSession s)
    {
        if (!s.SupportsClear || !Guid.TryParseExact(Str(o, "id"), "D", out var guid)) return;
        var id = guid.ToString("D");
        var at = Now() - Math.Clamp(Long(o, "ageMs") ?? 0, 0, s.MaxAgeMs);
        if (CurrentMarker() is { } marker && (marker.Id == id || at <= marker.At)) return;
        ApplyMarker(new ClearMarker(id, at, GroupId), s);
    }

    /// <summary>Deletes every unpinned clip of the group up to the marker, a restored one when it was restored before (§14.7), stores the
    /// marker and passes it on: as <c>clear</c> to <c>clear1</c> peers, as the new tombstones to the others. The tombstones are clear
    /// tombstones, which inventories for <c>clear1</c> peers leave out (§12.2).</summary>
    void ApplyMarker(ClearMarker marker, PeerSession? from)
    {
        var now = Now();
        var cleared = _store.History.Where(c => c.GroupId == GroupId && !c.Pinned && Math.Min(c.AgesFrom, now) <= marker.At)
            .Select(c => new IdTs(c.Id, now)).ToList();
        foreach (var it in cleared)
        {
            _store.Delete(new Tombstone(it.Id, it.Ts, Clear: true), now);
            _store.State.PendingPins.Remove(it.Id);
            _store.State.PendingFolders.Remove(it.Id);
            _store.State.PendingKeywords.Remove(it.Id);
        }
        _store.Remove(cleared.Select(c => c.Id).ToList());
        _store.LimitTombstones();
        _store.State.Clear = marker;
        _store.SaveSoon();
        foreach (var s in _online.Values.ToList())
        {
            if (s == from || !s.IsMember) continue;
            if (s.SupportsClear) s.SendJson(WireJson.Clear(marker.Id, now - Math.Min(marker.At, now)));
            else if (cleared.Count > 0) s.SendJson(WireJson.Delete(cleared));
        }
        if (cleared.Count > 0) Emit(new NodeEvent.ClipsDeleted(cleared.Select(c => c.Id).ToList()));
    }

    // ================================================================ pins and snippets (§12.4)

    /// <summary>The text for <c>{clipboard}</c> in a snippet (PROTOCOL.md §13.7): the newest one of the group that is neither a
    /// snippet, a code nor sensitive.</summary>
    public string? NewestText() => Q.Invoke(() => _store.History
        .FirstOrDefault(c => c.GroupId == GroupId && c.Clip is { IsText: true, IsSnippet: false, IsCode: false, IsSensitive: false })?.Clip.Text);

    /// <summary>Pins or unpins a clip on every device that has it. Codes and sensitive text cannot be pinned.</summary>
    public void SetPinned(string id, bool pinned) => Q.Post(() =>
    {
        if (_store.Get(Ids.Norm(id)) is not { } sc || sc.Pinned == pinned) return;
        // A code pinned by an earlier version can still be unpinned (locally: such items are not sent).
        if (pinned && !sc.Clip.IsPinnable) return;
        ChangePin(sc, pinned);
    });

    /// <param name="folder">The folder it goes into with that, null to leave it where it is.</param>
    /// <param name="keywords">The keywords it gets with that, null to leave those it has.</param>
    void ChangePin(StoredClip sc, bool pinned, string? folder = null, string[]? keywords = null)
    {
        var changed = sc with { Pinned = pinned, PinTs = TimeOfChange(sc.PinTs) };
        if (folder is not null) changed = changed with { Folder = folder, FolderTs = TimeOfChange(sc.FolderTs) };
        if (keywords is not null) changed = changed with { Keywords = keywords, KeywordsTs = TimeOfChange(sc.KeywordsTs) };
        // The others have not heard of a restored clip before it is pinned (§14.7). It goes to the members of today then.
        var isNew = sc.StaysHere && !changed.StaysHere;
        if (isNew) changed = changed with { Clip = Address(sc.Clip with { Recipients = null }, sc.OrderingTs) };
        if (_store.Replace(changed) is not { } updated) return;
        Emit(new NodeEvent.ClipUpdated(updated));
        if (folder is not null) Emit(new NodeEvent.FoldersChanged([updated]));
        if (keywords is not null) Emit(new NodeEvent.KeywordsChanged([updated]));
        if (isNew)
        {
            Share(updated.Id);
            return;
        }
        SendPins([updated], null);
        if (folder is not null) SendFolders([updated], null);
        if (keywords is not null) SendKeywords([updated], null);
    }

    /// <summary>Pin changes to every <c>pin1</c> session that may receive the clip (the rules of §6.1, §6.2 and §11).</summary>
    void SendPins(IReadOnlyList<StoredClip> clips, PeerSession? except)
    {
        foreach (var s in _online.Values.ToList())
        {
            if (s == except || !s.IsMember || !s.SupportsPins) continue;
            var items = clips.Where(c => c.PinTs > 0 && c.Clip.IsPinnable && MayShare(c, s))
                .Select(c => (c.Id, c.Pinned, c.PinTs)).ToList();
            if (items.Count > 0) s.SendJson(WireJson.Pin(items));
        }
    }

    void HandlePin(JsonElement o, PeerSession s)
    {
        if (!s.SupportsPins) return;
        var changed = new List<StoredClip>();
        foreach (var item in Arr(o, "items").Take(PendingLimit))
            if (item.ValueKind == JsonValueKind.Object && Guid.TryParseExact(Str(item, "id"), "D", out var id) && ReadPin(item) is var (pinned, ts) &&
                ApplyPin(id.ToString("D"), pinned, ts) is { } updated) changed.Add(updated);
        // Winning items go on to the other pin1 sessions.
        if (changed.Count > 0) SendPins(changed, s);
    }

    internal static bool PinWins(bool pinned, long ts, bool currentPinned, long currentTs) =>
        ts > currentTs || (ts == currentTs && pinned && !currentPinned);

    /// <summary>Applies a pin item that wins (last writer wins; a tie pins). Items for clips that are not here yet are
    /// remembered (at most 1,000, for 30 days) and applied when the clip arrives. Returns the changed clip.</summary>
    StoredClip? ApplyPin(string id, bool pinned, long ts)
    {
        if (_store.Get(id) is not { } sc)
        {
            if (_store.IsDeleted(id)) return null;
            var pending = _store.State.PendingPins;
            if (pending.TryGetValue(id, out var known) && !PinWins(pinned, ts, known.Pinned, known.Ts)) return null;
            pending[id] = new PendingPin(pinned, ts, Now());
            KeepNewest(pending, p => p.At);
            return null;
        }
        if (sc.GroupId != GroupId || sc.LocalOnly || !sc.Clip.IsPinnable || !PinWins(pinned, ts, sc.Pinned, sc.PinTs)) return null;
        if (_store.Replace(sc with { Pinned = pinned, PinTs = ts }) is not { } updated) return null;
        Emit(new NodeEvent.ClipUpdated(updated));
        return updated;
    }

    /// <summary>Only so many changes for clips that are not here are remembered, the newest ones.</summary>
    void KeepNewest<T>(Dictionary<string, T> pending, Func<T, long> arrived)
    {
        if (pending.Count > PendingLimit)
            foreach (var oldest in pending.OrderBy(kv => arrived(kv.Value)).Take(pending.Count - PendingLimit).Select(kv => kv.Key).ToList())
                pending.Remove(oldest);
        _store.SaveSoon();
    }

    void PrunePending(long now)
    {
        Expire(_store.State.PendingPins, p => p.At);
        Expire(_store.State.PendingFolders, f => f.At);
        Expire(_store.State.PendingKeywords, k => k.At);

        void Expire<T>(Dictionary<string, T> pending, Func<T, long> arrived)
        {
            if (pending.Count == 0) return;
            var expired = pending.Where(kv => now - arrived(kv.Value) > Wire.MaxAgeMs).Select(kv => kv.Key).ToList();
            foreach (var id in expired) pending.Remove(id);
            if (expired.Count > 0) _store.SaveSoon();
        }
    }

    // ================================================================ devices that need pairing again (§12.8)

    /// <summary>Members that are not connected and either missed this device's key rotation (<c>rekey</c>, after the
    /// grace period) or advertise another group tag over DNS-SD (<c>mismatch</c>).</summary>
    Dictionary<string, string> RepairStates()
    {
        var now = Now();
        var rekeyedAt = _store.State.RekeyedAt;
        var grace = (long)_o.RepairGrace.TotalMilliseconds;
        var states = new Dictionary<string, string>();
        var waiting = WaitingMembers();
        foreach (var m in _store.Members.Values)
        {
            if (m.Id == DeviceId || m.Removed || _online.ContainsKey(m.Id)) continue;
            // One that is waiting comes back by itself (§16.2).
            if (MissedRotation(m) && now - rekeyedAt >= grace && !waiting.Contains(m.Id))
                states[m.Id] = "rekey";
            // So does one that shows an old key (§5.3).
            else if (_discovered.TryGetValue(m.Id, out var d) && d.Gt.Length > 0 && !IsReachable(d))
                states[m.Id] = "mismatch";
        }
        return states;
    }

    /// <summary>This device installed a rotated key and <paramref name="m"/> has not been connected since: it still has the
    /// old one.</summary>
    bool MissedRotation(MemberRecord m) => _store.State.RekeyedAt > 0 && !m.Removed && !_online.ContainsKey(m.Id) &&
        _store.State.SessionAt.GetValueOrDefault(m.Id) < _store.State.RekeyedAt;

    NodeEvent.MembersChanged MembersEvent()
    {
        DropRules();
        (_repair, _waiting) = (RepairStates(), WaitingMembers());
        return new NodeEvent.MembersChanged(MemberList(), _repair, _waiting);
    }

    /// <summary>Reports members that need pairing again or are waited for, when that changed (grace period over, a member connected, discovery).</summary>
    void UpdateRepair()
    {
        var (states, waiting) = (RepairStates(), WaitingMembers());
        if (states.Count == _repair.Count && states.All(kv => _repair.TryGetValue(kv.Key, out var v) && v == kv.Value) && waiting.SetEquals(_waiting)) return;
        (_repair, _waiting) = (states, waiting);
        Emit(new NodeEvent.MembersChanged(MemberList(), states, waiting));
    }

    // ================================================================ test hooks

    internal string? ClearMarkerId => Q.Invoke(() => CurrentMarker()?.Id);
    internal bool IsTombstoned(string id) => Q.Invoke(() => _store.IsDeleted(Ids.Norm(id)));
    internal bool IsClearTombstone(string id) => Q.Invoke(() => _store.DeletionOf(Ids.Norm(id)) is { Clear: true });
    internal IReadOnlyList<OldKey> OldKeyList => Q.Invoke(() => _store.State.OldKeys.Select(k => k with { Waiting = [.. k.Waiting], Gone = [.. k.Gone] }).ToList());
    internal string CurrentTag => Q.Invoke(() => GroupTag);
    internal bool IsComparing(string peer) => Q.Invoke(() => _online.GetValueOrDefault(peer) is { } s && (s.CatchUp ?? s.NextCatchUp) is not null);
    internal int PendingPinCount => Q.Invoke(() => _store.State.PendingPins.Count);
    internal int PendingFolderCount => Q.Invoke(() => _store.State.PendingFolders.Count);
    internal int PendingKeywordCount => Q.Invoke(() => _store.State.PendingKeywords.Count);
    internal long QueuedFor(string peer) => Q.Invoke(() => _online.GetValueOrDefault(peer)?.Queued ?? 0);
    internal long LastClipboardAction => Q.Invoke(() => _newestLocalTs);
    internal (int Port, string Token)? NearbyBridgeAt => Q.Invoke(() => _nearby);
    /// <summary>What the sessions do at another time.</summary>
    internal void TickSessions(DateTime now) => Q.Invoke(() => _sessions.ToList().ForEach(s => s.Tick(now)));

    // ================================================================ storage (§12.9)

    /// <summary>Received files and images in history on this device.</summary>
    public StorageUsage Usage() => Q.Invoke(() =>
    {
        var files = _files.Values.Where(f => f.InLibrary).ToList();
        var images = _store.History.Where(c => c.Clip.IsImage).ToList();
        return new StorageUsage(files.Count, files.Sum(f => f.Size), images.Count, images.Sum(c => c.Clip.Size ?? 0));
    });

    /// <summary>Deletes every received file on this device (other devices keep theirs). Returns how many went.</summary>
    public int DeleteAllReceivedFiles() => Q.Invoke(() =>
        _files.Values.Where(f => f.InLibrary).Select(f => f.Id).ToList().Count(DeleteReceivedFile));
}
