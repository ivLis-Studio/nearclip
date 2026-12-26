using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>PROTOCOL.md §16.3: devices compare all of their history, day by day, and get what they lack.</summary>
public sealed class DaysTests : IDisposable
{
    readonly List<TestPeer> _peers = [];

    TestPeer Peer(string name, FakeClock? clock = null, bool keepsAll = true)
    {
        var p = new TestPeer(name, clock: clock, app: "1.9.0", keepsAll: keepsAll);
        _peers.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _peers) p.Dispose();
    }

    static string Digest(TestPeer p) => HistoryDigest.Of(p.Node.Snapshot().History.Select(c => (c.Id, c.Clip.Ts))).All;

    static void HaveTheSame(params TestPeer[] peers) => Until(() => peers.Select(Digest).Distinct().Count() == 1, "the same history", 60);

    static void GoOffline(TestPeer p, TestPeer from)
    {
        p.Node.SetPaused(true);
        Until(() => !from.Node.Snapshot().Online.Contains(p.Id), p.Name + " is offline");
    }

    static void ComeBack(TestPeer p, TestPeer to)
    {
        p.Node.SetPaused(false);
        p.Node.Connect("127.0.0.1", to.Port);
        Until(() => p.Node.Snapshot().Online.Contains(to.Id) && to.Node.Snapshot().Online.Contains(p.Id), p.Name + " is back");
    }

    /// <summary>Both have looked at what the other one has.</summary>
    static void Settle(TestPeer a, TestPeer b)
    {
        // What is copied now goes out after everything that was asked for before.
        foreach (var (from, to) in new[] { (a, b), (b, a) })
        {
            var mark = from.Node.SendText("settled " + Ids.New())!;
            Until(() => to.Node.Has(mark.Id), "settled");
        }
        Until(() => !a.Node.IsComparing(b.Id) && !b.Node.IsComparing(a.Id), "compared");
    }

    // ---------------------------------------------------------------- between devices

    [Fact]
    public void ANewDevice_GetsAllOfIt_AndPassesItOn()
    {
        var (a, b, c) = (Peer("Mac"), Peer("Phone"), Peer("Windows"));
        a.Node.Fill(3000, 400);
        var picture = a.Node.SendImage(NcCrypto.Random(50_000), "image/png")!;
        var old = a.Node.Snapshot().History[2500];
        a.Node.SetPinned(old.Id, true);
        a.Node.SetFolder([old.Id], "Work");
        Until(() => a.Find(old.Id) is { Pinned: true, Folder: "Work" }, "pinned");
        Pair(a, b);
        var done = b.Wait<NodeEvent.HistoryProgress>("done", e => e.Done, 60);
        Assert.Equal((a.Id, done.Total), (done.Peer, done.Received));
        Assert.InRange(done.Received, 2700, 3001);
        HaveTheSame(a, b);
        var there = b.Find(old.Id)!;
        Assert.Equal((old.Clip.Text, old.Clip.Ts, true, "Work"), (there.Clip.Text, there.Clip.Ts, there.Pinned, there.Folder));
        // It keeps its place, however old it is.
        Assert.InRange(there.OrderingTs - old.OrderingTs, -5000, 5000);
        Assert.NotNull(b.Node.ReadBlob(picture.Id));
        // The app hears of many at a time, sees how far it is, and takes nothing for new.
        Assert.DoesNotContain(b.All<NodeEvent.ClipAdded>(), e => e.Live || e.Apply);
        Assert.InRange(b.All<NodeEvent.ClipAdded>().Count, 1, 210);
        var reports = b.All<NodeEvent.HistoryAdded>();
        Assert.InRange(reports.Count, 1, 100);
        Assert.Equal(done.Received, reports.Sum(r => r.Clips.Count));
        var progress = b.All<NodeEvent.HistoryProgress>().Select(e => e.Received).ToList();
        Assert.Equal(progress.Order(), progress);

        // Nothing is left to do, also after a restart.
        b.Restart();
        ComeBack(b, a);
        Settle(a, b);
        Assert.False(b.Saw<NodeEvent.HistoryAdded>() || b.Saw<NodeEvent.HistoryProgress>());
        // The third one gets it from the phone. What it has goes to the phone and from there to the first one, which it never meets.
        GoOffline(a, b);
        Pair(b, c);
        HaveTheSame(b, c);
        GoOffline(c, b);
        ComeBack(a, b);
        c.Node.Fill(300, 90);
        ComeBack(c, b);
        HaveTheSame(a, b, c);
        Assert.InRange(a.Node.Snapshot().History.Count, 3300, 3310);
    }

    [Fact]
    public void AfterALongTime_BothGetWhatTheyMissed_AndWhatWasDeleted()
    {
        var clock = new FakeClock();
        var (a, b) = (Peer("Mac", clock), Peer("Phone", clock));
        Pair(a, b);
        var (gone, stays, other) = (a.Node.SendText("deleted while the phone was away")!, a.Node.SendText("stays")!, b.Node.SendText("deleted on the phone")!);
        Until(() => b.Node.Has(stays.Id) && a.Node.Has(other.Id), "both have them");
        GoOffline(b, a);
        clock.Advance(TimeSpan.FromDays(1));
        a.Node.Delete([gone.Id]);
        b.Node.Delete([other.Id]);
        for (var i = 0; i < 40; i++)
        {
            clock.Advance(TimeSpan.FromDays(2));
            (i % 2 == 0 ? a : b).Node.SendText("day " + 2 * i);
        }
        // The deletions are older than those that an inventory lists, and most of the clips older than a week.
        ComeBack(b, a);
        HaveTheSame(a, b);
        Assert.Equal(41, a.Node.Snapshot().History.Count);
        Assert.Equal(a.Node.Snapshot().History.Select(c => c.Id), b.Node.Snapshot().History.Select(c => c.Id));
        foreach (var p in new[] { a, b }) Assert.Equal((false, false, true), (p.Node.Has(gone.Id), p.Node.Has(other.Id), p.Node.Has(stays.Id)));
    }

    /// <summary>One clears the history while the other one is away and has pinned something. That stays pinned there (§12.2). The two never have the same then, and still know that they
    /// are done.</summary>
    [Fact]
    public void AClear_LeavesWhatWasPinnedMeanwhile()
    {
        var clock = new FakeClock();
        var (a, b) = (Peer("Mac", clock), Peer("Phone", clock));
        Pair(a, b);
        var (note, plain) = (a.Node.SendText("pinned on the phone")!, a.Node.SendText("plain")!);
        Until(() => b.Node.Has(plain.Id), "both have them");
        GoOffline(b, a);
        clock.Advance(TimeSpan.FromSeconds(1));
        b.Node.SetPinned(note.Id, true);
        clock.Advance(TimeSpan.FromDays(1));
        var between = b.Node.SendText("copied before the clear")!;
        clock.Advance(TimeSpan.FromDays(1));
        a.Node.ClearHistory();
        Until(() => a.Node.Snapshot().History.Count == 0, "cleared");
        clock.Advance(TimeSpan.FromDays(1));
        var later = b.Node.SendText("copied after the clear")!;
        clock.Advance(TimeSpan.FromDays(60));
        ComeBack(b, a);
        Until(() => !b.Node.Has(plain.Id) && !b.Node.Has(between.Id), "cleared there as well");
        Until(() => a.Node.Has(later.Id), "what is newer");
        Settle(a, b);
        Assert.True(b.Find(note.Id) is { Pinned: true });
        Assert.False(a.Node.Has(note.Id));
        Assert.NotEqual(Digest(a), Digest(b));
        // Nothing is compared again as long as nothing changes.
        for (var i = 0; i < 2; i++)
        {
            GoOffline(b, a);
            foreach (var p in new[] { a, b }) p.Mark();
            ComeBack(b, a);
            Settle(a, b);
            foreach (var p in new[] { a, b }) Assert.False(p.Saw<NodeEvent.HistoryProgress>() || p.Saw<NodeEvent.HistoryAdded>());
            Assert.True(b.Find(note.Id) is { Pinned: true });
        }
    }

    [Fact]
    public void ADeviceThatJoinedWithoutTheHistory_CanGetItLater()
    {
        var (a, b, c) = (Peer("Mac"), Peer("Phone"), Peer("Windows"));
        a.Node.Fill(600, 60);
        Pair(a, c);
        HaveTheSame(a, c);
        b.Node.Join(a.Node.CreateTicket().Invite, includeHistory: false);
        b.Wait<NodeEvent.PeerUp>("joined", e => e.Member.Id == a.Id);
        Settle(a, b);
        Assert.Equal(2, b.Node.Snapshot().History.Count);
        Assert.NotNull(b.Node.Snapshot().Members.Single(m => m.Id == b.Id).HistoryToken);
        b.Mark();
        Assert.True(b.Node.GetWholeHistory());
        Assert.True(b.Wait<NodeEvent.HistoryProgress>("done", e => e.Done, 30).Received >= 600);
        HaveTheSame(a, b);
        Until(() => c.Node.Snapshot().Members.Single(m => m.Id == b.Id).HistoryToken is null, "the others know");
        b.Restart();
        Assert.Null(b.Node.Snapshot().Members.Single(m => m.Id == b.Id).HistoryToken);
        // When it is asked for again, the app hears at once that this is all.
        ComeBack(b, a);
        Settle(a, b);
        b.Mark();
        Assert.True(b.Node.GetWholeHistory());
        Assert.Equal(0, b.Wait<NodeEvent.HistoryProgress>("done again", e => e.Done).Received);
        // Of two devices the second one has begun when the first one is done.
        ComeBack(b, c);
        Settle(b, c);
        b.Mark();
        Assert.True(b.Node.GetWholeHistory());
        var first = b.Wait<NodeEvent.HistoryProgress>("the first one", e => e.Done).Peer;
        b.Wait<NodeEvent.HistoryProgress>("the second one", e => e.Done && e.Peer != first);
        var reports = b.All<NodeEvent.HistoryProgress>();
        Assert.True(reports.FindIndex(e => e.Peer != first) < reports.FindIndex(e => e.Done));

        // Without a device that has it nothing changes.
        var alone = Peer("Alone");
        alone.Node.Join(a.Node.CreateTicket().Invite, includeHistory: false);
        alone.Wait<NodeEvent.PeerUp>("joined", e => e.Member.Id == a.Id);
        GoOffline(alone, a);
        Assert.False(alone.Node.GetWholeHistory());
        Assert.NotNull(alone.Node.Snapshot().Members.Single(m => m.Id == alone.Id).HistoryToken);
    }

    /// <summary>Both sides count the same: only what the other one may have.</summary>
    [Fact]
    public void WhatADeviceDoesNotGet_IsNotCounted()
    {
        var clock = new FakeClock();
        var (a, b, c) = (Peer("Mac", clock), Peer("Phone", clock), Peer("Windows", clock));
        Pair(a, b);
        Pair(a, c);
        a.Node.SetRule(b.Id, new DeviceRule([RuleKind.Link]));
        Until(() => b.Node.RuleFor(b.Id) is not null, "the rule");
        var (secret, text, link) = (a.Node.SendText("only for Windows", recipient: c.Id)!, a.Node.SendText("no link")!, a.Node.SendText("https://example.com/a")!);
        Until(() => b.Node.Has(link.Id) && c.Node.Has(secret.Id), "everybody has theirs");
        GoOffline(b, a);
        clock.Advance(TimeSpan.FromDays(20));
        b.Mark();
        ComeBack(b, a);
        var after = a.Node.SendText("https://example.com/b")!;
        Until(() => b.Node.Has(after.Id) && !b.Node.IsComparing(a.Id), "settled");
        Assert.False(b.Node.Has(secret.Id) || b.Node.Has(text.Id));
        Assert.False(b.Saw<NodeEvent.ClipsDeleted>() || b.Saw<NodeEvent.HistoryProgress>());
    }

    [Fact]
    public void AFullHistory_DoesNotAskForWhatWouldNotStay()
    {
        var (a, b, c) = (Peer("Mac"), Peer("Phone"), Peer("Tablet"));
        b.Node.SetRetention(0, 0, maxTexts: 100);
        a.Node.Fill(400, 40);
        var pinned = a.Node.Snapshot().History[390];
        a.Node.SetPinned(pinned.Id, true);
        Until(() => a.Find(pinned.Id)!.Pinned, "pinned");
        Pair(a, b);
        Settle(a, b);
        var history = b.Node.Snapshot().History;
        // Pinned items come all the same.
        Assert.Equal((100, 1), (history.Count(x => !x.Pinned), history.Count(x => x.Pinned)));
        var newest = a.Node.Snapshot().History.Where(x => !x.Pinned).Take(95).Select(x => x.Id).ToHashSet();
        Assert.Subset(history.Select(x => x.Id).ToHashSet(), newest);
        Assert.InRange(b.All<NodeEvent.HistoryAdded>().Sum(e => e.Clips.Count), 0, 200);
        // With a shorter retention only the days within it count.
        c.Node.SetRetention(7, 1);
        Pair(a, c);
        Settle(a, c);
        Assert.InRange(c.Node.Snapshot().History.Count(x => !x.Pinned), 68, 76);
    }

    [Fact]
    public void AnInterruptedHistory_GoesOnTheNextTime()
    {
        var (a, b) = (Peer("Mac"), Peer("Phone"));
        a.Node.Fill(6000, 900);
        Pair(a, b);
        Until(() => b.Node.Snapshot().History.Count > 1200, "some of it", 30);
        a.Node.SetPaused(true);
        var some = b.Wait<NodeEvent.HistoryProgress>("interrupted", e => e.Done);
        Until(() => a.Node.Snapshot().Online.Count == 0 && b.Node.Snapshot().Online.Count == 0, "apart");
        Assert.InRange(b.Node.Snapshot().History.Count, 1200, 5999);
        b.Mark();
        ComeBack(a, b);
        HaveTheSame(a, b);
        Assert.InRange(b.Wait<NodeEvent.HistoryProgress>("done", e => e.Done).Received, 1, 6000 - some.Received);
    }

    /// <summary>10,000 texts, some with formats and some long, and pictures.</summary>
    [Fact]
    public void TenThousand_ComeInAMoment()
    {
        var (a, b) = (Peer("Mac"), Peer("Phone"));
        a.Node.Fill(9_900, 1000);
        for (var i = 0; i < 50; i++) a.Node.SendText($"formatted {i}", html: "<b>" + new string('x', 100_000) + "</b>");
        for (var i = 0; i < 10; i++) a.Node.SendText($"{i}" + new string('y', 1_000_000));
        for (var i = 0; i < 50; i++) a.Node.SendImage(NcCrypto.Random(20_000), "image/png");
        var clock = Stopwatch.StartNew();
        Pair(a, b);
        HaveTheSame(a, b);
        TestContext.Current.SendDiagnosticMessage("10,000 items came over in {0} ms", clock.ElapsedMilliseconds);
        Assert.InRange(clock.ElapsedMilliseconds, 0, 30_000);
    }

    // ---------------------------------------------------------------- what goes over the wire

    static InvEntry Entry(Clip c, long age = 0) => new(c.Id, c.Ts, age, Image: c.IsImage ? true : null);

    static List<string> Wanted(JsonElement want) => WireJson.Arr(want, "ids").Select(x => x.GetString()!).ToList();

    static (Clip, byte[]) Picture(ScriptedMember of, int size)
    {
        var data = NcCrypto.Random(size);
        return (new Clip(Ids.New(), Clock.NowMs(), of.Id, "image", Mime: "image/png", Size: size, Sha: Hex.Encode(SHA256.HashData(data))), data);
    }

    static bool Asks(JsonElement message) => WireJson.Str(message, "t") is "want" or "want_days";

    [Fact]
    public void WhatIsOnItsWay_IsNotRequestedAgain()
    {
        var a = Peer("PC");
        const string all = "1111111111111111";
        var id = Ids.New();
        using (var peer = new ScriptedMember(a, features: true, id, "1.9.0"))
        {
            peer.Next("inv");
            var (picture, data) = Picture(peer, 3000);
            peer.Send(WireJson.Inventory([Entry(picture)], [], all: all));
            var want = peer.Next("want");
            Assert.Equal([picture.Id], Wanted(want));
            // It was requested and has not come, and then the first part of it is here.
            foreach (var begun in new[] { false, true })
            {
                if (begun)
                {
                    peer.Send(WireJson.ClipMessage(picture, false, 0));
                    peer.SendChunk(picture.Id, 0, data[..1000]);
                }
                peer.Send(WireJson.Inventory([Entry(picture)], [], all: begun ? "3333333333333333" : "2222222222222222"));
                peer.Next("want_days");
                var day = HistoryDigest.DayOf(picture.Ts);
                peer.Send(WireJson.Days([new DayDigest(day, 1, begun ? "b" : "a")]));
                Assert.Equal([day], WireJson.Arr(peer.Next("want_days"), "list").Select(d => d.GetInt64()));
                peer.Send(WireJson.Day(day, [Entry(picture)], last: true));
                Assert.DoesNotContain(peer.Sync(), Asks);
            }
            peer.SendChunk(picture.Id, 1, data[1000..2000]);
            peer.SendChunk(picture.Id, 2, data[2000..]);
            peer.Send(WireJson.Wanted(WireJson.Long(want, "mark")!.Value));
            Assert.Equal(1, peer.Sync().Count(Asks));
            Assert.Equal(data, a.Node.ReadBlob(picture.Id));
            // That was for the first inventory. Now this one is done with, too.
            peer.Send(WireJson.Days([]));
            peer.Send(WireJson.Inventory([Entry(picture)], [], all: all));
            Assert.DoesNotContain(peer.Sync(), Asks);
        }
        Until(() => a.Node.Snapshot().Online.Count == 0, "gone");
        // What was finished with is remembered, unless the session ends in the middle of something.
        using (var peer = new ScriptedMember(a, features: true, id, "1.9.0"))
        {
            peer.Send(WireJson.Inventory([], [], all: all));
            Assert.DoesNotContain(peer.Sync(), Asks);
            var (picture, data) = Picture(peer, 3000);
            peer.Send(WireJson.Inventory([Entry(picture)], [], all: all));
            peer.Next("want");
            peer.Send(WireJson.ClipMessage(picture, false, 0));
            peer.SendChunk(picture.Id, 0, data[..1000]);
            peer.Sync();
        }
        Until(() => a.Node.Snapshot().Online.Count == 0, "cut off");
        using var again = new ScriptedMember(a, features: true, id, "1.9.0");
        again.Send(WireJson.Inventory([], [], all: all));
        Assert.Null(WireJson.Prop(again.Next("want_days"), "list"));
    }

    [Fact]
    public void Days_AreAnsweredWithWhatThePeerMayHave()
    {
        var a = Peer("PC");
        a.Node.Fill(2600, 1);
        var secret = a.Node.SendText("4111 1111 1111 1111", detectSensitive: true)!;
        var history = a.Node.Snapshot().History;
        using var peer = new ScriptedMember(a, features: true, app: "1.9.0");
        var inv = peer.Next("inv");
        Assert.Equal(HistoryDigest.Of(history.Select(c => (c.Id, c.Clip.Ts))).All, WireJson.Str(inv, "all"));
        peer.Send(WireJson.WantDays());
        var days = WireJson.Arr(peer.Next("days"), "items").Select(d => (Day: WireJson.Long(d, "d")!.Value, Count: WireJson.Long(d, "n")!.Value)).ToList();
        Assert.Equal(history.Count, days.Sum(d => d.Count));
        Assert.Equal(days.OrderByDescending(d => d.Day), days);
        // Days that are not there have nothing in them.
        peer.Send(WireJson.WantDays([.. days.Select(d => d.Day), 1]));
        var parts = peer.Sync().Where(m => WireJson.Str(m, "t") == "day").ToList();
        foreach (var (day, count) in days.Append((1, 0)))
        {
            var part = parts.Where(m => WireJson.Long(m, "d") == day).ToList();
            Assert.Equal(count, part.Sum(m => WireJson.Arr(m, "clips").Count()));
            Assert.Equal(Enumerable.Repeat(false, part.Count - 1).Append(true), part.Select(m => WireJson.Bool(m, "last") == true));
            Assert.All(part, m => Assert.InRange(WireJson.Arr(m, "clips").Count(), 0, Wire.MaxDayEntries));
        }
        // The answer to a mark comes after the last clip.
        var some = history.Skip(1000).Take(300).Select(c => c.Id).ToList();
        peer.Send(WireJson.Want(some, mark: 7));
        var answers = peer.Sync().Where(m => WireJson.Str(m, "t") is "clip" or "wanted").ToList();
        Assert.Equal((301, 7L), (answers.Count, WireJson.Long(answers[^1], "mark")));
        Assert.Equal(some, answers.SkipLast(1).Select(m => WireJson.Str(WireJson.Prop(m, "clip")!.Value, "id")));
        Assert.True(a.Node.Has(secret.Id));

        // What was deleted is told, unless it was a clear.
        var (deleted, cleared) = (history[^1], history[^2]);
        a.Node.Delete([deleted.Id]);
        a.Node.SetPinned(history[^3].Id, true);
        a.Node.ClearHistory();
        Until(() => a.Node.Snapshot().History.Count == 1, "cleared");
        peer.Sync();
        peer.Send(WireJson.Inventory([], [], all: "1111111111111111"));
        peer.Next("want_days");
        var then = HistoryDigest.DayOf(deleted.Clip.Ts);
        peer.Send(WireJson.Days([new DayDigest(then, 2, "x")]));
        peer.Next("want_days");
        peer.Send(WireJson.Day(then, [Entry(deleted.Clip, Wire.DayMs), Entry(cleared.Clip, Wire.DayMs)], last: true));
        var told = peer.Sync();
        Assert.Equal([deleted.Id], told.Where(m => WireJson.Str(m, "t") == "del").SelectMany(m => WireJson.ReadIdTs(m, "items")).Select(d => d.Id));
        Assert.DoesNotContain(told, Asks);
    }

    /// <summary>A version before 1.9 knows nothing of it. It takes no age above 30 days, and from it none counts.</summary>
    [Fact]
    public void AnOlderVersion_HearsNothingOfIt()
    {
        var clock = new FakeClock();
        var a = Peer("PC", clock);
        var old = a.Node.SendText("pinned long ago")!;
        a.Node.SetPinned(old.Id, true);
        clock.Advance(TimeSpan.FromDays(100));
        using (var peer = new ScriptedMember(a, features: true, app: "1.8.0"))
        {
            var inv = peer.Next("inv");
            Assert.Null(WireJson.Prop(inv, "all"));
            peer.Send(WireJson.Want([old.Id], mark: 3));
            peer.Send(WireJson.WantDays());
            peer.Send(WireJson.Inventory([], [], all: "1111111111111111"));
            var answers = peer.Sync();
            Assert.Equal(Wire.MaxAgeMs, WireJson.Long(answers.Single(m => WireJson.Str(m, "t") == "clip"), "ageMs"));
            Assert.DoesNotContain(answers, m => WireJson.Str(m, "t") is "days" or "wanted" or "want_days");
            peer.Send(WireJson.ClipMessage(new Clip(Ids.New(), 5, peer.Id, "text", Text: "from the older one"), false, 90 * Wire.DayMs));
            peer.Sync();
        }
        using (var peer = new ScriptedMember(a, features: true, app: "1.9.0"))
        {
            peer.Next("inv");
            peer.Send(WireJson.Want([old.Id], mark: 3));
            Assert.InRange(WireJson.Long(peer.Next("clip"), "ageMs")!.Value, 100 * Wire.DayMs, 101 * Wire.DayMs);
            peer.Next("wanted");
            peer.Send(WireJson.ClipMessage(new Clip(Ids.New(), 5, peer.Id, "text", Text: "from the newer one"), false, 90 * Wire.DayMs));
            peer.Sync();
        }
        long AgeOf(string text) => (clock.Now - a.Node.Snapshot().History.Single(c => c.Clip.Text == text).OrderingTs) / Wire.DayMs;
        Assert.Equal((30, 90), (AgeOf("from the older one"), AgeOf("from the newer one")));
    }

    [Fact]
    public void MessagesNobodyAskedFor_ChangeNothing()
    {
        var a = Peer("PC");
        var kept = a.Node.SendText("kept")!;
        using var peer = new ScriptedMember(a, features: true, app: "1.9.0");
        peer.Next("inv");
        foreach (var message in new[]
                 {
                     """{"t":"days","items":[{"d":1,"n":5,"x":"a"}]}""", $$"""{"t":"day","d":1,"clips":[{"id":"{{kept.Id}}","ts":1}],"last":true}""", """{"t":"wanted","mark":0}""", """{"t":"wanted"}""",
                     """{"t":"want_days","list":[-1,0,9223372036854775807,1.5,"x",null]}""", """{"t":"want_days","list":"x"}""", """{"t":"want_days","list":[]}""", """{"t":"want","ids":[],"mark":-3}""",
                     """{"t":"want","ids":[],"mark":"x"}""", """{"t":"inv","all":7}""",
                 }) peer.Send(message);
        var answers = peer.Sync();
        Assert.DoesNotContain(answers, m => WireJson.Str(m, "t") is "want" or "del" || (Asks(m) && WireJson.Prop(m, "list") is not null));
        Assert.True(a.Node.Has(kept.Id));

        // Days that are none, days that never end, and clips for a lifetime.
        peer.Send(WireJson.Inventory([], [], all: new string('x', 5000)));
        Assert.Null(WireJson.Prop(peer.Next("want_days"), "list"));
        peer.Send("""{"t":"days","items":[5,null,{"d":"1","n":1,"x":"a"},{"d":1},{"d":2,"n":0,"x":"a"},{"d":3,"n":-5,"x":"a"},{"d":-7,"n":1,"x":"a"},{"d":4,"n":1,"x":7},{"d":5,"n":9223372036854775807,"x":"a"},{"d":5,"n":1,"x":"b"}]}""");
        Assert.Equal([5], WireJson.Arr(peer.Next("want_days"), "list").Select(d => d.GetInt64()));
        for (var i = 0; i < 60; i++) peer.Send(WireJson.Day(5, Enumerable.Range(0, 1000).Select(_ => new InvEntry(Ids.New(), 5 * Wire.DayMs, 0)), last: i == 59));
        var wanted = new List<string>();
        JsonElement want;
        do wanted.AddRange(Wanted(want = peer.Next("want")));
        while (WireJson.Prop(want, "mark") is null);
        Assert.Equal(2 * Wire.MaxHistoryTexts, wanted.Count);
        peer.Send(WireJson.Wanted(WireJson.Long(want, "mark")!.Value));
        peer.Sync();
        Assert.False(a.Node.IsComparing(peer.Id));
    }
}
