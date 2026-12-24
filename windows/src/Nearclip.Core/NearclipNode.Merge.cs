using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>Merging two groups, and members that follow later (PROTOCOL.md §5.3).</summary>
public sealed partial class NearclipNode
{
    const int HandoverLimit = 6;
    /// <summary>How long a device that was just added gets redialed every second when it does not know the group yet.</summary>
    const long SettlingMs = 10_000;
    /// <summary>Keys of <c>State.Previous</c>, for members that have not followed into the current group yet.</summary>
    readonly List<GroupKeys> _previousKeys = [];
    /// <summary>Handovers to a member that did not show up in the current group afterwards.</summary>
    readonly Dictionary<string, (int Count, DateTime Last)> _handovers = new();

    // ---- what the two people see and approve ----

    bool HasOthers(string besides) => _store.Members.Values.Any(m => !m.Removed && m.Id != DeviceId && m.Id != besides);

    /// <summary>Active members, this device included. A device that is pairing from another group does not count as one,
    /// whatever an old record here says.</summary>
    internal List<MemberRecord> Roster(string? besides = null) => MemberList().Where(m => !m.Removed && m.Id != besides).ToList();

    internal PairingStart PairingStartWith(string id)
    {
        var others = HasOthers(id);
        if (_store.Members.GetValueOrDefault(id) is not { Removed: false } known) return others ? PairingStart.Offer : PairingStart.Join;
        if (MissedRotation(known)) return PairingStart.Offer;
        return others ? PairingStart.Ask : PairingStart.Join;
    }

    /// <summary>Both lists are still what the two people were shown.</summary>
    bool RosterMatches(PeerSession s)
    {
        var now = Roster(s.PeerId);
        return now.Count == s.LocalGroup.Count && s.LocalGroup.All(m => now.Any(n => n.Id == m.Id && n.Name == m.Name));
    }

    static string MergeNames(PeerSession s) =>
        string.Join(", ", s.LocalGroup.Concat(s.OtherGroup).DistinctBy(m => m.Id).Select(m => m.Name));

    internal bool ValidMerge(PeerSession s)
    {
        var ids = s.OtherGroup.Select(m => m.Id).ToList();
        return s.Merging && s.PeerId is { } pid && RosterMatches(s) && ids.Contains(pid) && !ids.Contains(DeviceId) &&
            ids.Distinct().Count() == ids.Count &&
            s.OtherGroup.All(m => !m.Removed && (s.ReceivedOffer || !string.IsNullOrEmpty(m.HistoryToken)));
    }

    /// <summary>Whether this device can still take the offer it was shown.</summary>
    bool CanAccept(PeerSession s) => s.Merging ? ValidMerge(s) : s.Rejoining || !HasOthers(s.PeerId!);

    /// <summary>Members of this group that cannot be moved right now. They follow when they connect again.</summary>
    List<string> WaitingNames(PeerSession s) => s.LocalGroup
        .Where(m => m.Id != DeviceId && _online.GetValueOrDefault(m.Id) is not { SupportsMerge: true, IsClosing: false })
        .Select(m => m.Name).ToList();

    // ---- moving ----

    void AcceptMerge(PeerSession s, PairAcceptInfo accept)
    {
        var approved = s.LocalGroup.Concat(s.OtherGroup).Select(m => m.Id).ToHashSet();
        // Members in both lists keep the token the initiator's group knows them by.
        var shared = s.OtherGroup.Select(m => m.Id).ToHashSet();
        if (!approved.SetEquals(accept.Members.Where(m => !m.Removed).Select(m => m.Id)) ||
            s.LocalGroup.Any(m => !shared.Contains(m.Id) && !accept.Members.Any(r => r.Id == m.Id && r.HistoryToken == m.HistoryToken)))
        {
            LogMessage("merge does not match what was approved");
            return;
        }
        var old = GroupId;
        InstallMerge(accept.GroupId, accept.Key, accept.Members, true);
        if (GroupId != old) Emit(new NodeEvent.Paired(GroupId, accept.Device.Id, accept.Device.Name, accept.Device.Platform, false));
    }

    void ReceiveMerge(PeerSession source, JsonElement o)
    {
        if (source.PeerId is not { } pid || _online.GetValueOrDefault(pid) != source || !source.SupportsMerge ||
            Str(o, "previous") != GroupTag || Str(o, "groupId") is not { } id ||
            B64u.Decode(Str(o, "key")) is not { Length: 32 } key) return;
        InstallMerge(id, key, ReadMembers(o, "members"), false);
    }

    static byte[] GroupMerge(string previous, string id, byte[] key, IEnumerable<MemberRecord> members) => WireJson.Object(w =>
    {
        w.WriteString("t", "group_merge"); w.WriteString("previous", previous); w.WriteString("groupId", id);
        w.WriteString("key", B64u.Encode(key));
        w.WritePropertyName("members"); WriteMembers(w, members);
    });

    /// <summary>Moves this device into another group: one its user approved, or one a member of its group approved for all
    /// of them.</summary>
    void InstallMerge(string id, byte[] key, List<MemberRecord> members, bool distribute)
    {
        if (id == GroupId || !Guid.TryParseExact(id, "D", out _) || members.Select(m => m.Id).Distinct().Count() != members.Count ||
            !members.Any(m => m.Id == DeviceId && !m.Removed)) return;
        var next = members.ToDictionary(m => m.Id);
        var old = Roster();
        var now = Now();
        // Added to the old group while the approving device was away: they come along, for new copies only.
        foreach (var m in old.Where(m => !next.ContainsKey(m.Id)))
            next[m.Id] = m with { HistoryToken = Ids.New(), AddedAt = now, UpdatedAt = Math.Max(now, m.UpdatedAt + 1) };
        var previous = GroupTag;
        SwitchGroup(id, key, new PreviousGroup(GroupId, now, old.Select(m => m.Id).ToList(),
            old.Where(m => m.Id != DeviceId && !next[m.Id].Removed).Select(m => m.Id).ToList()));
        _store.Members = next;
        EnsureOwnRecord();
        PrunePrevious();
        _store.SaveNow();
        if (distribute)
        {
            var msg = GroupMerge(previous, id, key, members);
            foreach (var m in old)
                if (_online.GetValueOrDefault(m.Id) is { SupportsMerge: true } s) s.SendJson(msg);
        }
        foreach (var session in _sessions.Where(x => x.IsMember).ToList())
        {
            session.Retired = true;
            session.Bye("rekey");
        }
        _dialing.Clear();
        _backoff.Clear();
        RefreshAdvertisement();
        Emit(MembersEvent());
        Emit(new NodeEvent.NearbyChanged(NearbyList()));
    }

    // ---- members that have not followed yet ----

    void LoadPreviousKeys()
    {
        foreach (var g in _store.State.Previous)
            if (_o.SecretStore.Load("group-key-" + g.Id) is { Length: 32 } key)
                _previousKeys.Add(new GroupKeys(g.Id, NcCrypto.GroupTag(key), NcCrypto.AuthKey(key)));
    }

    /// <summary>Keeps the group this device merges out of. Without <paramref name="leaving"/> (it left, or joined another
    /// group by pairing) the keys of earlier groups are dropped as well. Call before the group changes.</summary>
    void KeepPrevious(string next, PreviousGroup? leaving)
    {
        var known = _store.State.Previous;
        var kept = leaving is null ? [] : known.Where(g => g.Id != next && g.Id != leaving.Id).Append(leaving).TakeLast(PreviousGroup.Limit).ToList();
        _previousKeys.RemoveAll(k => k.Id == GroupId);
        _previousKeys.Add(new GroupKeys(GroupId, GroupTag, AuthKey));
        _previousKeys.RemoveAll(k => kept.All(g => g.Id != k.Id));
        foreach (var gone in known.Select(g => g.Id).Append(GroupId).Distinct())
            if (gone != next && kept.All(g => g.Id != gone)) _o.SecretStore.Delete("group-key-" + gone);
        _store.State.Previous = kept;
        _handovers.Clear();
    }

    /// <summary>Keys of previous groups <paramref name="id"/> may still use, oldest first.</summary>
    internal List<GroupKeys> HandoverKeys(string id)
    {
        if (_store.State.Previous.Count == 0 || _store.Members.GetValueOrDefault(id) is not { Removed: false }) return [];
        // It keeps coming back with the old key: it cannot take the new group, so stop trying for a while.
        if (_handovers.TryGetValue(id, out var h) && h.Count >= HandoverLimit && DateTime.UtcNow - h.Last < TimeSpan.FromHours(1)) return [];
        return _store.State.Previous.Where(g => g.Waiting.Contains(id))
            .Select(g => _previousKeys.FirstOrDefault(k => k.Id == g.Id)).OfType<GroupKeys>().ToList();
    }

    /// <summary>Advertised with this group's tag, or with a previous group's tag by a member that can still follow.</summary>
    bool IsReachable(Discovered d) => d.Gt == GroupTag || HandoverKeys(d.Id).Any(k => k.Tag == d.Gt);

    HashSet<string> WaitingMembers() => _store.State.Previous.SelectMany(g => g.Waiting)
        .Where(id => _store.Members.GetValueOrDefault(id) is { Removed: false }).ToHashSet();

    /// <summary>Gives a member that still uses a previous group the current one. It reconnects with the new key.</summary>
    void HandOver(PeerSession s, string pid, GroupKeys keys, bool supported)
    {
        if (HandoverKeys(pid).All(k => k.Id != keys.Id)) { s.Bye("shutdown"); return; }
        _handovers[pid] = (_handovers.GetValueOrDefault(pid).Count + 1, DateTime.UtcNow);
        // Versions before 1.5 cannot change groups. They follow after an update.
        if (!supported) { s.Bye("shutdown"); return; }
        s.SendJson(GroupMerge(keys.Tag, GroupId, GroupKey, MemberList()));
        s.Bye("rekey");
        _backoff[pid] = (DateTime.UtcNow.AddSeconds(1), 20);
    }

    /// <summary><paramref name="id"/> is connected in the current group: nothing left to hand over.</summary>
    void Followed(string id)
    {
        _handovers.Remove(id);
        if (!_store.State.Previous.Any(g => g.Waiting.Contains(id))) return;
        _store.State.Previous = _store.State.Previous.Select(g => g with { Waiting = g.Waiting.Where(w => w != id).ToList() }).ToList();
        PrunePrevious();
        _store.SaveSoon();
    }

    /// <summary>Drops previous groups nobody waits in, expired ones, and at once those a removed device still knows the key
    /// of.</summary>
    void PrunePrevious()
    {
        var previous = _store.State.Previous;
        if (previous.Count == 0) return;
        var now = Now();
        bool Active(string id) => _store.Members.GetValueOrDefault(id) is { Removed: false };
        var kept = previous
            .Select(g => g.Waiting.All(Active) ? g : g with { Waiting = g.Waiting.Where(Active).ToList() })
            .Where(g => g.Waiting.Count > 0 && now - g.MergedAt <= PreviousGroup.LifetimeMs &&
                !g.Members.Any(id => _store.Members.GetValueOrDefault(id) is { Removed: true }))
            .ToList();
        if (kept.SequenceEqual(previous)) return;
        foreach (var g in previous.Where(g => kept.All(k => k.Id != g.Id)))
        {
            _previousKeys.RemoveAll(k => k.Id == g.Id);
            if (g.Id != GroupId) _o.SecretStore.Delete("group-key-" + g.Id);
        }
        _store.State.Previous = kept;
        _store.SaveSoon();
    }
}
