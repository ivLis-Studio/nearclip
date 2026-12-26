using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Sdk;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>PROTOCOL.md §16.2: members that were away when the key changed come back by themselves, and nobody else does. Whoever has a device that was removed knows the old key and
/// everything about the others that is not secret, and has software of its own. It can speak to the members before the removal, and later to those that have not heard of it.</summary>
public sealed class IdentityTests : IDisposable
{
    readonly List<IDisposable> _open = [];
    readonly Dictionary<TestPeer, FakeDiscovery> _networks = [];

    TestPeer Peer(string name, FakeClock? clock = null, string? dir = null)
    {
        var network = new FakeDiscovery();
        var p = new TestPeer(name, dir, clock, network, app: "1.9.0");
        _open.Add(p);
        _networks[p] = network;
        return p;
    }

    public void Dispose()
    {
        foreach (var o in _open) o.Dispose();
    }

    static MemberRecord? RecordOf(TestPeer of, TestPeer at) => RecordOf(of.Id, at);

    static MemberRecord? RecordOf(string id, TestPeer at) => at.Node.Snapshot().Members.FirstOrDefault(m => m.Id == id);

    static HashSet<string> Active(TestPeer p) => p.Node.Snapshot().Members.Where(m => !m.Removed).Select(m => m.Id).ToHashSet();

    static bool AreConnected(TestPeer a, TestPeer b) => a.Node.Snapshot().Online.Contains(b.Id) && b.Node.Snapshot().Online.Contains(a.Id);

    /// <summary>Both have the key that came after this one and are connected with it. For a moment the sessions with the old one still count as connected.</summary>
    static void Reconnected(TestPeer a, TestPeer b, string old)
    {
        static bool IsBack(TestPeer p, TestPeer at) => at.Node.OldKeyList.All(k => !k.Waiting.Contains(p.Id));
        Until(() => b.Node.CurrentTag != old && b.Node.CurrentTag == a.Node.CurrentTag && AreConnected(a, b) && IsBack(a, b) && IsBack(b, a), "connected with the new key");
    }

    /// <summary>A group of the first one with the others, who all know who the others are.</summary>
    static void Group(TestPeer first, params TestPeer[] others)
    {
        foreach (var p in others) Pair(first, p);
        TestPeer[] all = [first, .. others];
        Until(() => all.All(p => all.All(q => RecordOf(q, p)?.Key is not null)), "everybody is known");
    }

    static void GoOffline(TestPeer p, params TestPeer[] from)
    {
        p.Node.SetPaused(true);
        Until(() => from.All(q => !q.Node.Snapshot().Online.Contains(p.Id)), p.Name + " is offline");
    }

    static void Resume(TestPeer p)
    {
        p.Mark();
        p.Node.SetPaused(false);
        p.Wait<NodeEvent.Ready>("it listens again");
    }

    static void Remove(TestPeer at, string id)
    {
        var before = at.Node.CurrentTag;
        at.Node.RemoveMember(id);
        Until(() => at.Node.CurrentTag != before, "another key");
    }

    /// <summary>What devices on the same network see of each other, until these are connected.</summary>
    void Meet(params TestPeer[] peers)
    {
        foreach (var p in peers) p.Node.SetPaused(false);
        var end = DateTime.UtcNow.AddSeconds(40);
        while (!peers.All(p => peers.All(q => p == q || AreConnected(p, q))))
        {
            if (DateTime.UtcNow > end)
                throw new XunitException("they do not find together:\n" + string.Join("\n", peers.Select(p => $"{p.Node.CurrentTag}, before {string.Join(", ", p.Node.OldKeyList.Select(k =>
                    $"{k.Tag} waiting for {string.Join(" ", k.Waiting)}, gone {string.Join(" ", k.Gone)}"))}, id {p.Id}, {p.Recent()}")));
            foreach (var p in peers) Show(p, peers.Where(q => q != p));
            Thread.Sleep(200);
        }
    }

    void Show(TestPeer to, IEnumerable<TestPeer> others) => _networks[to].Publish(others.Select(q => new DiscoveredService(q.Name,
        new Dictionary<string, string> { ["v"] = "1", ["id"] = q.Id, ["nm"] = q.Name, ["pf"] = "cli", ["gt"] = q.Node.CurrentTag }, [new Endpoint("127.0.0.1", q.Port)])).ToArray());

    /// <summary>What somebody finds on a device that shows who it is.</summary>
    KeyPair IdentityOf(TestPeer p)
    {
        var stored = p.Secrets.Load("identity")!;
        return Keep(new KeyPair(stored[..32], stored[32..]));
    }

    KeyPair Keep(KeyPair identity)
    {
        _open.Add(identity);
        return identity;
    }

    static string Public(KeyPair identity) => B64u.Encode(identity.PublicX963);

    static bool IsKey(JsonElement message) => WireJson.Str(message, "t") is "rekey" or "group_merge";

    static MemberRecord MadeUp(KeyPair identity) => new(Ids.New(), "One more", "cli", null, "1.9.0", 5, 5, false, Key: Public(identity));

    /// <summary>Somebody with software of its own, as a member that the node takes for one.</summary>
    static ScriptedMember Call(TestPeer at, string id, byte[] key, KeyPair? identity, long? added = null, Func<MemberRecord, MemberRecord>? device = null)
    {
        var session = new ScriptedMember(at, features: true, id, "1.9.0", key, identity, added: added, device: device);
        session.Next("inv");
        return session;
    }

    /// <summary>Connects with a key that is not the current one, and gets no other.</summary>
    static void GetsNothing(TestPeer at, string id, byte[] key, KeyPair? shown, string? newer = null, Func<MemberRecord, MemberRecord>? device = null)
    {
        ScriptedMember impostor;
        try { impostor = new ScriptedMember(at, features: true, id, key: key, identity: shown, newer: newer, device: device); }
        catch (XunitException e) when (e.Message.Contains("group_mismatch")) { return; }
        using (impostor) Assert.DoesNotContain(impostor.Rest(), IsKey);
    }

    // ---------------------------------------------------------------- coming back

    /// <summary>The phone gets the new key from one device, and what the other one has seen of it on the network is from before that.</summary>
    [Fact]
    public void WhoHasTheNewKeyAlready_IsMetWithThat()
    {
        var (a, lost, c, d) = (Peer("Mac"), Peer("Lost"), Peer("Phone"), Peer("Windows"));
        Group(a, lost, c, d);
        GoOffline(c, a);
        var old = a.Node.CurrentTag;
        a.Node.RemoveMember(lost.Id);
        Reconnected(a, d, old);
        GoOffline(a, d);
        Meet(c, d);
        Assert.Equal([c.Id], a.Node.Snapshot().Waiting);
        // The phone does not know where the Mac is.
        c.ChangeState(s =>
        {
            var state = System.Text.Json.Nodes.JsonNode.Parse(s)!;
            state["endpoints"] = new System.Text.Json.Nodes.JsonObject();
            return state.ToJsonString();
        });
        Resume(a);
        _networks[a].Publish(new DiscoveredService(c.Name, new Dictionary<string, string> { ["v"] = "1", ["id"] = c.Id, ["nm"] = c.Name, ["pf"] = "cli", ["gt"] = old },
            [new Endpoint("127.0.0.1", c.Port)]));
        Until(() => AreConnected(a, c), "connected", 8);
        Assert.Empty(a.Node.Snapshot().Waiting);
    }

    [Theory]
    [InlineData("it")]
    [InlineData("the other one")]
    [InlineData("a third one")]
    public async Task AMemberThatWasAway_ComesBackByItself(string dials)
    {
        var (a, lost, c, d) = (Peer("Mac"), Peer("Lost"), Peer("Phone"), Peer("Windows"));
        Group(a, lost, c, d);
        var before = c.Node.SendText("before")!;
        a.Wait<NodeEvent.ClipAdded>("before", e => e.Clip.Id == before.Id);
        GoOffline(c, a);
        var old = a.Node.CurrentTag;
        a.Node.RemoveMember(lost.Id);
        Reconnected(a, d, old);
        foreach (var p in new[] { a, d })
        {
            Until(() => p.Node.Snapshot().Waiting.SetEquals([c.Id]), "only the phone is waited for");
            Assert.Empty(p.Node.Snapshot().Repair);
            Assert.Equal((old, 1), (p.Node.OldKeyList.Single().Tag, p.Node.OldKeyList.Count));
        }
        Assert.Equal(MemberState.Waiting, (await a.Node.CheckConnectionsAsync()).Single(m => m.Id == c.Id).State);
        a.Restart();
        Assert.Equal([c.Id], a.Node.Snapshot().Waiting);
        var missed = a.Node.SendText("while the phone was away")!;

        Resume(c);
        if (dials == "it") c.Node.Connect("127.0.0.1", a.Port);
        else Show(dials == "the other one" ? a : d, [c]);
        Until(() => c.Node.CurrentTag == a.Node.CurrentTag, "it has the key", 20);
        Meet(a, c, d);
        Assert.Equal(new HashSet<string> { a.Id, c.Id, d.Id }, Active(c));
        c.Wait<NodeEvent.ClipAdded>("what it missed", e => e.Clip.Id == missed.Id);
        Assert.NotNull(c.Find(before.Id));
        foreach (var p in new[] { a, d })
        {
            Until(() => p.Node.OldKeyList.Count == 0, "nobody is waited for");
            Assert.Null(p.Secrets.Load("old-key-" + old));
            Assert.Empty(p.Node.Snapshot().Waiting);
        }
    }

    /// <summary>It was paired on a device that had not heard of the removal. Only that one can say that it belongs to the group.</summary>
    [Fact]
    public void ANewDevice_FollowsTheOneItWasPairedOn()
    {
        var (a, lost, c, n) = (Peer("Mac"), Peer("Lost"), Peer("Windows"), Peer("New phone"));
        Group(a, lost, c);
        GoOffline(a, lost, c);
        a.Node.RemoveMember(lost.Id);
        Pair(c, n);
        Until(() => RecordOf(n, c)?.Key is not null, "known");
        lost.Node.SetPaused(true);
        Meet(a, c);
        Meet(a, c, n);
        foreach (var p in new[] { a, c, n })
        {
            Until(() => Active(p).SetEquals([a.Id, c.Id, n.Id]), "the same members");
            Assert.Equal(a.Node.CurrentTag, p.Node.CurrentTag);
        }
    }

    /// <summary>Each removed a device while the other one was away, the same or not. Either of them may know the key of the side that had not heard of its removal, and has told it of a device
    /// that does not exist. Meanwhile somebody has paired a new one there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothRemovedADevice_AndFindTogether(bool same)
    {
        var (a, b, x, y) = (Peer("Mac"), Peer("Windows"), Peer("X"), Peer("Y"));
        Group(a, b, x, y);
        var key = a.Node.GroupKey;
        var (itsX, itsY, made) = (IdentityOf(x), IdentityOf(y), MadeUp(IdentityOf(x)));
        foreach (var p in new[] { b, x, y }) GoOffline(p, a);
        Remove(a, x.Id);
        Assert.Equal([x.Id], a.Node.OldKeyList.Single().Gone);
        a.Node.SetPaused(true);
        Resume(b);
        using (var liar = Call(b, x.Id, key, itsX))
        {
            liar.Send(WireJson.Members([made]));
            liar.Sync();
        }
        var e = Peer("New phone");
        Pair(b, e);
        Until(() => RecordOf(e, b)?.Key is not null, "known");
        GoOffline(e, b);
        Remove(b, (same ? x : y).Id);
        var (keyA, keyB) = (a.Node.GroupKey, b.Node.GroupKey);
        a.Restart();
        Meet(a, b);
        Assert.Equal(a.Node.CurrentTag, b.Node.CurrentTag);
        Assert.DoesNotContain(a.Node.CurrentTag, new[] { key, keyA, keyB }.Select(NcCrypto.GroupTag));
        HashSet<string> left = same ? [a.Id, b.Id, y.Id, e.Id] : [a.Id, b.Id, e.Id];
        foreach (var p in new[] { a, b }) Until(() => Active(p).SetEquals(left), "the same members");
        foreach (var at in new[] { a, b })
            foreach (var known in new[] { key, keyA, keyB })
            {
                GetsNothing(at, x.Id, known, itsX);
                GetsNothing(at, made.Id, known, itsX);
                if (!same) GetsNothing(at, y.Id, known, itsY);
            }
        // Everybody else still finds the way back.
        Meet(b, e);
        if (same) Meet(a, y);
        foreach (var p in same ? new[] { b, e, y } : [b, e]) Assert.Equal(a.Node.CurrentTag, p.Node.CurrentTag);
        Assert.Equal(left, Active(e));
    }

    /// <summary>One moved to another group and the other one removed a device. Everybody but that ends up in the other group, whichever tag is the greater one.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void OneMovedToAnotherGroup_AndTheOtherRemovedADevice(int _)
    {
        var (a, b, lost) = (Peer("Mac"), Peer("Windows"), Peer("Lost"));
        var (x, z) = (Peer("Tablet"), Peer("Phone"));
        Group(a, b, lost);
        Group(x, z);
        var (key, itsOwn) = (a.Node.GroupKey, IdentityOf(lost));
        GoOffline(lost, a, b);
        GoOffline(a, b);
        a.Node.RemoveMember(lost.Id);
        MergeTests.Merge(x, b);
        Until(() => Active(z).Count == 5, "merged");
        var (moved, tag) = (b.Node.GroupKey, b.Node.CurrentTag);
        Meet(a, b);
        Assert.NotEqual(tag, a.Node.CurrentTag);
        Meet(a, b, x, z);
        foreach (var p in new[] { a, b, x, z })
        {
            Until(() => Active(p).SetEquals([a.Id, b.Id, x.Id, z.Id]), "the same members");
            Assert.Equal((a.Node.CurrentTag, a.Node.GroupId), (p.Node.CurrentTag, p.Node.GroupId));
            foreach (var known in new[] { key, moved }) GetsNothing(p, lost.Id, known, itsOwn);
        }
    }

    /// <summary>The PC removes a device and then joins another group with the others. The phone, which was away all the time, still knows the removed one, and one that this has made up.</summary>
    [Fact]
    public void WhoWasRemovedBeforeAMerge_DoesNotComeAlong()
    {
        var (a, x) = (Peer("Mac"), Peer("Tablet"));
        var (b, c, lost) = (Peer("Windows"), Peer("Phone"), Peer("Lost"));
        Group(b, c, lost);
        Group(a, x);
        var (key, itsOwn) = (b.Node.GroupKey, IdentityOf(lost));
        var made = MadeUp(itsOwn);
        foreach (var p in new[] { c, lost }) GoOffline(p, b);
        Remove(b, lost.Id);
        MergeTests.Merge(a, b);
        HashSet<string> left = [a.Id, b.Id, c.Id, x.Id];
        Until(() => Active(b).SetEquals(left), "merged");
        Resume(c);
        using (var liar = Call(c, lost.Id, key, itsOwn))
        {
            liar.Send(WireJson.Members([made]));
            liar.Sync();
        }
        Meet(b, c);
        foreach (var p in new[] { a, b, c }) Until(() => Active(p).SetEquals(left), "four members");
        Assert.Equal(a.Node.CurrentTag, c.Node.CurrentTag);
        foreach (var p in new[] { b, c })
            foreach (var id in new[] { lost.Id, made.Id }) GetsNothing(p, id, key, itsOwn);
    }

    // ---------------------------------------------------------------- what somebody with a removed device can try

    [Fact]
    public void ARemovedDevice_GetsNothing_AndKeepsNobodyOut()
    {
        var (a, lost, c) = (Peer("Mac"), Peer("Lost"), Peer("Phone"));
        Group(a, lost, c);
        var (key, itsOwn, phone) = (a.Node.GroupKey, IdentityOf(lost), RecordOf(c, a)!);
        lost.Node.Stop();
        GoOffline(c, a);
        a.Node.RemoveMember(lost.Id);
        Until(() => a.Node.Snapshot().Waiting.SetEquals([c.Id]), "the phone is waited for");
        // More often than a member gets the key in an hour.
        for (var i = 0; i < 2; i++)
        {
            GetsNothing(a, lost.Id, key, itsOwn);
            GetsNothing(a, Ids.New(), key, itsOwn);
            // As the phone it can show nothing, or that it is another one. It can also say that it has the identity of the phone, a later record of it, or a newer key.
            GetsNothing(a, c.Id, key, null);
            GetsNothing(a, c.Id, key, itsOwn);
            GetsNothing(a, c.Id, key, itsOwn, device: r => r with { Key = phone.Key });
            GetsNothing(a, c.Id, key, itsOwn, device: r => r with { AddedAt = Wire.MaxTime, UpdatedAt = Wire.MaxTime });
            foreach (var newer in new[] { "ffffffffffffffff", "0000000000000000", a.Node.CurrentTag }) GetsNothing(a, c.Id, key, itsOwn, newer);
        }
        Assert.Equal(phone, RecordOf(c, a));
        Assert.Equal(new HashSet<string> { a.Id, c.Id }, Active(a));
        // The real one is let in all the same.
        c.Node.SetPaused(false);
        c.Node.Connect("127.0.0.1", a.Port);
        Until(() => AreConnected(a, c), "the phone is back", 20);
        Assert.Equal(a.Node.CurrentTag, c.Node.CurrentTag);
    }

    /// <summary>It tells a member that has not heard of its removal that it was added again, long after today, that another member is somebody else now, and that there is one more.</summary>
    [Fact]
    public void ARemovedDevice_DoesNotComeBackThroughAMember()
    {
        var (a, lost, c, d) = (Peer("Mac"), Peer("Lost"), Peer("Phone"), Peer("Windows"));
        Group(a, lost, c, d);
        var (key, itsOwn, windows) = (a.Node.GroupKey, IdentityOf(lost), RecordOf(d, a)!);
        var (other, made) = (Keep(new KeyPair()), MadeUp(itsOwn));
        lost.Node.Stop();
        GoOffline(d, a, c);
        GoOffline(a, c);
        a.Node.RemoveMember(lost.Id);
        var tomorrow = Clock.NowMs() + Wire.DayMs;
        using (var liar = Call(c, lost.Id, key, itsOwn))
        {
            liar.Send(WireJson.Members([
                RecordOf(lost, c)! with { AddedAt = Wire.MaxTime - 1, UpdatedAt = Wire.MaxTime - 1 }, windows with { AddedAt = tomorrow, UpdatedAt = tomorrow, Key = Public(other) }, made]));
            liar.Sync();
            Assert.Equal((Wire.MaxTime - 1, Public(other)), (RecordOf(lost, c)!.UpdatedAt, RecordOf(d, c)!.Key));
            // It stays connected while the phone gets the new key, also as the others.
            using var asWindows = Call(c, d.Id, key, other, tomorrow);
            using var asMadeUp = Call(c, made.Id, key, itsOwn, 5);
            Meet(a, c);
            foreach (var session in new[] { liar, asWindows, asMadeUp }) Assert.DoesNotContain(session.Rest(), IsKey);
        }
        Assert.Equal(a.Node.CurrentTag, c.Node.CurrentTag);
        foreach (var p in new[] { a, c })
        {
            Assert.Equal(new HashSet<string> { a.Id, c.Id, d.Id }, Active(p));
            Assert.True(RecordOf(lost, p)!.Removed);
            Assert.Null(RecordOf(made.Id, p));
            Assert.Equal(windows.Key, RecordOf(d, p)!.Key);
            Assert.Equal([d.Id], p.Node.Snapshot().Waiting);
            foreach (var (id, shown) in new[] { (lost.Id, itsOwn), (made.Id, itsOwn), (d.Id, itsOwn), (d.Id, other) }) GetsNothing(p, id, key, shown);
        }
        // The real one is let in, also by the phone.
        Meet(c, d);
        Assert.Equal(new HashSet<string> { a.Id, c.Id, d.Id }, Active(d));
    }

    /// <summary>It is still a member and connects as another one, which is away: nobody knows yet that it was lost. After its removal that must not be the way back.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhoSpokeForAnotherMemberBefore_DoesNotComeBackAsThatOne(bool staysConnected)
    {
        var (a, lost, b, c) = (Peer("Mac"), Peer("Lost"), Peer("Windows"), Peer("Phone"));
        // The phone was paired with the PC. The Mac has only seen it.
        Group(b, a, c, lost);
        Meet(a, b, c);
        var (key, other, right) = (a.Node.GroupKey, Keep(new KeyPair()), RecordOf(c, a)!.Key);
        GoOffline(c, a, b);
        var asPhone = Call(a, c.Id, key, other);
        Assert.Equal(Public(other), RecordOf(c, a)!.Key);
        if (!staysConnected) asPhone.Dispose();
        // The others do not hear of it.
        Assert.Equal(right, RecordOf(c, b)!.Key);
        a.Node.RemoveMember(lost.Id);
        Until(() => a.Node.GroupKey != key && b.Node.CurrentTag == a.Node.CurrentTag, "another key");
        if (staysConnected) Assert.DoesNotContain(asPhone.Rest(), IsKey);
        asPhone.Dispose();
        foreach (var p in new[] { a, b })
            foreach (var newer in new[] { null, "ffffffffffffffff" }) GetsNothing(p, c.Id, key, other, newer);
        // The PC knows better, and then the Mac does, too.
        Meet(b, c);
        Meet(a, b, c);
        Assert.Equal(right, RecordOf(c, a)!.Key);
    }

    /// <summary>While it was still a member, it said that another one has its identity. That one has shown the right one here.</summary>
    [Fact]
    public void AnIdentityThatAMemberHasShown_IsNotChangedByARecord()
    {
        var (a, lost, c) = (Peer("Mac"), Peer("Lost"), Peer("Phone"));
        Group(a, lost, c);
        var (key, itsOwn, phone) = (a.Node.GroupKey, IdentityOf(lost), RecordOf(c, a)!);
        GoOffline(c, a);
        lost.Node.Stop();
        using (var liar = Call(a, lost.Id, key, itsOwn))
        {
            var later = Clock.NowMs() + 3_600_000;
            liar.Send(WireJson.Members([phone with { Name = "Renamed", AddedAt = later, UpdatedAt = later, Key = Public(itsOwn) }]));
            liar.Sync();
        }
        Assert.Equal(("Renamed", phone.Key), (RecordOf(c, a)!.Name, RecordOf(c, a)!.Key));
        Remove(a, lost.Id);
        GetsNothing(a, c.Id, key, itsOwn);
        Meet(a, c);
    }

    /// <summary>The user removes it while it is also connected as somebody else, with the version of a device that cannot show who it is.</summary>
    [Fact]
    public void ANewKey_DoesNotGoToAConnectedImpostor()
    {
        var (a, lost, c) = (Peer("Mac"), Peer("Lost"), Peer("Phone"));
        Group(a, lost, c);
        var (key, itsOwn, phone) = (a.Node.GroupKey, IdentityOf(lost), RecordOf(c, a)!);
        GoOffline(c, a);
        using var silent = new ScriptedMember(a, features: true, c.Id, "1.8.0", key, added: phone.AddedAt);
        silent.Next("inv");
        a.Node.RemoveMember(lost.Id);
        Assert.DoesNotContain(silent.Rest(), IsKey);
        GetsNothing(a, c.Id, key, itsOwn);
        Meet(a, c);
        Assert.Equal(a.Node.CurrentTag, c.Node.CurrentTag);
    }

    /// <summary>It gives a member that has not heard of its removal a key or a group that it made, with a device in the list that does not exist. It can also say that it is the Mac, paired
    /// again. That is over when the member meets the real one, whichever tag is the greater one.</summary>
    [Theory]
    [InlineData("rekey", false)]
    [InlineData("rekey", true)]
    [InlineData("group_merge", false)]
    [InlineData("group_merge", true)]
    public void AKeyThatARemovedDeviceMade_DoesNotLast(string type, bool asTheMac)
    {
        foreach (var greater in new[] { true, false })
        {
            var (a, lost, c) = (Peer("Mac"), Peer("Lost"), Peer("Phone"));
            Group(a, lost, c);
            var (key, itsOwn, group, mac) = (a.Node.GroupKey, IdentityOf(lost), a.Node.GroupId, RecordOf(a, a)!.Key);
            lost.Node.Stop();
            GoOffline(a, c);
            Remove(a, lost.Id);
            byte[] planted;
            do planted = NcCrypto.Random(32);
            while (string.CompareOrdinal(NcCrypto.GroupTag(planted), a.Node.CurrentTag) > 0 != greater);
            var (giver, tomorrow, made) = (asTheMac ? a.Id : lost.Id, Clock.NowMs() + Wire.DayMs, MadeUp(itsOwn));
            MemberRecord AsGiver(MemberRecord r) => r.Id == giver ? r with { AddedAt = tomorrow, UpdatedAt = tomorrow, Key = Public(itsOwn) } : r;
            List<MemberRecord> everybody = [.. c.Node.Snapshot().Members.Select(AsGiver), made];
            using (var liar = Call(c, giver, key, itsOwn, device: AsGiver))
            {
                liar.Send(WireJson.NewKey(type, NcCrypto.GroupTag(key), type == "rekey" ? group : Ids.New(), planted, everybody));
                Until(() => c.Node.CurrentTag == NcCrypto.GroupTag(planted), "the phone cannot know better");
            }
            Meet(a, c);
            Assert.Equal((a.Node.CurrentTag, a.Node.GroupId), (c.Node.CurrentTag, c.Node.GroupId));
            Assert.NotEqual(NcCrypto.GroupTag(planted), a.Node.CurrentTag);
            foreach (var at in new[] { a, c })
            {
                Assert.Equal(new HashSet<string> { a.Id, c.Id }, Active(at));
                Assert.Equal(mac, RecordOf(a, at)!.Key);
                foreach (var known in new[] { key, planted })
                    foreach (var id in new[] { lost.Id, made.Id, (at == a ? c : a).Id }) GetsNothing(at, id, known, itsOwn);
            }
            foreach (var p in new[] { a, lost, c }) p.Node.Dispose();
        }
    }

    /// <summary>Lists and keys that somebody else would like this device to take, on a session with its key and on one with which it waits for another.</summary>
    [Fact]
    public void AListThatIsNone_ChangesNothing()
    {
        var a = Peer("Mac");
        using var identity = new KeyPair();
        using var peer = Call(a, Ids.New(), a.Node.GroupKey, identity);
        var (tag, group, me, it) = (a.Node.CurrentTag, a.Node.GroupId, RecordOf(a, a)!, RecordOf(peer.Id, a)!);
        MemberRecord Other() => new(Ids.New(), "x", "cli", null, null, 1, 1, false);
        var twice = Other();
        void Try(ScriptedMember session)
        {
            foreach (var type in new[] { "rekey", "group_merge" })
            {
                var to = type == "rekey" ? group : Ids.New();
                void Give(byte[] key, string previous, string id, params MemberRecord[] members) => session.Send(WireJson.NewKey(type, previous, id, key, members));
                Give(NcCrypto.Random(32), tag, to, it, Other());
                Give(NcCrypto.Random(32), tag, to, me with { Removed = true }, it);
                Give(NcCrypto.Random(32), tag, to, me, Other());
                Give(NcCrypto.Random(32), tag, to, me, it with { Removed = true });
                Give(NcCrypto.Random(32), tag, to, me, it with { Key = me.Key });
                Give(NcCrypto.Random(32), tag, to, me with { UpdatedAt = 0 }, it);
                Give(NcCrypto.Random(32), tag, to, me, it, twice, twice);
                Give(NcCrypto.Random(32), tag, to, [me, it, .. Enumerable.Range(0, Wire.MaxMembers).Select(_ => Other())]);
                Give(NcCrypto.Random(31), tag, to, me, it);
                Give(NcCrypto.Random(32), "0123456789abcdef", to, me, it);
                Give(NcCrypto.Random(32), tag, "../state", me, it);
                // A key of this group is no merge, and one of another group is.
                Give(NcCrypto.Random(32), tag, type == "rekey" ? Ids.New() : group, me, it);
            }
            session.Sync();
            Assert.Equal((tag, group), (a.Node.CurrentTag, a.Node.GroupId));
        }
        Try(peer);
        Assert.Contains(peer.Id, a.Node.Snapshot().Online);
        peer.Dispose();
        Until(() => a.Node.Snapshot().Online.Count == 0, "gone");
        // One that has another key does not count as connected, and has not forever to give it.
        using var waited = new ScriptedMember(a, features: true, peer.Id, "1.9.0", identity: identity, newer: "00000000000000ff");
        waited.Next("welcome");
        Try(waited);
        waited.Send(WireJson.Members([it with { Name = "Renamed", UpdatedAt = it.UpdatedAt + 5 }]));
        waited.Sync();
        Assert.Empty(a.Node.Snapshot().Online);
        Assert.NotEqual("Renamed", RecordOf(peer.Id, a)!.Name);
        Assert.DoesNotContain(waited.Rest(), IsKey);
        Assert.Equal(tag, a.Node.CurrentTag);
    }

    /// <summary>A member has another key as well and has shown who it is. Before it sends that key, this device hears that it was removed.</summary>
    [Fact]
    public void AMemberThatIsRemovedMeanwhile_HandsOverNothing()
    {
        var (a, lost, c, d) = (Peer("Mac"), Peer("Lost"), Peer("Phone"), Peer("Windows"));
        Group(a, lost, c, d);
        var (key, me, phone) = (a.Node.GroupKey, RecordOf(a, a)!, RecordOf(c, a)!);
        GoOffline(c, a);
        GoOffline(d, a);
        a.Node.RemoveMember(lost.Id);
        Until(() => a.Node.Snapshot().Waiting.SetEquals([c.Id, d.Id]), "both are waited for");
        var tag = a.Node.CurrentTag;
        using var late = new ScriptedMember(a, features: true, c.Id, "1.9.0", key, IdentityOf(c), newer: "ffffffffffffffff");
        late.Next("welcome");
        using (var other = new ScriptedMember(a, features: true, app: "1.8.0"))
        {
            other.Send(WireJson.Members([phone with { Removed = true, UpdatedAt = Clock.NowMs() }]));
            other.Sync();
        }
        late.Send(WireJson.NewKey("rekey", NcCrypto.GroupTag(key), a.Node.GroupId, NcCrypto.Random(32), [me, phone]));
        late.Sync();
        Assert.Equal(tag, a.Node.CurrentTag);
        Assert.DoesNotContain(c.Id, a.Node.Snapshot().Waiting);
    }

    // ---------------------------------------------------------------- what is known of a device

    /// <summary>A record from the future would win on every device for ever. One with a time that can be right may come from somebody who has added the device again, but that is no way back to
    /// the key.</summary>
    [Fact]
    public void ARecordThatBringsARemovedDeviceBack_IsNoReasonToGiveItTheKey()
    {
        var (a, lost, c) = (Peer("Mac"), Peer("Lost"), Peer("Phone"));
        Group(a, lost, c);
        var (key, itsOwn) = (a.Node.GroupKey, IdentityOf(lost));
        lost.Node.Stop();
        GoOffline(c, a);
        Remove(a, lost.Id);
        // A member from before 1.9 that has the new key can still have such a record.
        using (var older = new ScriptedMember(a, features: true, app: "1.8.0"))
        {
            older.Next("inv");
            var again = RecordOf(lost, a)! with { Removed = false };
            foreach (var time in new[] { Clock.NowMs() + 3 * Wire.DayMs, Wire.MaxTime })
            {
                older.Send(WireJson.Members([again with { AddedAt = time, UpdatedAt = time }]));
                var answer = Assert.Single(WireJson.ReadMembers(older.Next("members"), "members"));
                Assert.Equal((lost.Id, true, Math.Min(time + 1, Wire.MaxTime)), (answer.Id, answer.Removed, answer.UpdatedAt));
                Assert.True(RecordOf(lost, a)!.Removed);
            }
        }

        var (b, gone, e) = (Peer("Another Mac"), Peer("Gone"), Peer("Another phone"));
        Group(b, gone, e);
        (key, itsOwn) = (b.Node.GroupKey, IdentityOf(gone));
        gone.Node.Stop();
        GoOffline(e, b);
        Remove(b, gone.Id);
        using (var older = new ScriptedMember(b, features: true, app: "1.8.0"))
        {
            var soon = Clock.NowMs() + 60_000;
            older.Send(WireJson.Members([RecordOf(gone, b)! with { Removed = false, AddedAt = soon, UpdatedAt = soon }]));
            older.Sync();
        }
        Assert.False(RecordOf(gone, b)!.Removed);
        Assert.Equal([e.Id], b.Node.Snapshot().Waiting);
        GetsNothing(b, gone.Id, key, itsOwn);
        // Nor does a member that is handed the key now hand it on to that device.
        Meet(b, e);
        Assert.True(RecordOf(gone, e)!.Removed);
        GetsNothing(e, gone.Id, key, itsOwn);
        Until(() => RecordOf(gone, b)!.Removed, "it is out everywhere");
    }

    [Fact]
    public void AnIdentity_StaysUnlessTheDeviceWasPairedAgain()
    {
        MemberRecord Record(string? key, long added = 10) => new("id", "x", "cli", null, null, added, 20, false, Key: key);
        Assert.Equal("a", Record("b").KnownAs(Record("a")).Key);
        Assert.Equal("b", Record("b", 11).KnownAs(Record("a")).Key);
        Assert.Equal("a", Record(null, 11).KnownAs(Record("a")).Key);
        Assert.Equal("b", Record("b", 9).KnownAs(Record(null)).Key);
        Assert.Equal("b", Record("b").KnownAs(null).Key);

        // Only a point of the curve is one, and every device writes it in the same way.
        using var pair = new KeyPair();
        var (id, key) = (Ids.New(), B64u.Encode(pair.PublicX963));
        var beside = pair.PublicX963;
        beside[^1] ^= 1;
        foreach (var (written, read) in new[] { ($"\"{key}\"", key), ($"\"{key}==\"", key), ("5", null), ("null", null), ("\"\"", null), ("\"AAAA\"", null), ($"\"{B64u.Encode(beside)}\"", null),
                     ($"\"{B64u.Encode(pair.PublicX963[..64])}\"", null), ($"\"{B64u.Encode(new byte[65])}\"", null) })
        {
            using var doc = JsonDocument.Parse($$"""{"id":"{{id}}","updatedAt":1,"key":{{written}}}""");
            Assert.Equal(read, WireJson.ReadMember(doc.RootElement)!.Key);
        }

        var (a, b, c) = (Peer("Mac"), Peer("Phone"), Peer("Windows"));
        Group(a, b, c);
        var (own, known) = (RecordOf(a, a)!.Key, RecordOf(c, a)!);
        using (var peer = new ScriptedMember(a, features: true, app: "1.8.0"))
        {
            // An older version leaves it out of what it passes on, and one that was missing is taken from an older record as well.
            peer.Send(WireJson.Members([known with { Key = null, Name = "Renamed", UpdatedAt = known.UpdatedAt + 1 }]));
            peer.Sync();
            Assert.Equal(("Renamed", known.Key), (RecordOf(c, a)!.Name, RecordOf(c, a)!.Key));
        }
        GoOffline(b, a, c);
        GoOffline(c, a, b);
        a.ChangeState(state => state.Replace($",\"key\":\"{known.Key}\"", ""));
        Assert.Null(RecordOf(c, a)!.Key);
        using (var peer = new ScriptedMember(a, features: true, app: "1.9.0"))
        using (var other = new ScriptedMember(a, features: true, app: "1.9.0"))
        {
            other.Next("inv");
            peer.Send(WireJson.Members([known with { UpdatedAt = 1 }]));
            peer.Sync();
            Assert.Equal(("Renamed", known.Key), (RecordOf(c, a)!.Name, RecordOf(c, a)!.Key));
            Assert.Contains(other.Sync(), m => WireJson.Str(m, "t") == "members" && WireJson.ReadMembers(m, "members").Any(r => r.Id == c.Id && r.Key == known.Key));
        }
        // A device keeps its own, whatever group it is in.
        Assert.Equal(own, RecordOf(a, a)!.Key);
        a.Node.LeaveGroup();
        Until(() => Active(a).Count == 1, "left");
        Assert.Equal(own, RecordOf(a, a)!.Key);
    }

    /// <summary>The others know another identity of a device than the one it has. It sets that right, but not all the time.</summary>
    [Fact]
    public void ADevice_CorrectsWhatIsSaidAboutItsIdentity()
    {
        var clock = new FakeClock();
        var a = Peer("Mac", clock);
        using var peer = Call(a, Ids.New(), a.Node.GroupKey, null);
        var (own, other) = (RecordOf(a, a)!, Public(Keep(new KeyPair())));
        var told = own with { AddedAt = clock.Now + 5000, UpdatedAt = clock.Now + 7000, Key = other };
        List<MemberRecord> Say(MemberRecord record)
        {
            peer.Send(WireJson.Members([record]));
            return peer.Sync().Where(m => WireJson.Str(m, "t") == "members").SelectMany(m => WireJson.ReadMembers(m, "members")).ToList();
        }
        Assert.Empty(Say(own));
        Assert.Empty(Say(told with { Key = null }));
        var answer = Assert.Single(Say(told));
        Assert.Equal((a.Id, own.Key, told.AddedAt + 1, told.UpdatedAt + 1), (answer.Id, answer.Key, answer.AddedAt, answer.UpdatedAt));
        Assert.Empty(Say(told with { AddedAt = clock.Now + 9000 }));
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Single(Say(told));
    }

    /// <summary>A device has another identity than it had. Whoever it shows that to knows it, and nobody hears it from somebody else. For a while it is no reason to give it a key, because another
    /// one could have shown the same.</summary>
    [Fact]
    public void AnIdentityThatChanged_CountsAfterAWhile()
    {
        var clock = new FakeClock();
        var (a, b, d) = (Peer("Mac", clock), Peer("Phone", clock), Peer("Windows", clock));
        Group(a, b, d);
        void ChangeIdentity()
        {
            b.Node.Dispose();
            b.Secrets.Delete("identity");
            b.Restart();
        }
        void Rotate()
        {
            var tag = a.Node.CurrentTag;
            using (var other = Call(a, Ids.New(), a.Node.GroupKey, null)) a.Node.RemoveMember(other.Id);
            Until(() => a.Node.CurrentTag != tag && d.Node.CurrentTag == a.Node.CurrentTag, "another key");
        }
        var before = RecordOf(b, d)!.Key;
        ChangeIdentity();
        var own = RecordOf(b, b)!.Key;
        Assert.NotEqual(before, own);
        Meet(a, b);
        Assert.Equal((own, before), (RecordOf(b, a)!.Key, RecordOf(b, d)!.Key));
        Meet(a, b, d);
        Assert.Equal(own, RecordOf(b, d)!.Key);
        clock.Advance(TimeSpan.FromDays(31));
        GoOffline(b, a, d);
        Meet(a, b, d);
        Rotate();
        Until(() => b.Node.CurrentTag == a.Node.CurrentTag, "it counts by now");
        Meet(a, b, d);

        ChangeIdentity();
        Meet(a, b, d);
        var (old, shown) = (a.Node.GroupKey, IdentityOf(b));
        Rotate();
        Until(() => a.Node.Snapshot().Repair.GetValueOrDefault(b.Id) == "rekey", "it has to be paired again");
        GetsNothing(a, b.Id, old, shown);
        b.Node.LeaveGroup();
        Until(() => Active(b).Count == 1, "left");
        Pair(a, b);
        Rotate();
        Until(() => b.Node.CurrentTag == a.Node.CurrentTag, "nothing is more certain than a pairing");
    }

    [Fact]
    public void OldKeys_AreNotKeptForEver()
    {
        var clock = new FakeClock();
        var (a, c) = (Peer("Mac", clock), Peer("Phone", clock));
        Group(a, c);
        GoOffline(c, a);
        var ghosts = Enumerable.Range(0, 20).Select(i => new MemberRecord(Ids.New(), "Ghost " + i, "cli", null, null, 1, 1, false)).ToList();
        using (var peer = new ScriptedMember(a, features: true))
        {
            peer.Send(WireJson.Members(ghosts));
            peer.Sync();
        }
        foreach (var ghost in ghosts) a.Node.RemoveMember(ghost.Id);
        Until(() => a.Node.Snapshot().Members.Count(m => m.Removed) == ghosts.Count, "removed");
        Assert.Equal(OldKey.Limit, a.Node.OldKeyList.Count);
        int Stored() => Directory.GetFiles(Path.Combine(a.Dir, "secrets")).Count(f => Path.GetFileName(f).StartsWith("old-key-", StringComparison.Ordinal));
        Assert.Equal(OldKey.Limit, Stored());
        clock.Advance(TimeSpan.FromDays(364));
        Thread.Sleep(1200);
        Assert.Equal(OldKey.Limit, a.Node.OldKeyList.Count);
        clock.Advance(TimeSpan.FromDays(2));
        Until(() => a.Node.OldKeyList.Count == 0, "a year later");
        Assert.Equal(0, Stored());
        Assert.Equal("rekey", a.Node.Snapshot().Repair[c.Id]);
    }

    /// <summary>Nearclip was ended before it had stored the new key. It must not go on with the one that the removed device knows, also not when nobody else is left. The others may have the
    /// new one already.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnInterruptedChange_IsFinishedAtTheNextStart(bool withOthers)
    {
        var (a, lost, c, d) = (Peer("Mac"), Peer("Lost"), Peer("Phone"), Peer("Windows"));
        Group(a, withOthers ? [lost, c, d] : [lost]);
        var (key, group, itsOwn) = (a.Node.GroupKey, a.Node.GroupId, IdentityOf(lost));
        if (withOthers) GoOffline(c, a);
        a.Node.RemoveMember(lost.Id);
        Until(() => a.Node.GroupKey != key && (!withOthers || d.Node.CurrentTag == a.Node.CurrentTag), "changed");
        a.Node.Dispose();
        a.Secrets.Save(key, "group-key-" + group);
        a.Restart();
        Assert.NotEqual(NcCrypto.GroupTag(key), a.Node.CurrentTag);
        Assert.Equal(a.Node.GroupKey, a.Secrets.Load("group-key-" + group));
        GetsNothing(a, lost.Id, key, itsOwn);
        GetsNothing(a, Ids.New(), key, itsOwn);
        if (!withOthers) return;
        Meet(a, c, d);
        Assert.Single(new[] { a, c, d }.Select(p => p.Node.CurrentTag).Distinct());
        Assert.All([a, c, d], p => Assert.Equal(new HashSet<string> { a.Id, c.Id, d.Id }, Active(p)));
    }

    /// <summary>Somebody is added while a connection is being made: this side has said who the members are, and has not heard the other one yet.</summary>
    [Fact]
    public void WhoIsJustConnecting_HearsOfANewMember()
    {
        var a = Peer("Mac");
        using var other = new ScriptedMember(a, features: true);
        other.Sync();
        var added = new MemberRecord(Ids.New(), "New", "cli", null, "1.9.0", 5, 5, false);
        using var late = new ScriptedMember(a, features: true, device: me =>
        {
            Thread.Sleep(500); // The welcome of the Mac is out by now.
            other.Send(WireJson.Members([added]));
            Until(() => RecordOf(added.Id, a) is not null, "it knows the new one");
            return me;
        });
        Assert.DoesNotContain(WireJson.ReadMembers(late.Next("welcome"), "members"), m => m.Id == added.Id);
        Assert.Equal([added.Id], WireJson.ReadMembers(late.Next("members"), "members").Select(m => m.Id));
        using var usual = new ScriptedMember(a, features: true);
        Assert.DoesNotContain(usual.Sync(), m => WireJson.Str(m, "t") == "members");
    }

    /// <summary>1.8 kept the keys of groups that it had left in another way, and nobody had an identity.</summary>
    [Fact]
    public void AMemberThatWaitsSinceAnOlderVersion_StillFollows()
    {
        var (x, a, b, y) = (Peer("Windows"), Peer("A"), Peer("B"), Peer("Phone"));
        Group(x, a);
        Group(b, y);
        var (old, key, members) = (b.Node.GroupId, b.Node.GroupKey, Active(b));
        GoOffline(y, b);
        MergeTests.Merge(a, b);
        Until(() => b.Node.Snapshot().Waiting.SetEquals([y.Id]), "merged");
        var tag = b.Node.OldKeyList.Single().Tag;
        string Names(IEnumerable<string> ids) => string.Join(",", ids.Select(id => $"\"{id}\""));
        b.Secrets.Save(key, "group-key-" + old);
        b.Secrets.Delete("old-key-" + tag);
        b.Secrets.Delete("identity");
        b.ChangeState(state => "{\"previous\":[{\"id\":\"" + old + "\",\"mergedAt\":" + Clock.NowMs() + ",\"members\":[" + Names(members) + "],\"waiting\":[" + Names([y.Id]) + "]}]," +
            Regex.Replace(WithoutIdentities(state)[1..], "\"oldKeys\":\\[.*?\\}\\]", "\"oldKeys\":[]"));
        Assert.Equal([y.Id], b.Node.Snapshot().Waiting);
        Assert.Null(b.Secrets.Load("group-key-" + old));
        Assert.NotNull(b.Secrets.Load("old-key-" + tag));
        Meet(b, y);
        Until(() => Active(y).SetEquals([x.Id, a.Id, b.Id, y.Id]), "it followed");
        Assert.Empty(b.Node.Snapshot().Waiting);
    }
}
