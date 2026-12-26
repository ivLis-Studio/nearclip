using System.Text;
using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>What a device of the group can send although nobody should, and what another version can leave on the disk. It must not crash,
/// block or fill this device, and nothing that is stored may be lost by it.</summary>
public sealed class HostileTests : IDisposable
{
    readonly List<TestPeer> _peers = [];

    TestPeer Peer(string name)
    {
        var p = new TestPeer(name, app: "1.7.0");
        _peers.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _peers) p.Dispose();
    }

    static StoredClip? Find(TestPeer p, string id) => p.Node.Snapshot().History.FirstOrDefault(c => c.Id == id);

    /// <summary>The deletions this member heard of until now, with their times.</summary>
    static Dictionary<string, long> Deleted(ScriptedMember member) => member.Sync().Where(m => WireJson.Str(m, "t") == "del")
        .SelectMany(m => WireJson.ReadIdTs(m, "items")).ToDictionary(d => d.Id, d => d.Ts);

    static (ScriptedMember, ScriptedMember) Two(TestPeer p)
    {
        var (one, other) = (new ScriptedMember(p, features: true, app: "1.7.0"), new ScriptedMember(p, features: true, app: "1.7.0"));
        one.Next("inv");
        other.Next("inv");
        return (one, other);
    }

    // ---------------------------------------------------------------- deletions (PROTOCOL.md §6.3)

    [Fact]
    public void Deletions_AreChecked_AndOnlyTheNewestAreRemembered()
    {
        var a = Peer("Deletions");
        var (peer, other) = Two(a);
        using var _ = peer;
        using var __ = other;
        var id = Ids.New();
        foreach (var item in new[] { "5", "null", "{}", """{"id":"../state","ts":5}""", """{"id":"","ts":5}""", $$"""{"id":"{{id}}"}""", $$"""{"id":"{{id}}","ts":0}""",
                     $$"""{"id":"{{id}}","ts":9007199254740992}""", $$"""{"id":"{{id}}","ts":9223372036854775807}""", $$"""{"id":"{{id}}","ts":1.5}""", $$"""{"id":"{{id}}","ts":"5"}""" })
            peer.Send($$"""{"t":"del","items":[{{item}}]}""");
        peer.Sync();
        Assert.Empty(Deleted(other));
        Assert.False(a.Node.IsTombstoned(id));
        // One from the future would never expire, so it counts from now.
        peer.Send(WireJson.Delete([new IdTs(id, Wire.MaxTime)]));
        peer.Sync();
        Assert.InRange(Deleted(other)[id], Clock.NowMs() - 60_000, Clock.NowMs());

        // Far more than anybody deletes. What this device forgets right away does not go on, or it would travel in circles for ever.
        var now = Clock.NowMs() - 10_000;
        var many = Enumerable.Range(0, Wire.MaxTombstones + 5000).Select(n => new IdTs(Ids.New(), now - n)).ToList();
        peer.Send(WireJson.Delete(many.AsEnumerable().Reverse()));
        peer.Sync();
        var heard = Deleted(other);
        Assert.Equal(Wire.MaxTombstones - 1, heard.Count);
        Assert.True(heard.ContainsKey(many[0].Id) && !heard.ContainsKey(many[^1].Id) && a.Node.IsTombstoned(many[0].Id) && !a.Node.IsTombstoned(many[^1].Id));
        peer.Send(WireJson.Delete([many[^1]]));
        peer.Sync();
        Assert.Empty(Deleted(other));
        // Unless it takes something away here.
        var text = a.Node.SendText("deleted by a device with a slow clock")!;
        peer.Send(WireJson.Delete([new IdTs(text.Id, 5)]));
        peer.Sync();
        Assert.Null(Find(a, text.Id));
        Assert.Equal([text.Id], Deleted(other).Keys);
        using var late = new ScriptedMember(a, features: true, app: "1.7.0");
        Assert.Equal(Wire.MaxTombstones, WireJson.Arr(late.Next("inv"), "dels").Count());
    }

    // ---------------------------------------------------------------- members (§1.1) and clips (§6.1)

    [Fact]
    public void Members_AreCutToWhatTheyCanBe()
    {
        var a = Peer("Members");
        var (peer, other) = Two(a);
        using var _ = peer;
        using var __ = other;
        MemberRecord Record(string id, string name, long updated) => new(id, name, "cli", name, "1.7.0", updated, updated, false);
        MemberRecord? Known(string id) => a.Node.Snapshot().Members.FirstOrDefault(m => m.Id == id);
        var ghost = Ids.New();
        peer.Send(WireJson.Members([Record("../state", "x", 5), Record(ghost, "never", 0), Record(ghost, "end of time", long.MaxValue), Record(ghost, "before time", long.MinValue)]));
        peer.Sync();
        Assert.Equal(3, a.Node.Snapshot().Members.Count);
        peer.Send(WireJson.Members([Record(ghost, new string('N', 1_000_000), 5)]));
        peer.Sync();
        Assert.Equal((256, 256), (Known(ghost)!.Name.Length, Known(ghost)!.Model!.Length));
        a.Node.RemoveMember(ghost);
        Until(() => Known(ghost)!.Removed, "removed");
        // That gave the group a new key, so everybody comes again.
        using var again = new ScriptedMember(a, features: true, peer.Id, "1.7.0");
        again.Next("inv");
        again.Send(WireJson.Members(Enumerable.Range(0, 3000).Select(_ => Record(Ids.New(), "Ghost", 5))));
        again.Sync();
        Assert.Equal(Wire.MaxMembers, a.Node.Snapshot().Members.Count);
    }

    [Fact]
    public void Clips_AreCutToWhatTheyCanBe()
    {
        var a = Peer("Clips");
        var (peer, other) = Two(a);
        using var _ = peer;
        using var __ = other;
        var many = Enumerable.Range(0, 2000).Select(_ => Ids.New()).ToArray();
        var picture = NcCrypto.Random(100);
        var image = new Clip(Ids.New(), long.MinValue, peer.Id, "image", Text: new string('x', 1_000_000), Mime: new string('m', 1000), Size: 100, Sha: Hex.Encode(NcCrypto.Sha256(picture)));
        peer.Send(WireJson.ClipMessage(image, false, 0));
        peer.SendBlob(image.Id, picture);
        peer.Send(WireJson.ClipMessage(new Clip(Ids.New(), 0, peer.Id, "text", Text: "for thousands", HistoryFor: many), false, 0));
        peer.Send(WireJson.ClipMessage(new Clip(Ids.New(), 0, peer.Id, "text", Text: "for thousands", Recipients: [a.Id, .. many]), false, 0));
        // Without an age it is the time of the clip that counts, whatever that is.
        foreach (var ts in new[] { long.MinValue, -1, long.MaxValue })
            peer.Send($$"""{"t":"clip","live":false,"pin":{"pinned":true,"ts":5},"clip":{"id":"{{Ids.New()}}","ts":{{ts}},"src":"{{peer.Id}}","kind":"text","text":"{{ts}}"} }""");
        peer.Sync();
        var history = a.Node.Snapshot().History;
        Assert.Equal((null, null), history.Single(c => c.Id == image.Id).Clip is var kept ? (kept.Text, kept.Mime) : default);
        Assert.Equal(4, history.Count);
        Assert.All(history, c => Assert.InRange(c.OrderingTs, 0, Clock.NowMs()));
        using var late = new ScriptedMember(a, features: true, app: "1.7.0");
        Assert.All(WireJson.Arr(late.Next("inv"), "clips"), e => Assert.InRange(WireJson.Long(e, "ageMs")!.Value, 0, Clock.NowMs()));
    }

    /// <summary>The network can be faster than the disk. What this device has no time for yet stays where it came from.</summary>
    [Fact]
    public async Task WhatCannotBeStoredYet_WaitsOnTheNetwork()
    {
        var a = Peer("Slow");
        using var peer = new ScriptedMember(a, features: true, app: "1.7.0");
        peer.Next("inv");
        var busy = new TaskCompletionSource();
        a.Node.Q.Post(busy.Task.Wait);
        var (clip, piece) = (Ids.New(), new byte[Wire.ChunkSize]);
        var sending = Task.Run(() => { for (byte i = 0; i < 100; i++) peer.SendChunk(clip, i, piece); }, TestContext.Current.CancellationToken);
        await Task.Delay(1500, TestContext.Current.CancellationToken);
        var isThrough = sending.IsCompleted;
        busy.SetResult();
        Assert.False(isThrough);
        await sending.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        peer.Sync();
    }

    /// <summary>The rest of an attempt that was refused here is no part of the next one. Versions before 1.7 can send it after the new clip message.</summary>
    [Fact]
    public void TheRestOfARefusedPicture_IsLeftOut()
    {
        var a = Peer("Refused");
        using var peer = new ScriptedMember(a, features: true, app: "1.7.0");
        peer.Next("inv");
        var picture = NcCrypto.Random(250);
        var image = new Clip(Ids.New(), Clock.NowMs(), peer.Id, "image", Mime: "image/png", Size: picture.Length, Sha: Hex.Encode(NcCrypto.Sha256(picture)));
        void Send(int part) => peer.SendChunk(image.Id, (byte)part, picture[(part * 100)..Math.Min(picture.Length, (part + 1) * 100)]);
        a.Node.SetPolicy(peer.Id, new SyncPolicy(Images: false));
        peer.Send(WireJson.ClipMessage(image, false, 0));
        Send(0);
        peer.Sync();
        a.Node.SetPolicy(peer.Id, new SyncPolicy());
        peer.Send(WireJson.ClipMessage(image, false, 0));
        foreach (var part in new[] { 1, 2, 0, 1, 2 }) Send(part);
        peer.Sync();
        Assert.Equal(picture, a.Node.ReadBlob(Assert.Single(a.Node.Snapshot().History).Id));
    }

    /// <summary>A Mac before 1.7 answers the first 500 ids of a message. An inventory lists up to 700 (§6.2, §12.4).</summary>
    [Fact]
    public void WhatIsMissing_IsAskedForInPieces()
    {
        var a = Peer("Pieces");
        using var peer = new ScriptedMember(a, features: true, app: "1.7.0");
        peer.Next("inv");
        var ids = Enumerable.Range(0, 700).Select(_ => Ids.New()).ToList();
        peer.Send($$"""{"t":"inv","dels":[],"clips":[{{string.Join(",", ids.Select(id => $$"""{"id":"{{id}}","ts":1,"ageMs":5}"""))}}]}""");
        var asked = peer.Sync().Where(m => WireJson.Str(m, "t") == "want").Select(m => WireJson.Arr(m, "ids").Select(id => id.GetString()!).ToList()).ToList();
        Assert.Equal([500, 200], asked.Select(part => part.Count));
        Assert.Equal(ids, asked.SelectMany(part => part));
    }

    [Fact]
    public void TheClipsAPeerStillGets_ComeOnce()
    {
        var backlog = new ClipBacklog();
        foreach (var id in new[] { "a", "b", "a", "c", "b" }) backlog.Add(id);
        Assert.Equal(("a", "b"), (backlog.Next(), backlog.Next()));
        backlog.Add("a");
        Assert.Equal(("c", "a", null), (backlog.Next(), backlog.Next(), backlog.Next()));
    }

    /// <summary>Text that .NET cannot read is as if it was not there. The session goes on.</summary>
    [Fact]
    public void TextThatIsNone_IsLeftOut()
    {
        var a = Peer("Text");
        using var peer = new ScriptedMember(a, features: true, app: "1.7.0");
        peer.Next("inv");
        var id = Ids.New();
        foreach (var message in new[]
                 {
                     """{"\ud800":1,"t":"status"}""", $$"""{"t":"clip","clip":{"id":"{{id}}","ts":5,"src":"{{peer.Id}}","kind":"text","text":"\udc00"} }""",
                     """{"t":"want","ids":["\ud800"]}""", $$"""{"t":"rules","items":[{"device":"{{peer.Id}}","ts":5,"kinds":["\ud800","link"]}]}""",
                     $$"""{"t":"clip","ageMs":0,"clip":{"id":"{{Ids.New()}}","ts":5,"src":"{{peer.Id}}","kind":"text","text":"good","app":"\ud800","historyFor":["\ud800"]} }""",
                 })
            peer.Send(message);
        peer.Send([.. "{\"t\":\"members\",\"members\":[{\"id\":\""u8, 0xFF, .. "\"}]}"u8]);
        peer.Sync();
        Assert.Equal("good", a.Node.Snapshot().History.Single().Clip.Text);
        Assert.Equal(new DeviceRule([RuleKind.Link]), a.Node.RuleFor(peer.Id));
    }

    /// <summary>A code is nothing else, a snippet is never sensitive, and what cannot be pinned is in no folder (§12.4, §14.3).</summary>
    [Fact]
    public void AClipThatSaysItIsTwoThings_IsOne()
    {
        var a = Peer("Both");
        using var peer = new ScriptedMember(a, features: true, app: "1.7.0");
        peer.Next("inv");
        string Send(string more)
        {
            var id = Ids.New();
            peer.Send($$"""{"t":"clip","ageMs":0,"pin":{"pinned":true,"ts":5},"folder":{"name":"Work","ts":5},"clip":{"id":"{{id}}","ts":{{Clock.NowMs()}},"src":"{{peer.Id}}","kind":"text","text":"1234","sensitive":"card"{{more}}} }""");
            return id;
        }
        var (snippet, code, card) = (Send(",\"snippet\":true"), Send(",\"snippet\":true,\"otp\":true"), Send(""));
        peer.Send($$"""{"t":"folder","items":[{"id":"{{card}}","name":"Home","ts":6}]}""");
        peer.Sync();
        (bool Snippet, bool Sensitive, bool Code, bool Pinned, string Folder) Look(string id) =>
            Find(a, id) is { } sc ? (sc.Clip.IsSnippet, sc.Clip.IsSensitive, sc.Clip.IsCode, sc.Pinned, sc.Folder) : default;
        Assert.Equal((true, false, false, true, "Work"), Look(snippet));
        Assert.Equal((false, false, true, false, ""), Look(code));
        Assert.Equal((false, true, false, false, ""), Look(card));
    }

    /// <summary>An age is cut to 30 days (§6.1), so what is older looks as if it had just reached them. It does not come back that way.</summary>
    [Fact]
    public void WhatIsOlderThanTheRetention_IsNotKeptAgain()
    {
        var a = Peer("Old");
        using var peer = new ScriptedMember(a, features: true, app: "1.7.0");
        peer.Next("inv");
        void Send(string text, long age) =>
            peer.Send($$"""{"t":"clip","ageMs":{{age}},"clip":{"id":"{{Ids.New()}}","ts":5,"src":"{{peer.Id}}","kind":"text","text":"{{text}}"} }""");
        for (var i = 0; i < 50; i++) Send("old " + i, long.MaxValue);
        Send("young", 29 * Wire.DayMs);
        peer.Sync();
        Assert.Equal("young", Assert.Single(a.Node.Snapshot().History).Clip.Text);
    }

    // ---------------------------------------------------------------- what is on the disk

    /// <summary>After a later version was here, this one still finds its group. One name it does not know must not cost the whole state.</summary>
    [Fact]
    public void AKindOfALaterVersion_DoesNotCostTheGroup()
    {
        var (a, b) = (Peer("A"), Peer("B"));
        Pair(a, b);
        a.Node.SetRule(b.Id, new DeviceRule([RuleKind.Link], new RuleTimes([1], 0, 60)));
        var (id, group) = (a.Id, a.Node.GroupId);
        a.Node.SetFolderRule(new FolderRule(Ids.New(), "Work", [ItemKind.Link]));
        var later = Ids.New();
        a.ChangeState(state => state.Replace("\"Link\"", "\"Video\",\"Link\"").Replace("\"link\"", "\"video\",\"link\"")
            .Replace("\"folderRules\":{", $"\"folderRules\":{{\"{later}\":{{\"id\":\"{later}\",\"ts\":5,\"at\":5,\"folder\":\"Later\",\"sizes\":[\"large\"]}},"));
        Assert.Equal((id, group, 2), (a.Id, a.Node.GroupId, a.Node.Snapshot().Members.Count));
        Assert.Equal(new DeviceRule([RuleKind.Link], new RuleTimes([1], 0, 60)), a.Node.RuleFor(b.Id));
        Assert.Equal([ItemKind.Link], Assert.Single(a.Node.FolderRules).Kinds);
    }

    /// <summary>1.6 stored any time another device sent. A member that was changed at the end of time could not be removed any more.</summary>
    [Fact]
    public void TimesFromAnOlderVersion_DoNotStayForEver()
    {
        var (a, b) = (Peer("A"), Peer("B"));
        Pair(a, b);
        var updated = a.Node.Snapshot().Members.Single(m => m.Id == b.Id).UpdatedAt;
        var gone = Ids.New();
        b.Node.Dispose();
        a.ChangeState(state =>
        {
            Assert.Contains("\"updatedAt\":" + updated, state);
            return "{\"tombstones\":{\"" + gone + "\":" + long.MaxValue + "}," + state.Replace("\"updatedAt\":" + updated, "\"updatedAt\":" + long.MaxValue)[1..];
        });
        Assert.True(a.Node.IsTombstoned(gone));
        a.Node.RemoveMember(b.Id);
        Until(() => a.Node.Snapshot().Members.Single(m => m.Id == b.Id) is { Removed: true, UpdatedAt: > 0 and <= Wire.MaxTime }, "removed");
        a.Node.SetRetention(30, 30);
        using var peer = new ScriptedMember(a, features: true, app: "1.7.0");
        Assert.InRange(WireJson.ReadIdTs(peer.Next("inv"), "dels").Single(d => d.Id == gone).Ts, 1, Clock.NowMs());
    }

    /// <summary>A virus scanner has the file open while Nearclip starts. A new state in its place would cost the group and the history.</summary>
    [Fact]
    public void AStateThatIsInUse_IsWaitedFor_AndNeverReplaced()
    {
        var a = Peer("Busy");
        var (id, text) = (a.Id, a.Node.SendText("still here")!);
        a.Node.Dispose();
        var path = Path.Combine(a.Dir, "state.json");
        using (var scanner = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(a.Restart);
            // On a thread of its own: the pool can be busy with other tests for longer than Nearclip waits.
            new Thread(() => { Thread.Sleep(300); scanner.Dispose(); }) { IsBackground = true }.Start();
            a.Restart();
        }
        Assert.Equal(id, a.Id);
        Assert.NotNull(Find(a, text.Id));
    }
}

[Collection(nameof(Alone))]
public sealed class HostileMemoryTests
{
    /// <summary>Anything can be announced: only what comes takes memory, and not for many pictures at a time.</summary>
    [Fact]
    public void AnnouncedPictures_TakeNoMemory()
    {
        using var a = new TestPeer("Pictures", app: "1.7.0");
        using var peer = new ScriptedMember(a, features: true, app: "1.7.0");
        peer.Next("inv");
        var before = GC.GetTotalMemory(true);
        Clip Picture(long size, string? sha = null) => new(Ids.New(), Clock.NowMs(), peer.Id, "image", Mime: "image/png", Size: size, Sha: sha ?? new string('0', 64));
        var first = NcCrypto.Random(200);
        var small = Enumerable.Range(0, 10).Select(_ => Picture(200, Hex.Encode(NcCrypto.Sha256(first)))).ToList();
        foreach (var clip in small.Concat(Enumerable.Range(0, 3000).Select(_ => Picture(Wire.MaxImage)))) peer.Send(WireJson.ClipMessage(clip, false, 0));
        peer.Sync();
        Assert.InRange(GC.GetTotalMemory(true) - before, long.MinValue, 32_000_000);
        // Ten are begun at once. The two that waited longest are given up, the others arrive.
        foreach (var clip in small) peer.SendChunk(clip.Id, 0, first[..100]);
        foreach (var clip in small) peer.SendChunk(clip.Id, 1, first[100..]);
        peer.Sync();
        Assert.Equal(small.Skip(2).Select(c => c.Id).Order(), a.Node.Snapshot().History.Select(c => c.Id).Order());
    }
}
