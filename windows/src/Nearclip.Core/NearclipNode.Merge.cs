using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>Merging two groups (PROTOCOL.md §5.3).</summary>
public sealed partial class NearclipNode
{
    /// <summary>How long a device that was just added gets redialed every second when it does not know the group yet.</summary>
    const long SettlingMs = 10_000;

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
        InstallMerge(accept.GroupId, accept.Key, accept.Members, distribute: true);
        if (GroupId == old) return;
        NotePaired(accept.Device);
        Emit(new NodeEvent.Paired(GroupId, accept.Device.Id, accept.Device.Name, accept.Device.Platform, false));
    }

    /// <summary>Moves this device into another group: one its user approved, or one a member of its group approved for all
    /// of them.</summary>
    /// <param name="distribute">It was approved here. The members that are connected hear of it from this device.</param>
    void InstallMerge(string id, byte[] key, List<MemberRecord> members, bool distribute)
    {
        if (id == GroupId || Ids.Read(id) != id || !IsList(members)) return;
        var next = members.ToDictionary(m => m.Id, FromList);
        var (state, old, now) = (_store.State, Roster(DeviceId), Now());
        bool Stays(string member) => next.GetValueOrDefault(member) is { Removed: false };
        var gone = old.Select(m => m.Id).Where(member => next.GetValueOrDefault(member) is { Removed: true }).ToList();
        // Added to the old group while the approving device was away: they come along, for new copies only. Once somebody was removed, the ones that this device was not paired with can be
        // made up (§16.2).
        foreach (var m in old.Where(m => !next.ContainsKey(m.Id) && (gone.Count == 0 || state.PairedHere.ContainsKey(m.Id))))
            next[m.Id] = m with { HistoryToken = Ids.New(), AddedAt = now, UpdatedAt = TimeOfChange(m.UpdatedAt), Key = gone.Count == 0 ? m.Key : IdentityWhenPaired(m.Id) };
        KeepKey(new GroupKeys(GroupTag, AuthKey), GroupId, now, old.Select(m => m.Id).Where(Stays), gone, [DeviceId, .. old.Select(m => m.Id)]);
        var (left, previous) = (GroupId, GroupTag);
        var (paired, shown, doubted) = (state.PairedHere.Where(p => Stays(p.Key)).ToList(), state.Shown.Where(Stays).ToList(), state.Doubted.Where(d => Stays(d.Key)).ToList());
        SwitchGroup(id, key);
        // They are who they were in the old group.
        foreach (var (member, identity) in paired) state.PairedHere[member] = identity;
        state.Shown.UnionWith(shown);
        foreach (var (member, since) in doubted) state.Doubted[member] = since;
        _store.Members = next;
        EnsureOwnRecord();
        PruneOldKeys();
        if (_store.SaveNow()) _o.SecretStore.Delete("group-key-" + left);
        if (distribute)
        {
            var msg = NewKey("group_merge", previous, id, key, Told(members));
            foreach (var s in _online.Values)
                if (s.SupportsMerge && IsWhoItSays(s)) s.SendJson(msg);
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
}
