using System.Security.Cryptography;
using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

/// <summary>Who a device is, another key for the group, and members that were away when it came: they get it when they come with an old one (PROTOCOL.md §5.3, §16.2). Whoever has a
/// device that was removed knows the old key as well. Before the removal, and after it to members that have not heard of it, that one can say anything: that it is another member, that a
/// member has another identity, or that there is one more.</summary>
public sealed partial class NearclipNode
{
    const int HandoverLimit = 6;
    /// <summary>No clock is further ahead.</summary>
    const long ClocksApartMs = 2 * Wire.DayMs;
    /// <summary>An identity that took the place of another one counts when it has been the same for so long.</summary>
    const long DoubtMs = 30 * Wire.DayMs;
    /// <summary>How long this device waits before it corrects again what others say about its identity.</summary>
    const long CorrectionMs = 60_000;
    long _correctedAt = long.MinValue / 2;

    readonly KeyPair _identity;
    /// <summary>The public key of the identity, as it is in the member record.</summary>
    readonly string _ownKey;
    /// <summary>The <c>authKey</c> of every key in <c>State.OldKeys</c>, by tag.</summary>
    readonly Dictionary<string, byte[]> _oldKeys = new();
    /// <summary>Handovers to a member that did not show up with the current key afterwards.</summary>
    readonly Dictionary<string, (int Count, DateTime Last)> _handovers = new();

    /// <summary>It is made once and stays, whatever group the device is in.</summary>
    static KeyPair LoadIdentity(ISecretStore secrets)
    {
        try
        {
            if (secrets.Load("identity") is { Length: 97 } stored) return new KeyPair(stored[..32], stored[32..]);
        }
        catch (Exception e) when (e is NearclipException or CryptographicException) { }
        var made = new KeyPair();
        secrets.Save([.. made.PrivateScalar, .. made.PublicX963], "identity");
        return made;
    }

    // ================================================================ old keys

    void LoadOldKeys()
    {
        // Before 1.9 the key of a group that was left stayed where it had been.
        foreach (var g in _store.State.Previous ?? [])
            if (_o.SecretStore.Load("group-key-" + g.Id) is { Length: 32 } key) KeepKey(new GroupKeys(key), g.Id, g.MergedAt, g.Waiting, [], g.Members);
        _store.State.Previous = null;
        foreach (var k in _store.State.OldKeys.ToList())
        {
            if (_o.SecretStore.Load("old-key-" + k.Tag) is { Length: 32 } auth) _oldKeys[k.Tag] = auth;
            else ForgetKey(k);
        }
    }

    void KeepKey(GroupKeys key, string group, long since, IEnumerable<string> waiting, IEnumerable<string> gone, List<string>? members = null)
    {
        var old = new OldKey(key.Tag, group, since, waiting.ToList(), gone.ToList(), members);
        // Without it those that are away have to be paired again.
        if (old.Waiting.Count == 0 || !TryStore(key.Auth, "old-key-" + key.Tag)) return;
        _oldKeys[key.Tag] = key.Auth;
        _store.State.OldKeys.RemoveAll(k => k.Tag == key.Tag);
        _store.State.OldKeys.Add(old);
        if (_store.State.OldKeys.Count > OldKey.Limit) ForgetKey(_store.State.OldKeys[0]);
    }

    /// <summary>A full disk must not keep a device in the group that the user removes.</summary>
    bool TryStore(byte[] secret, string name)
    {
        try { _o.SecretStore.Save(secret, name); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            LogMessage($"could not store {name}: {e.Message}");
            return false;
        }
        return true;
    }

    void ForgetKey(OldKey k)
    {
        _store.State.OldKeys.Remove(k);
        _oldKeys.Remove(k.Tag);
        _o.SecretStore.Delete("old-key-" + k.Tag);
    }

    /// <summary>Nobody follows this device: it leaves its group, or joins another one by pairing.</summary>
    void ForgetOldKeys()
    {
        foreach (var k in _store.State.OldKeys.ToList()) ForgetKey(k);
    }

    /// <summary>Drops the keys that nobody waits for and those that are over. Who is removed does not wait any more, whatever a record says later, and what only this device knew of it is
    /// over, too.</summary>
    void PruneOldKeys()
    {
        var state = _store.State;
        foreach (var id in state.PairedHere.Keys.Concat(state.Shown).Concat(state.Doubted.Keys).Where(id => !IsActive(id)).ToHashSet())
        {
            state.PairedHere.Remove(id);
            state.Shown.Remove(id);
            state.Doubted.Remove(id);
        }
        var now = Now();
        foreach (var k in state.OldKeys.ToList())
        {
            var gone = (k.Members ?? []).Where(id => !k.Gone.Contains(id) && _store.Members.GetValueOrDefault(id) is { Removed: true }).ToList();
            k.Gone.AddRange(gone);
            var changes = k.Waiting.RemoveAll(id => !IsActive(id)) + gone.Count;
            // Its own key again: it came back to the group.
            if (k.IsOver(now) || k.Tag == GroupTag) ForgetKey(k);
            else if (changes == 0) continue;
            _store.SaveSoon();
        }
    }

    // ================================================================ who a member is

    /// <summary>The identities by which a member can show who it is: the one that is known, unless that is in doubt, and the one from when it was paired with this device.</summary>
    IEnumerable<string> IdentitiesOf(string id) => new[] { _store.State.Doubted.ContainsKey(id) ? null : _store.Members.GetValueOrDefault(id)?.Key, IdentityWhenPaired(id) }.OfType<string>();

    /// <summary>Null when it had none, or was paired with another device.</summary>
    string? IdentityWhenPaired(string id) => _store.State.PairedHere.GetValueOrDefault(id) is { Length: > 0 } identity ? identity : null;

    /// <summary>This very device was paired with a member. Nothing is more certain than the identity it had then.</summary>
    void NotePaired(MemberRecord m)
    {
        _store.State.PairedHere[m.Id] = m.Key ?? "";
        _store.State.Doubted.Remove(m.Id);
        if (m.Key is not null) _store.State.Shown.Add(m.Id);
    }

    /// <summary>The member of a record or a list with the identity that counts: the one that it has shown here, or else the one that comes. Versions before 1.9 leave it out.</summary>
    MemberRecord WithIdentity(MemberRecord r, MemberRecord known)
    {
        if (known.Key is null || r.Key == known.Key) return r;
        if (r.Key is null || _store.State.Shown.Contains(r.Id)) return r with { Key = known.Key };
        _store.State.Doubted[r.Id] = Now();
        return r;
    }

    /// <summary>What a member shows on a session with the current key is its identity from then on, and no record brings another one. When that takes the place of another one, either the
    /// device was set up anew, or somebody who still is in the group speaks for it and wants to come back as this device after its own removal. Nobody can tell, so it gets no key of
    /// the group by itself until it has been the same for a while.</summary>
    void NoteShown(PeerSession s)
    {
        if (s.PeerRecord?.Key is not { } key || _store.Members.GetValueOrDefault(s.PeerId!) is not { } m || !s.Shows(key)) return;
        var (state, now) = (_store.State, Now());
        if (m.Key is { } before && before != key) state.Doubted[m.Id] = now;
        else if (state.Doubted.TryGetValue(m.Id, out var since) && Math.Abs(now - since) > DoubtMs) state.Doubted.Remove(m.Id);
        else if (state.Shown.Contains(m.Id)) return;
        state.Shown.Add(m.Id);
        _store.Members[m.Id] = m with { Key = key };
        _store.SaveSoon();
    }

    /// <summary>Whether the peer is the member it says it is, as far as this device can tell. Versions before 1.9 have no identity.</summary>
    bool IsWhoItSays(PeerSession s) => _store.Members.GetValueOrDefault(s.PeerId!) is { Removed: false } m && (m.Key is null || IdentitiesOf(m.Id).Any(s.Shows));

    /// <summary>Members as the others hear of them: without an identity that is in doubt here.</summary>
    List<MemberRecord> Told(IEnumerable<MemberRecord> members) => members.Select(m => _store.State.Doubted.ContainsKey(m.Id) ? m with { Key = null } : m).ToList();

    // ================================================================ another key for the group

    /// <summary>Another key for this group, or the one of a group this device moves to (§5.3, §11). It comes from a member of the group with that key, which has shown who it is there.</summary>
    void HandleNewKey(JsonElement o, PeerSession s)
    {
        // This device was away, and waits for it. Meanwhile the one that gives it can have been removed here.
        var late = s.AwaitsKey;
        if ((!late && !IsRegistered(s)) || !IsActive(s.PeerId!) || Str(o, "previous") != s.Tag || Ids.Read(Str(o, "groupId")) is not { } id ||
            B64u.Decode(Str(o, "key")) is not { Length: 32 } key) return;
        var moves = id != GroupId;
        // When both have left the group of the old key for the same one, it comes as a group_merge as well.
        if (Str(o, "t") == "group_merge" ? !moves && s.Handover is null : moves) return;
        var list = ReadMembers(o, "members").Where(m => Wire.IsTime(m.UpdatedAt)).ToList();
        if (!IsList(list) || list.Find(m => m.Id == s.PeerId) is not { Removed: false } giver || (giver.Key is { } identity && !s.Shows(identity))) return;
        s.AwaitsKey = false;
        if (s.Handover is not null)
        {
            TakeOtherKey(s, id, key, list);
            return;
        }
        if (late) ForgetIdentities(areListed: giver.Key is not null);
        if (moves) InstallMerge(id, key, list, distribute: false);
        else
        {
            var before = Roster(DeviceId);
            TakeMembers(list);
            ChangeKey(key, RemovedOf(before), s, late);
            SettleMembers(before);
        }
        if (late) DialMember(giver.Id, DialCandidates(giver.Id));
    }

    /// <summary>Each member once, and this device is one of them.</summary>
    bool IsList(List<MemberRecord> members) =>
        members.Count <= Wire.MaxMembers && members.DistinctBy(m => m.Id).Count() == members.Count && members.Any(m => m.Id == DeviceId && !m.Removed);

    /// <summary>This device was away. Whoever was removed meanwhile can have told and shown it anything about the identities of the others, so only those in the list count that comes
    /// now.</summary>
    /// <param name="areListed">Versions before 1.9 leave them out.</param>
    void ForgetIdentities(bool areListed)
    {
        _store.State.Shown.Clear();
        if (!areListed) return;
        _store.State.Doubted.Clear();
        foreach (var m in Roster(DeviceId)) _store.Members[m.Id] = m with { Key = null };
    }

    /// <summary>A member of a list that came with a key. One that is removed there is removed here, whatever a record says about a later time.</summary>
    MemberRecord FromList(MemberRecord r)
    {
        if (r.Id == DeviceId || !_store.Members.TryGetValue(r.Id, out var known)) return r;
        if (!r.Removed) return WithIdentity(r, known);
        return r with { UpdatedAt = Math.Max(r.UpdatedAt, known.Removed ? known.UpdatedAt : TimeOfChange(known.UpdatedAt)) };
    }

    /// <summary>The members are the ones in the list that has come with a key, whatever the times in the records say. Of the others only those stay that this very device was paired with,
    /// with the identity they had then.</summary>
    void TakeMembers(List<MemberRecord> list)
    {
        var next = list.ToDictionary(m => m.Id, FromList);
        next[DeviceId] = OwnRecord;
        foreach (var known in _store.Members.Values.Where(m => !next.ContainsKey(m.Id) && (m.Removed || _store.State.PairedHere.ContainsKey(m.Id))))
            next[known.Id] = known.Removed ? known : known with { Key = IdentityWhenPaired(known.Id) };
        _store.Members = next;
    }

    /// <summary>Those of them that are removed now.</summary>
    List<string> RemovedOf(IEnumerable<MemberRecord> members) => members.Select(m => m.Id).Where(id => _store.Members.GetValueOrDefault(id) is { Removed: true }).ToList();

    /// <summary>Both sides have had a new key since the one of the session, and this one takes the other (§16.2). Each of them can have been told things by the devices that the other one
    /// had removed, so only those stay on whom both agree. Such a device can also know the key that has just come, or have made it, so the key is changed once more.</summary>
    void TakeOtherKey(PeerSession s, string id, byte[] key, List<MemberRecord> list)
    {
        if (_store.State.OldKeys.Find(k => k.Tag == s.Tag) is not { } old) return;
        var (peer, gone, moves) = (s.PeerId!, GoneSince(old), id != GroupId);
        // The others have only moved to another group, and nobody was removed here who could have a part in that.
        if (moves && gone.Count == 0)
        {
            ForgetIdentities(areListed: true);
            InstallMerge(id, key, list, distribute: false);
            Followed(peer);
            DialMember(peer, DialCandidates(peer));
            return;
        }
        var (before, agreed) = (Roster(DeviceId), Agreed(list, peer, gone, moves));
        ForgetIdentities(areListed: true);
        if (moves) InstallMerge(id, key, agreed, distribute: false);
        else
        {
            _store.Members = agreed.ToDictionary(m => m.Id);
            ChangeKey(key, RemovedOf(before), late: true);
        }
        // The peer has the key that has just come, and none from before.
        Followed(peer);
        ChangeKey(NcCrypto.Random(32), gone, late: true);
        SettleMembers(before);
        DialMember(peer, DialCandidates(peer), new GroupKeys(key));
    }

    /// <summary>The members that are active here and in the list of the <paramref name="peer"/>, with the identity that both know or else the one from when they were paired with this device,
    /// and those that were paired with it. The others can be made up. Those of another group come back through the devices they were paired with.</summary>
    List<MemberRecord> Agreed(List<MemberRecord> list, string peer, HashSet<string> gone, bool moves)
    {
        var theirs = list.ToDictionary(m => m.Id);
        // Who is only removed there is so here as well.
        var agreed = list.Where(r => r.Removed && !_store.Members.ContainsKey(r.Id)).Append(moves ? theirs[DeviceId] : OwnRecord).ToList();
        foreach (var m in _store.Members.Values.Where(m => m.Id != DeviceId))
        {
            var (r, isGone) = (theirs.GetValueOrDefault(m.Id), gone.Contains(m.Id));
            var latest = Math.Max(m.UpdatedAt, r?.UpdatedAt ?? 0);
            if (isGone || m.Removed || r is { Removed: true })
            {
                // It stays out on every device, also where the last one heard that it was added again. A merge forgets who was removed in the old group before.
                if (!moves || isGone || r is { Removed: true })
                    agreed.Add(m with { Removed = true, UpdatedAt = m.Removed && r is not { Removed: false } ? latest : TimeOfChange(latest) });
            }
            else if (r is not null)
            {
                var identity = m.Id == peer ? r.Key : r.Key == m.Key && !_store.State.Doubted.ContainsKey(m.Id) ? m.Key : IdentityWhenPaired(m.Id);
                agreed.Add((moves || r.UpdatedAt > m.UpdatedAt ? r : m) with { Key = identity });
            }
            // After a merge they come along (InstallMerge).
            else if (!moves && _store.State.PairedHere.ContainsKey(m.Id)) agreed.Add(m with { Key = IdentityWhenPaired(m.Id) });
        }
        return agreed;
    }

    /// <summary>What follows when the members are others than before.</summary>
    void SettleMembers(List<MemberRecord> before)
    {
        // Who is new here has the current key (§12.8).
        foreach (var m in Roster(DeviceId).ExceptBy(before.Select(m => m.Id), m => m.Id)) _store.State.SessionAt[m.Id] = Now();
        PruneOldKeys();
        _store.SaveSoon();
        Emit(MembersEvent());
    }

    /// <summary>Changes the key of the group, whose members are the ones there are now. The last one is kept for those that are away. The members that are connected get the key at once,
    /// apart from <paramref name="from"/>, which has it.</summary>
    /// <param name="gone">Who was removed.</param>
    /// <param name="late">It comes from a device that was away itself, or goes to one. Nobody gets it at once: whoever was removed has had time to connect here as somebody else. The others come
    /// back and show who they are.</param>
    void ChangeKey(byte[] key, IReadOnlyCollection<string> gone, PeerSession? from = null, bool late = false)
    {
        var last = new GroupKeys(GroupTag, AuthKey);
        KeepKey(last, GroupId, Now(), Roster(DeviceId).Select(m => m.Id), gone);
        // Members that have no session after this moment missed the rotation (§12.8).
        _store.State.RekeyedAt = Now();
        _store.State.ReplacedTag = last.Tag;
        SetGroupKey(key);
        PruneOldKeys();
        _store.SaveNow();
        // Before anybody else hears of it. When that is not possible, the change is made again at the next start (FinishKeyChange).
        TryStore(key, "group-key-" + GroupId);
        var message = NewKey("rekey", last.Tag, GroupId, key, Told(MemberList()));
        foreach (var s in _online.Values)
            if (!late && s != from && s.SupportsRekey && IsWhoItSays(s)) s.SendJson(message);
        foreach (var s in _sessions.ToList())
        {
            s.Retired = true;
            s.Bye(s.PeerId is { } pid && _store.Members.GetValueOrDefault(pid) is { Removed: true } ? "removed" : "rekey");
        }
        RefreshAdvertisement();
        _backoff.Clear();
    }

    /// <summary>Nearclip was ended before the last step of a change: it still uses a key that somebody knows who was removed. The other members can have the new one already. They find
    /// together as if each side had removed a device.</summary>
    void FinishKeyChange()
    {
        if (_store.State.ReplacedTag == GroupTag) ChangeKey(NcCrypto.Random(32), _store.State.OldKeys.Find(k => k.Tag == GroupTag)?.Gone ?? []);
        PruneOldKeys();
    }

    // ================================================================ handing over

    /// <summary>Old keys that <paramref name="id"/> may still come with, the last one first.</summary>
    internal List<GroupKeys> HandoverKeys(string id)
    {
        // It keeps coming back with the old key: it cannot take the new group, so stop trying for a while.
        if (_handovers.TryGetValue(id, out var h) && h.Count >= HandoverLimit && DateTime.UtcNow - h.Last < TimeSpan.FromHours(1)) return [];
        return Enumerable.Reverse(_store.State.OldKeys).Where(k => CanFollow(id, k)).Select(k => new GroupKeys(k.Tag, _oldKeys[k.Tag])).ToList();
    }

    bool CanFollow(string id, OldKey k) => k.Waiting.Contains(id) && IsActive(id) && (!k.NeedsProof || IdentitiesOf(id).Any());

    /// <summary>Advertised with this group's tag, or by a member that can still follow: with the tag of an old key, or with any when it can show who it is, because it can have changed the
    /// key itself.</summary>
    bool IsReachable(Discovered d) => d.Gt == GroupTag || (HandoverKeys(d.Id) is { Count: > 0 } keys && (keys.Any(k => k.Tag == d.Gt) || IdentitiesOf(d.Id).Any()));

    /// <summary>The members that come back by themselves. One whose identity is in doubt may not have the one any more by which it could.</summary>
    HashSet<string> WaitingMembers() => _store.State.OldKeys.SelectMany(k => k.Waiting.Where(id => CanFollow(id, k) && !_store.State.Doubted.ContainsKey(id))).ToHashSet();

    /// <summary>The one of them that was last seen at this address. Who only has an address to connect to does not know whose it is.</summary>
    string? WaitingAt(Endpoint? address) =>
        address is null ? null : WaitingMembers().FirstOrDefault(id => _store.State.Endpoints.GetValueOrDefault(id)?.Contains(address) == true);

    /// <summary>Gives a member that comes with an old key and has shown who it is the current one. It connects again with that.</summary>
    void HandOver(PeerSession s, string pid, IReadOnlyList<Endpoint> addresses)
    {
        // Without the right proof nothing that it says counts: the real member is still away. Versions before 1.9 have none, and can follow as long as nobody was removed who knows the key.
        if (HandoverKeys(pid).All(k => k.Tag != s.Tag) || _store.State.OldKeys.Find(k => k.Tag == s.Tag) is not { } old ||
            (!IdentitiesOf(pid).Any(s.Shows) && (old.NeedsProof || s.PeerTag is not null)))
        {
            s.Bye("shutdown");
            return;
        }
        RememberEndpoints(pid, addresses);
        if (s.PeerTag == GroupTag)
        {
            // Somebody else has given it the key, and what was seen of it on the network is from before that. With that tag the two would only ever meet like this.
            if (_discovered.TryGetValue(pid, out var seen)) _discovered[pid] = seen with { Gt = GroupTag };
            s.Bye("rekey");
            DialMember(pid, DialCandidates(pid));
            return;
        }
        var moved = old.Group != GroupId;
        // It has another key by now, too. When only one of the two is in another group, both belong there. Otherwise the greater tag stays.
        if (s.PeerTag is { } theirs && (s.HasMoved == moved ? string.CompareOrdinal(theirs, GroupTag) > 0 : !moved))
        {
            s.AwaitsKey = true;
            return;
        }
        _handovers[pid] = (_handovers.GetValueOrDefault(pid).Count + 1, DateTime.UtcNow);
        // Versions before 1.5 cannot change groups. They follow after an update.
        if (moved ? s.SupportsMerge : s.SupportsRekey) s.SendJson(NewKey(moved ? "group_merge" : "rekey", old.Tag, GroupId, GroupKey, MembersFor(old)));
        s.Bye("rekey");
        _backoff[pid] = (DateTime.UtcNow.AddSeconds(1), 20);
    }

    /// <summary>Who was removed since this was the current key and has not come back with a newer one.</summary>
    HashSet<string> GoneSince(OldKey old) => _store.State.OldKeys.SkipWhile(k => k != old).SelectMany(k => k.Gone).ToHashSet();

    /// <summary>The members as a device hears of them that still has this key. Whoever was removed since is out, also when a record says that it was added again, or when the group this device
    /// has moved to does not know it.</summary>
    List<MemberRecord> MembersFor(OldKey old)
    {
        var (gone, now) = (GoneSince(old), Now());
        return
        [
            .. Told(MemberList()).Select(m => !m.Removed && gone.Contains(m.Id) ? m with { Removed = true, UpdatedAt = TimeOfChange(m.UpdatedAt) } : m),
            .. gone.Where(id => !_store.Members.ContainsKey(id)).Select(id => new MemberRecord(id, "", "", null, null, now, now, true)),
        ];
    }

    /// <summary><paramref name="id"/> is connected with the current key: nothing left to hand over.</summary>
    void Followed(string id)
    {
        _handovers.Remove(id);
        foreach (var k in _store.State.OldKeys)
        {
            k.Waiting.Remove(id);
            k.Gone.Remove(id);
        }
        PruneOldKeys();
        _store.SaveSoon();
    }
}
