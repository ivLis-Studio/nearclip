using System.Text.Json;
using static Nearclip.Core.WireJson;

namespace Nearclip.Core;

public sealed partial class NearclipNode
{
    internal List<MemberRecord> Roster() => MemberList().Where(m => !m.Removed).ToList();

    bool RosterMatches(List<MemberRecord> roster) =>
        roster.Count == Roster().Count && roster.All(m => _store.Members.GetValueOrDefault(m.Id) is { Removed: false } current && current.Name == m.Name);

    static string MergeNames(PeerSession s) =>
        string.Join(", ", s.LocalGroup.Concat(s.OtherGroup).Select(m => m.Name));

    internal bool ValidMerge(PeerSession s) =>
        s.Merging && RosterMatches(s.LocalGroup) && s.OtherGroup.Any(m => m.Id == s.PeerId) &&
        s.OtherGroup.Select(m => m.Id).Distinct().Count() == s.OtherGroup.Count &&
        s.OtherGroup.All(m => !m.Removed && !_store.Members.ContainsKey(m.Id) &&
            (s.ReceivedOffer || !string.IsNullOrEmpty(m.HistoryToken))) &&
        (!s.ReceivedOffer || Roster().All(m => m.Id == DeviceId ||
            _online.GetValueOrDefault(m.Id) is { SupportsMerge: true, IsClosing: false }));

    void AcceptMerge(PeerSession s, PairAcceptInfo accept)
    {
        var expected = s.LocalGroup.Concat(s.OtherGroup).Select(m => m.Id).ToHashSet();
        if (!expected.SetEquals(accept.Members.Where(m => !m.Removed).Select(m => m.Id)) ||
            s.LocalGroup.Any(m => !accept.Members.Any(r => r.Id == m.Id && r.HistoryToken == m.HistoryToken))) return;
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

    void InstallMerge(string id, byte[] key, List<MemberRecord> members, bool distribute)
    {
        if (id == GroupId || !Guid.TryParseExact(id, "D", out _) ||
            members.Select(m => m.Id).Distinct().Count() != members.Count) return;
        var next = members.ToDictionary(m => m.Id);
        var old = Roster();
        if (members.Count(m => !m.Removed) <= old.Count ||
            old.Any(m => next.GetValueOrDefault(m.Id) is not { Removed: false, HistoryToken: not null })) return;
        var previous = GroupTag;
        SwitchGroup(id, key);
        _store.Members = next;
        _store.SaveNow();
        if (distribute)
        {
            var msg = WireJson.Object(w =>
            {
                w.WriteString("t", "group_merge"); w.WriteString("previous", previous); w.WriteString("groupId", id);
                w.WriteString("key", B64u.Encode(key));
                w.WritePropertyName("members"); WriteMembers(w, members);
            });
            foreach (var m in old) if (m.Id != DeviceId) _online[m.Id].SendJson(msg);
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
