using System.Text;
using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>PROTOCOL.md §14.1 to §14.5 with real engines on localhost: retention per kind, folders, titles of links and what a device
/// gets, also with devices before 1.7 and with messages nobody should send.</summary>
public sealed class GroupTests : IDisposable
{
    readonly List<TestPeer> _peers = [];

    TestPeer Peer(string name, FakeClock? clock = null, string app = "1.7.0", Func<long, DateTime>? localTime = null)
    {
        var p = new TestPeer(name, clock: clock, app: app, localTime: localTime);
        _peers.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _peers) p.Dispose();
    }

    static StoredClip? Find(TestPeer p, string id) => p.Node.Snapshot().History.FirstOrDefault(c => c.Id == id);

    static List<JsonElement> OfType(IEnumerable<JsonElement> messages, string type) => messages.Where(m => WireJson.Str(m, "t") == type).ToList();

    static List<JsonElement> Items(JsonElement message) => WireJson.Arr(message, "items").ToList();

    static List<string> Wanted(IEnumerable<JsonElement> messages) =>
        OfType(messages, "want").SelectMany(m => WireJson.Arr(m, "ids")).Select(x => x.GetString()!).ToList();

    static StoredClip Pinned(TestPeer p, string text)
    {
        var sc = p.Node.SendText(text)!;
        p.Node.SetPinned(sc.Id, true);
        Until(() => Find(p, sc.Id)?.Pinned == true, "pinned");
        return sc;
    }

    /// <summary>A text or image clip as another device sends it.</summary>
    static byte[] ClipFrom(ScriptedMember member, string id, string text, long ageMs, bool live = false, ClipState? state = null) => WireJson.ClipMessage(
        new Clip(id, Clock.NowMs() - ageMs, member.Id, "text", Text: text), live, ageMs, state?.Pin, state?.Folder);

    // ---------------------------------------------------------------- §14.1

    [Fact]
    public void AppAndReplaces_CountOnlyWhereTheyBelong()
    {
        static Clip Read(string fields)
        {
            using var doc = JsonDocument.Parse($$"""{"id":"0b7f6a0e-1111-4a6b-8c2d-000000000001","ts":1,"src":"11111111-2222-4333-8444-555555555555",{{fields}}}""");
            return WireJson.ReadClip(doc.RootElement)!;
        }
        const string old = "0b7f6a0e-1111-4a6b-8c2d-000000000009";
        Assert.Equal("My App", Read(""" "kind":"text","text":"x","app":" My\n\u202e App " """).App);
        Assert.Equal("Photos", Read(""" "kind":"image","app":"Photos" """).App);
        Assert.Null(Read(""" "kind":"text","text":"x","app":"\u200b" """).App);
        Assert.Null(Read(""" "kind":"text","text":"x","app":5 """).App);
        Assert.Null(Read(""" "kind":"text","text":"482915","otp":true,"app":"Messages" """).App);
        Assert.Null(Read(""" "kind":"text","text":"x","sensitive":"card","app":"Safari" """).App);
        Assert.Null(Read(""" "kind":"text","text":"x","snippet":true,"app":"Nearclip" """).App);
        Assert.Equal(old, Read($$""" "kind":"text","text":"x","snippet":true,"replaces":"{{old.ToUpperInvariant()}}" """).Replaces);
        Assert.Null(Read($$""" "kind":"text","text":"x","replaces":"{{old}}" """).Replaces);
        Assert.Null(Read(""" "kind":"text","text":"x","snippet":true,"replaces":"../x" """).Replaces);
        Assert.Null(Read(""" "kind":"text","text":"x","snippet":true,"replaces":"0b7f6a0e-1111-4a6b-8c2d-000000000001" """).Replaces);
        // A size nobody can draw is none.
        Assert.Equal((null, 1080), (Read(""" "kind":"image","w":99999999999,"h":1080 """).W, Read(""" "kind":"image","w":-5,"h":1080 """).H));
    }

    [Fact]
    public void AnEditedSnippet_NamesTheOldOne_AndStaysInItsFolder()
    {
        var a = Peer("Snippets");
        using var peer = new ScriptedMember(a, features: true);
        peer.Next("inv");
        var first = a.Node.SaveSnippet("one", " Work\n")!;
        Assert.Equal(("Work", first.PinTs), (first.Folder, first.FolderTs));
        var sent = peer.Next("clip");
        Assert.Equal("Work", WireJson.Str(WireJson.Prop(sent, "folder")!.Value, "name"));
        var second = a.Node.EditSnippet(first.Id, "two")!;
        Assert.Equal((first.Id, "Work"), (second.Clip.Replaces, second.Folder));
        // The new one arrives before the old one goes.
        sent = peer.Next("clip");
        Assert.Equal(first.Id, WireJson.Str(WireJson.Prop(sent, "clip")!.Value, "replaces"));
        Assert.Equal(first.Id, WireJson.Str(Items(peer.Next("del")).Single(), "id"));
        Assert.Equal("", a.Node.EditSnippet(second.Id, "three", "")!.Folder);
        Assert.Equal((null, "", 0L), a.Node.SaveSnippet("plain") is { } plain ? (plain.Clip.Replaces, plain.Folder, plain.FolderTs) : default);
    }

    [Fact]
    public void Retention_IsSeparateForImages()
    {
        var clock = new FakeClock(-(long)TimeSpan.FromDays(3).TotalMilliseconds);
        var a = Peer("Retention", clock);
        var text = a.Node.SendText("three days old")!;
        var image = a.Node.SendImage(NcCrypto.Random(500), "image/png")!;
        var pinned = Pinned(a, "pinned");
        clock.Advance(TimeSpan.FromDays(3));
        a.Node.SetRetention(7, 1);
        Until(() => Find(a, image.Id) is null, "the image went");
        Assert.NotNull(Find(a, text.Id));
        a.Node.SetRetention(1, 0);
        Until(() => Find(a, text.Id) is null, "the text went");
        Assert.NotNull(Find(a, pinned.Id));
        Assert.False(a.Node.IsTombstoned(text.Id));
    }

    /// <summary>An entry says that it is an image, so images over their retention are not asked for. Devices before 1.7 do not say so:
    /// what comes in vain then is not asked for again.</summary>
    [Fact]
    public void CatchUp_KeepsToTheRetentionOfEachKind()
    {
        var a = Peer("Catch-up");
        a.Node.SetRetention(1, 7);
        var age = 3 * Wire.DayMs;
        var ids = Enumerable.Range(0, 4).Select(_ => Ids.New()).ToArray();
        var ts = Clock.NowMs() - age;
        InvEntry[] entries = [new(ids[0], ts, age), new(ids[1], ts, age, Image: true), new(ids[2], ts, age, Pinned: true, PinTs: 5), new(ids[3], ts - 5 * Wire.DayMs, age + 5 * Wire.DayMs, Image: true)];
        using (var peer = new ScriptedMember(a, features: true))
        {
            peer.Send(WireJson.Inventory(entries, []));
            Assert.Equal([ids[1], ids[2]], Wanted(peer.Sync()));
        }
        string old;
        using (var older = new ScriptedMember(a, features: true, app: "1.6.0"))
        {
            old = older.Id;
            older.Send(WireJson.Inventory(entries, []));
            Assert.Contains(ids[0], Wanted(older.Sync()));
            older.Send(ClipFrom(older, ids[0], "a text after all", age));
            older.Sync();
            Assert.Null(Find(a, ids[0]));
            Assert.False(a.Node.IsTombstoned(ids[0]));
            Assert.False(a.Saw<NodeEvent.ClipAdded>());
        }
        using (var older = new ScriptedMember(a, features: true, old, "1.6.0"))
        {
            older.Send(WireJson.Inventory(entries, []));
            Assert.DoesNotContain(ids[0], Wanted(older.Sync()));
            // Kept for longer from now on: worth asking again.
            a.Node.SetRetention(30, 30);
            older.Send(WireJson.Inventory(entries, []));
            Assert.Contains(ids[0], Wanted(older.Sync()));
        }
    }

    // ---------------------------------------------------------------- §14.3

    [Fact]
    public void Folders_TheNewerChangeWins_AndATieGoesToTheGreaterName()
    {
        Assert.True(NearclipNode.FolderWins("a", 2, "b", 1));
        Assert.False(NearclipNode.FolderWins("b", 1, "a", 2));
        Assert.True(NearclipNode.FolderWins("b", 5, "a", 5));
        Assert.False(NearclipNode.FolderWins("a", 5, "b", 5));
        Assert.False(NearclipNode.FolderWins("a", 5, "a", 5));
        Assert.True(NearclipNode.FolderWins("a", 5, "", 5));
        // In UTF-8 an emoji comes after U+FF5E. In .NET's strings its first half is smaller.
        Assert.True(NearclipNode.FolderWins("😀", 5, "～", 5));
        Assert.False(NearclipNode.FolderWins("～", 5, "😀", 5));

        // Two devices that moved it at the same moment agree, whoever hears of the other first.
        var a = Peer("Tie");
        var clip = Pinned(a, "address");
        using var peer = new ScriptedMember(a, features: true);
        peer.Next("inv");
        var ts = Clock.NowMs() + 1000;
        foreach (var name in new[] { "Home", "Travel", "Bank" }) peer.Send(WireJson.Folder([(clip.Id, name, ts)]));
        peer.Sync();
        Assert.Equal(("Travel", ts), Find(a, clip.Id) is { } sc ? (sc.Folder, sc.FolderTs) : default);
        // A change made here is newer than the one it replaces, also when the other clock is ahead.
        a.Node.SetFolder([clip.Id], "Bank");
        var item = Items(peer.Next("folder")).Single();
        Assert.Equal(("Bank", ts + 1), (WireJson.Str(item, "name"), WireJson.Long(item, "ts")));
    }

    [Fact]
    public void Folders_FromOtherDevices_AreChecked_AndPassedOn()
    {
        var a = Peer("Careful");
        var clip = Pinned(a, "address");
        var code = a.Node.SendText("482915", otp: true)!;
        var card = a.Node.SendText("4242 4242 4242 4242", detectSensitive: true)!;
        using var peer = new ScriptedMember(a, features: true);
        using var other = new ScriptedMember(a, features: true);
        using var older = new ScriptedMember(a, features: true, app: "1.6.0");
        foreach (var p in new[] { peer, other, older }) p.Next("inv");
        a.Mark();
        foreach (var item in new[]
                 {
                     "5", "null", "[]", "{}", $$"""{"id":"{{clip.Id}}","name":"x"}""", $$"""{"id":"{{clip.Id}}","ts":5}""", $$"""{"id":"{{clip.Id}}","name":5,"ts":5}""",
                     $$"""{"id":"{{clip.Id}}","name":"x","ts":0}""", $$"""{"id":"{{clip.Id}}","name":"x","ts":-5}""", $$"""{"id":"{{clip.Id}}","name":"x","ts":"5"}""",
                     $$"""{"id":"{{clip.Id}}","name":"x","ts":9223372036854775807}""", $$"""{"id":"{{clip.Id}}","name":"x","ts":1e300}""", """{"id":"../x","name":"x","ts":5}""",
                 })
            peer.Send($$"""{"t":"folder","items":[{{item}}]}""");
        peer.Send("""{"t":"folder","items":"x"}""");
        peer.Send(WireJson.Folder([(code.Id, "x", 5), (card.Id, "x", 5)]));
        // 1.6 does not know folders: nothing of it counts, and it hears of none.
        older.Send(WireJson.Folder([(clip.Id, "x", 5)]));
        older.Sync();
        peer.Sync();
        Assert.False(a.Saw<NodeEvent.FoldersChanged>());
        Assert.Equal(("", 0L), Find(a, clip.Id) is { } sc ? (sc.Folder, sc.FolderTs) : default);

        peer.Send(WireJson.Folder([(clip.Id, " Very\u0007 long " + new string('x', 100), 7)]));
        var stored = a.Wait<NodeEvent.FoldersChanged>("folder").Clips.Single().Folder;
        Assert.Equal("Very long " + new string('x', 30), stored);
        Assert.Equal(stored, WireJson.Str(Items(other.Next("folder")).Single(), "name"));
        Assert.Empty(OfType(peer.Sync(), "folder"));
        Assert.Empty(OfType(older.Sync(), "folder"));
        // The same change again is no change.
        a.Mark();
        other.Send(WireJson.Folder([(clip.Id, stored, 7)]));
        other.Sync();
        Assert.False(a.Saw<NodeEvent.FoldersChanged>());

        // Whoever connects later hears of it, and what an unpinned clip had stays with it.
        a.Node.SetPinned(clip.Id, false);
        using (var late = new ScriptedMember(a, features: true))
        {
            var entry = WireJson.Arr(late.Next("inv"), "clips").Single(x => WireJson.Str(x, "id") == clip.Id);
            Assert.Equal((stored, 7L, false), (WireJson.Str(entry, "folder"), WireJson.Long(entry, "folderTs"), WireJson.Bool(entry, "pinned")));
            late.Send(WireJson.Inventory([new InvEntry(clip.Id, clip.Clip.Ts, 0, Folder: "Listed\n", FolderTs: 9)], []));
            Assert.Equal("Listed", a.Wait<NodeEvent.FoldersChanged>("from an inventory").Clips.Single().Folder);
            Assert.Equal("Listed", WireJson.Str(Items(other.Next("folder")).Single(), "name"));
        }
        using (var late = new ScriptedMember(a, features: true, app: "1.6.0"))
            Assert.All(WireJson.Arr(late.Next("inv"), "clips"), x => Assert.Null(WireJson.Prop(x, "folder") ?? WireJson.Prop(x, "folderTs") ?? WireJson.Prop(x, "ttl")));
        a.Restart();
        Assert.Equal(("Listed", 9L), Find(a, clip.Id) is { } kept ? (kept.Folder, kept.FolderTs) : default);
    }

    [Fact]
    public void Folders_ForClipsThatAreNotHereYet_AreRemembered()
    {
        var clock = new FakeClock();
        var a = Peer("Early", clock);
        using var peer = new ScriptedMember(a, features: true);
        peer.Next("inv");
        string first = Ids.New(), second = Ids.New();
        peer.Send(WireJson.Folder([(first, "Older", 10), (second, "Early", 10)]));
        peer.Send(WireJson.Folder([(first, "Newer", 20)]));
        peer.Send(WireJson.Folder([(first, "Oldest", 5)]));
        peer.Send(ClipFrom(peer, first, "one", 0));
        peer.Send(ClipFrom(peer, second, "two", 0, state: new ClipState((true, 3), ("With the clip", 11))));
        peer.Sync();
        Assert.Equal(("Newer", 20L), Find(a, first) is { } one ? (one.Folder, one.FolderTs) : default);
        Assert.Equal(("With the clip", 11L), Find(a, second) is { } two ? (two.Folder, two.FolderTs) : default);
        Assert.Equal(0, a.Node.PendingFolderCount);

        // At most 1,000, the newest ones, for 30 days.
        var ids = Enumerable.Range(0, 1002).Select(_ => Ids.New()).ToList();
        foreach (var part in ids.Chunk(501))
        {
            peer.Send(WireJson.Folder(part.Select(id => (id, "Many", 1L))));
            peer.Sync();
            clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(1000, a.Node.PendingFolderCount);
        peer.Send(ClipFrom(peer, ids[^1], "the last", 0));
        peer.Sync();
        Assert.Equal("Many", Find(a, ids[^1])?.Folder);
        clock.Advance(TimeSpan.FromDays(31));
        Until(() => a.Node.PendingFolderCount == 0, "forgotten");
    }

    [Fact]
    public void Folders_GoOutInPartsOf200_AndOnlyWithTheirClips()
    {
        var a = Peer("Many");
        using var peer = new ScriptedMember(a, features: true);
        using var other = new ScriptedMember(a, features: true);
        peer.Next("inv");
        other.Next("inv");
        var clips = Enumerable.Range(0, 205).Select(i => a.Node.SaveSnippet("snippet " + i)!.Id).ToList();
        var one = a.Node.SendText("for one device", recipient: peer.Id)!;
        a.Node.SetFolder([.. clips, one.Id, one.Id, Ids.New()], "All");
        var parts = OfType([.. OfType(peer.Sync(), "folder"), .. OfType(peer.Sync(), "folder")], "folder");
        Assert.Equal([200, 6], parts.Select(m => Items(m).Count));
        Assert.Equal(205, OfType(other.Sync(), "folder").Sum(m => Items(m).Count));
        // Nothing changes, nothing is sent.
        a.Mark();
        a.Node.SetFolder(clips, " All ");
        Assert.Empty(OfType(peer.Sync(), "folder"));
        Assert.False(a.Saw<NodeEvent.FoldersChanged>());
    }

    // ---------------------------------------------------------------- §14.4

    [Fact]
    public void Titles_BelongToLinks_AndTheFirstOneStays()
    {
        var a = Peer("Titles");
        using var peer = new ScriptedMember(a, features: true);
        peer.Next("inv");
        var link = a.Node.SendText(" https://example.com/a ")!;
        var text = a.Node.SendText("see https://example.com/a")!;
        Assert.False(a.Node.SetTitle(text.Id, "No link"));
        Assert.False(a.Node.SetTitle(link.Id, " \n"));
        Assert.False(a.Node.SetTitle(link.Id, "example.com"));
        Assert.False(a.Node.SetTitle(Ids.New(), "Unknown"));
        Assert.Empty(OfType(peer.Sync(), "title"));
        Assert.True(a.Node.SetTitle(link.Id, "Example\n page"));
        Assert.False(a.Node.SetTitle(link.Id, "Another"));
        Assert.Equal("Example page", WireJson.Str(Items(peer.Next("title")).Single(), "title"));
        // An edit of history elsewhere does not lose it.
        a.Node.SetPinned(link.Id, true);
        Until(() => Find(a, link.Id) is { Pinned: true, Title: "Example page" }, "pinned with its title");
        a.Restart();
        Assert.Equal("Example page", Find(a, link.Id)!.Title);
    }

    [Fact]
    public void Titles_FromOtherDevices_AreChecked_AndPassedOn()
    {
        var a = Peer("Careful");
        var links = Enumerable.Range(0, 52).Select(i => a.Node.SendText("https://example.com/" + i)!.Id).ToList();
        var text = a.Node.SendText("no link")!;
        using var peer = new ScriptedMember(a, features: true);
        using var other = new ScriptedMember(a, features: true);
        using var older = new ScriptedMember(a, features: true, app: "1.6.0");
        foreach (var p in new[] { peer, other, older }) p.Next("inv");
        a.Mark();
        foreach (var item in new[]
                 {
                     "5", "null", "{}", $$"""{"id":"{{links[0]}}"}""", $$"""{"id":"{{links[0]}}","title":5}""", $$"""{"id":"{{links[0]}}","title":" \u200b\u0000"}""",
                     """{"id":"../x","title":"x"}""", $$"""{"id":"{{text.Id}}","title":"x"}""", $$"""{"id":"{{Ids.New()}}","title":"x"}""",
                 })
            peer.Send($$"""{"t":"title","items":[{{item}}]}""");
        older.Send(WireJson.Title([(links[0], "never advertised title1")]));
        older.Sync();
        peer.Sync();
        Assert.False(a.Saw<NodeEvent.TitlesStored>());
        // At most 50 items count.
        peer.Send(WireJson.Title(links.Select(id => (id, "Title\r\n" + new string('가', 300)))));
        peer.Sync();
        Assert.Equal("Title " + new string('가', 194), Find(a, links[49])!.Title);
        Assert.Null(Find(a, links[50])!.Title);
        Assert.Equal(50, Items(other.Next("title")).Count);
        Assert.Empty(OfType(older.Sync(), "title"));
        other.Send(WireJson.Title([(links[0], "replaced")]));
        other.Sync();
        Assert.StartsWith("Title ", Find(a, links[0])!.Title);

        // A device that was away: the titles it lacks, in parts of 50, and the one of a link it asks for.
        Assert.True(a.Node.SetTitle(links[50], "x"));
        using var late = new ScriptedMember(a, features: true);
        var entries = WireJson.Arr(late.Next("inv"), "clips").ToDictionary(x => WireJson.Str(x, "id")!, x => WireJson.Bool(x, "ttl"));
        Assert.Equal((true, null, null), (entries[links[50]], entries[links[51]], entries[text.Id]));
        late.Send(WireJson.Inventory(links.Select((id, i) => new InvEntry(id, Clock.NowMs(), 0, Titled: i == 0 ? true : null)), []));
        Assert.Equal([50], OfType(late.Sync(), "title").Select(m => Items(m).Count));
        late.Send(WireJson.Want([links[50], links[51]]));
        Assert.Equal(["clip", "title", "clip"], late.Sync().Select(m => WireJson.Str(m, "t")).Where(t => t is "clip" or "title"));
    }

    // ---------------------------------------------------------------- §14.5

    static readonly DeviceRule OnlyLinks = new([RuleKind.Link]);
    static readonly RuleTimes Work = new([1, 2, 3, 4, 5], 540, 1080);

    static DateTime Utc(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;

    /// <summary>A clock that shows this moment of the coming week, in UTC (day 1 is Monday).</summary>
    static FakeClock At(int day, int hour, int minute)
    {
        var today = DateTime.UtcNow.Date;
        var monday = today.AddDays(7 - ((int)today.DayOfWeek + 6) % 7);
        return new FakeClock((long)(monday.AddDays(day - 1).AddHours(hour).AddMinutes(minute) - DateTime.UtcNow).TotalMilliseconds);
    }

    [Fact]
    public void Rules_ComeBeforeTheInventory_AndHoldForEverythingAboutAClip()
    {
        var a = Peer("Rules");
        string id;
        using (var first = new ScriptedMember(a, features: true, app: "1.7.0"))
        {
            id = first.Id;
            Assert.Empty(OfType(first.Sync(), "rules")); // there are none yet
        }
        var text = Pinned(a, "a text");
        var link = Pinned(a, "https://example.com/a");
        var snippet = a.Node.SaveSnippet("a snippet")!;
        a.Node.SetRule(id, OnlyLinks);
        Assert.Equal(OnlyLinks, a.Wait<NodeEvent.RulesChanged>("rule").Rules.Single().Rule);
        Assert.Equal((OnlyLinks, null), (a.Node.RuleFor(id), a.Node.RuleFor(a.Id)));

        using var peer = new ScriptedMember(a, features: true, id, "1.7.0");
        var start = peer.Sync();
        Assert.Equal(["welcome", "rules", "inv"], start.Select(m => WireJson.Str(m, "t")).Take(3));
        var item = Items(start[1]).Single();
        Assert.Equal((id, "[\"link\"]"), (WireJson.Str(item, "device"), WireJson.Prop(item, "kinds")?.GetRawText()));
        Assert.Equal([link.Id], WireJson.Arr(start[2], "clips").Select(x => WireJson.Str(x, "id")));
        // Not on request either, and nothing about what it does not get.
        peer.Send(WireJson.Want([text.Id, link.Id, snippet.Id]));
        Assert.Equal([link.Id], OfType(peer.Sync(), "clip").Select(m => WireJson.Str(WireJson.Prop(m, "clip")!.Value, "id")));
        a.Node.SetPinned(text.Id, false);
        a.Node.SetPinned(link.Id, false);
        a.Node.SetFolder([text.Id, link.Id], "Work");
        a.Node.AnnounceImage();
        a.Node.SendImage(NcCrypto.Random(100), "image/png");
        a.Node.SendText("another text");
        a.Node.SendText("482915", otp: true);
        var messages = peer.Sync();
        Assert.Equal([link.Id], OfType(messages, "pin").SelectMany(Items).Select(x => WireJson.Str(x, "id")));
        Assert.Equal([link.Id], OfType(messages, "folder").SelectMany(Items).Select(x => WireJson.Str(x, "id")));
        Assert.Empty(OfType(messages, "clip"));
        Assert.Empty(OfType(messages, "incoming"));
        // By hand it goes there. Deletions do as well.
        var hand = a.Node.SendText("by hand", recipient: id, requestReceipt: true)!;
        Assert.Equal(hand.Id, WireJson.Str(WireJson.Prop(peer.Next("clip"), "clip")!.Value, "id"));
        a.Node.Delete([text.Id]);
        Assert.Equal(text.Id, WireJson.Str(Items(peer.Next("del")).Single(), "id"));
        // Everything again: a snippet and a text are no longer left out.
        a.Node.SetRule(id, null);
        item = Items(peer.Next("rules")).Single();
        Assert.Equal((null, null), (WireJson.Prop(item, "kinds"), WireJson.Prop(item, "when")));
        a.Node.SendText("a text again");
        peer.Next("clip");
        Assert.Null(a.Node.RuleFor(id));
        Assert.True(a.Node.Rules.Single().Rule.IsEmpty);
        a.Restart();
        Assert.Equal(id, a.Node.Rules.Single().Device);
    }

    [Fact]
    public void Rules_FromOtherDevices_AreChecked_AndTheNewerOneWins()
    {
        var a = Peer("Careful");
        using var peer = new ScriptedMember(a, features: true, app: "1.7.0");
        using var other = new ScriptedMember(a, features: true, app: "1.7.0");
        using var older = new ScriptedMember(a, features: true, app: "1.6.0");
        foreach (var p in new[] { peer, other, older }) p.Next("inv");
        a.Mark();
        foreach (var item in new[]
                 {
                     "5", "null", "{}", """{"device":"../x","ts":5}""", $$"""{"device":"{{Ids.New()}}","ts":5,"kinds":[]}""", $$"""{"device":"{{peer.Id}}","kinds":[]}""",
                     $$"""{"device":"{{peer.Id}}","ts":0,"kinds":[]}""", $$"""{"device":"{{peer.Id}}","ts":9223372036854775807,"kinds":[]}""",
                     $$"""{"device":"{{peer.Id}}","ts":5,"kinds":"link"}""", $$"""{"device":"{{peer.Id}}","ts":5,"when":{"days":[],"from":0,"to":0} }""",
                     $$"""{"device":"{{peer.Id}}","ts":5,"when":{"days":[1],"from":0.5,"to":1440} }""",
                 })
            peer.Send($$"""{"t":"rules","items":[{{item}}]}""");
        older.Send(WireJson.Rules([new RuleItem(older.Id, 5, OnlyLinks)]));
        older.Sync();
        peer.Sync();
        Assert.False(a.Saw<NodeEvent.RulesChanged>());

        // What this version does not know is dropped. The newest one of a message counts.
        peer.Send($$"""{"t":"rules","items":[{"device":"{{other.Id}}","ts":5,"kinds":["text"]},{"device":"{{other.Id}}","ts":7,"kinds":["video","link","link"],"x":1},{"device":"{{other.Id}}","ts":6}]}""");
        Assert.Equal(new RuleItem(other.Id, 7, OnlyLinks), a.Wait<NodeEvent.RulesChanged>("rule").Rules.Single());
        Assert.Equal(7, WireJson.Long(Items(other.Next("rules")).Single(), "ts"));
        Assert.Empty(OfType(peer.Sync(), "rules"));
        Assert.Empty(OfType(older.Sync(), "rules"));
        // Neither an older one nor a smaller one from the same moment replaces it. An empty one does, and stays.
        a.Mark();
        peer.Send(WireJson.Rules([new RuleItem(other.Id, 7, new DeviceRule([RuleKind.Image])), new RuleItem(other.Id, 6, new DeviceRule())]));
        peer.Sync();
        Assert.False(a.Saw<NodeEvent.RulesChanged>());
        peer.Send(WireJson.Rules([new RuleItem(other.Id, 8, new DeviceRule())]));
        peer.Sync();
        Assert.Null(a.Node.RuleFor(other.Id));
        peer.Send(WireJson.Rules([new RuleItem(other.Id, 7, OnlyLinks)]));
        peer.Sync();
        Assert.Null(a.Node.RuleFor(other.Id));
        // A change made here is newer than what it replaces. One that says the same, or is not possible, is none.
        var ahead = Clock.NowMs() + 3_600_000;
        peer.Send(WireJson.Rules([new RuleItem(a.Id, ahead, OnlyLinks)]));
        peer.Sync();
        a.Node.SetRule(a.Id, new DeviceRule([RuleKind.Link, RuleKind.Link]));
        a.Node.SetRule(a.Id, new DeviceRule(null, new RuleTimes([9], 0, 0)));
        a.Node.SetRule(Ids.New(), OnlyLinks);
        Assert.Empty(OfType(peer.Sync(), "rules"));
        a.Node.SetRule(a.Id, new DeviceRule([]));
        Assert.Equal(ahead + 1, WireJson.Long(Items(peer.Next("rules")).Single(), "ts"));
    }

    /// <summary>Two devices that were apart change the same rule on top of one from a clock that is ahead: both changes get the same time.</summary>
    [Fact]
    public void OfTwoRulesFromTheSameMoment_EveryDeviceKeepsTheSame()
    {
        var a = Peer("Ties");
        using var peer = new ScriptedMember(a, features: true, app: "1.7.0");
        peer.Next("inv");
        DeviceRule[] rules = [new(null, Work), OnlyLinks, new([RuleKind.Text]), new([RuleKind.Image, RuleKind.File])];
        var ts = Clock.NowMs() + 1000;
        foreach (var order in new[] { rules, [.. rules.Reverse()] })
        {
            ts++;
            peer.Send(WireJson.Rules(order.Take(2).Select(r => new RuleItem(peer.Id, ts, r))));
            foreach (var rule in order.Skip(2)) peer.Send(WireJson.Rules([new RuleItem(peer.Id, ts, rule)]));
            peer.Sync();
            Assert.Equal(new DeviceRule([RuleKind.Text]), a.Node.RuleFor(peer.Id));
        }
    }

    /// <summary>A device before 1.7 sends whatever it has. The receiver keeps to its own rule, with 2 minutes at both ends.</summary>
    [Fact]
    public void TheRuleOfThisDevice_HoldsForWhatOlderVersionsSend()
    {
        var a = Peer("Mine", At(1, 9, 30), localTime: Utc); // Monday 9:30
        a.Node.SetRule(a.Id, new DeviceRule([RuleKind.Text, RuleKind.Image], Work));
        var older = new ScriptedMember(a, features: true, app: "1.6.0");
        using var other = new ScriptedMember(a, features: true, app: "1.7.0");
        older.Next("inv");
        other.Next("inv");
        a.Mark();
        long Minutes(int minutes) => minutes * 60_000L;
        string inside = Ids.New(), before = Ids.New(), link = Ids.New(), image = Ids.New(), snippet = Ids.New(), hand = Ids.New();
        older.Send(ClipFrom(older, inside, "8:58:30", Minutes(31) + 30_000));
        older.Send(ClipFrom(older, before, "8:57", Minutes(33)));
        older.Send(ClipFrom(older, link, "https://example.com", 0, live: true));
        // Snippets are not copied: only their kind counts. What was sent by hand comes in anyway.
        older.Send(WireJson.ClipMessage(new Clip(snippet, Clock.NowMs(), older.Id, "text", Text: "a snippet", Snippet: true), false, Minutes(120)));
        older.Send(WireJson.ClipMessage(new Clip(hand, Clock.NowMs(), older.Id, "text", Text: "https://example.com/hand", Recipients: [a.Id], Receipt: true), true, Minutes(60)));
        // An image from before is not even announced.
        var picture = NcCrypto.Random(2000);
        older.Send(WireJson.ClipMessage(new Clip(image, Clock.NowMs(), older.Id, "image", Mime: "image/png", Size: picture.Length, Sha: Hex.Encode(NcCrypto.Sha256(picture))), true, Minutes(60)));
        older.SendBlob(image, picture);
        older.Sync();
        Assert.Equal(new[] { inside, snippet, hand }.Order(), a.Node.Snapshot().History.Select(c => c.Id).Order());
        Assert.False(a.Saw<NodeEvent.TransferChanged>());
        Assert.False(a.Node.IsTombstoned(before));
        // Nor does it go on from here.
        Assert.Equal(2, OfType(other.Sync(), "clip").Count);

        // It is not asked for again, until another rule may let it in.
        InvEntry[] entries = [new(before, 0, Minutes(33)), new(link, 0, 0)];
        older.Send(WireJson.Inventory(entries, []));
        Assert.Empty(Wanted(older.Sync()));
        var id = older.Id;
        older.Dispose();
        a.Wait<NodeEvent.PeerDown>("gone", e => e.Id == id);
        using var again = new ScriptedMember(a, features: true, id, "1.6.0");
        again.Send(WireJson.Inventory(entries, []));
        Assert.Empty(Wanted(again.Sync()));
        a.Node.SetRule(a.Id, null);
        again.Send(WireJson.Inventory(entries, []));
        Assert.Equal([before, link], Wanted(again.Sync()));
    }

    [Fact]
    public void Hours_CountWhenSomethingWasCopied_NotWhenItIsSent()
    {
        var clock = At(5, 17, 59); // Friday
        var a = Peer("Hours", clock, localTime: Utc);
        string id;
        using (var peer = new ScriptedMember(a, features: true, app: "1.7.0"))
        {
            id = peer.Id;
            peer.Next("inv");
        }
        a.Node.SetRule(id, new DeviceRule(null, Work));
        var during = a.Node.SendText("copied at 17:59")!;
        clock.Advance(TimeSpan.FromMinutes(1));
        var after = a.Node.SendText("copied at 18:00")!;
        clock.Advance(TimeSpan.FromDays(2.7)); // Monday, during the hours
        using (var peer = new ScriptedMember(a, features: true, id, "1.7.0"))
        {
            Assert.Equal([during.Id], WireJson.Arr(peer.Next("inv"), "clips").Select(x => WireJson.Str(x, "id")));
            peer.Send(WireJson.Want([during.Id, after.Id]));
            Assert.Single(OfType(peer.Sync(), "clip"));
            a.Node.SendText("on Monday");
            peer.Next("clip");
        }
    }

    /// <summary>An image that was announced during the hours of a device and is ready after them does not come. The device hears of that, or it
    /// would wait for it for a minute and then call it a failure.</summary>
    [Fact]
    public void AnAnnouncedImage_IsTakenBack_WhenTheHoursEndMeanwhile()
    {
        var clock = At(5, 17, 59); // Friday
        var a = Peer("Hours", clock, localTime: Utc);
        using var worker = new ScriptedMember(a, features: true, app: "1.7.0");
        using var other = new ScriptedMember(a, features: true, app: "1.7.0");
        worker.Next("inv");
        other.Next("inv");
        a.Node.SetRule(worker.Id, new DeviceRule(null, Work));
        var id = a.Node.AnnounceImage();
        foreach (var p in new[] { worker, other }) Assert.Equal(id, WireJson.Str(p.Next("incoming"), "id"));
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(id, a.Node.SendImage(NcCrypto.Random(500), "image/png", id: id)!.Id);
        Assert.True(WireJson.Bool(OfType(worker.Sync(), "incoming").Single(), "cancel"));
        Assert.Equal(["clip"], other.Sync().Select(m => WireJson.Str(m, "t")).Where(t => t is "incoming" or "clip"));
    }

    /// <summary>A relay before 1.7 does not know rules, so the clip itself names who may have it when an older device is left out.</summary>
    [Fact]
    public void ADeviceBefore17_IsLeftOutByName()
    {
        var a = Peer("Origin");
        using var older = new ScriptedMember(a, features: true, app: "1.6.0");
        using var newer = new ScriptedMember(a, features: true, app: "1.7.0");
        using var third = new ScriptedMember(a, features: true, app: "1.7.0");
        foreach (var p in new[] { older, newer, third }) p.Next("inv");
        Assert.Null(a.Node.SendText("no rules")!.Clip.Recipients);
        a.Node.SetRule(newer.Id, OnlyLinks);
        // From 1.7 on every device knows the rule itself.
        Assert.Null(a.Node.SendText("for all but one")!.Clip.Recipients);
        a.Node.SetRule(older.Id, OnlyLinks);
        Assert.Equal(new[] { newer.Id, third.Id }.Order(), a.Node.SendText("not for the old one")!.Clip.Recipients!.Order());
        Assert.Null(a.Node.SendText("https://example.com/for/all")!.Clip.Recipients);
        Assert.Equal([older.Id], a.Node.SendText("by hand", recipient: older.Id, requestReceipt: true)!.Clip.Recipients!);
        var texts = OfType(older.Sync(), "clip").Select(m => WireJson.Str(WireJson.Prop(m, "clip")!.Value, "text"));
        Assert.Equal(["no rules", "for all but one", "https://example.com/for/all", "by hand"], texts);
    }

    [Fact]
    public void Rules_GoWithTheirDevice()
    {
        var (a, b, c) = (Peer("A"), Peer("B"), Peer("C"));
        Pair(a, b);
        Pair(a, c);
        a.Node.SetRule(b.Id, OnlyLinks);
        a.Node.SetRule(c.Id, new DeviceRule([RuleKind.Image]));
        foreach (var p in new[] { b, c }) Until(() => p.Node.Rules.Count == 2, "rules at " + p.Name);
        a.Node.RemoveMember(b.Id);
        b.Wait<NodeEvent.Left>("removed", e => e.Reason == "removed");
        foreach (var p in new[] { a, c }) Until(() => p.Node.Rules.Select(r => r.Device).SequenceEqual([c.Id]), "only C's rule at " + p.Name);
        // B alone keeps what it gets itself, and brings it along when it is added again.
        Until(() => b.Node.Rules.Select(r => r.Device).SequenceEqual([b.Id]), "only its own at B");
        Pair(a, b);
        Until(() => a.Node.RuleFor(b.Id) == OnlyLinks && b.Node.RuleFor(c.Id) is not null, "both again");
    }
}
