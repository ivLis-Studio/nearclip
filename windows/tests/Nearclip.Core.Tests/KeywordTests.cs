using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>PROTOCOL.md §15.2 and §15.3 with real engines on localhost: keywords and pictures of links, also with devices before 1.8, with
/// messages nobody should send, after a restart and in backups.</summary>
public sealed class KeywordTests : IDisposable
{
    readonly List<TestPeer> _peers = [];

    TestPeer Peer(string name, FakeClock? clock = null)
    {
        var p = new TestPeer(name, clock: clock, app: "1.8.0");
        _peers.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _peers) p.Dispose();
    }

    static StoredClip Find(TestPeer p, string id) => p.Node.Snapshot().History.Single(c => c.Id == id);

    static List<JsonElement> OfType(IEnumerable<JsonElement> messages, string type) => messages.Where(m => WireJson.Str(m, "t") == type).ToList();

    static List<JsonElement> Items(JsonElement message) => WireJson.Arr(message, "items").ToList();

    static string Words(JsonElement item) => string.Join('|', WireJson.Arr(item, "words").Select(w => w.GetString()));

    static (string Words, long Ts, bool Pinned) State(TestPeer p, string id) => Find(p, id) is var sc ? (string.Join('|', sc.Keywords), sc.KeywordsTs, sc.Pinned) : default;

    static ScriptedMember Member(TestPeer p, string? id = null, string app = "1.8.0")
    {
        var member = new ScriptedMember(p, features: true, id, app);
        member.Next("inv");
        return member;
    }

    /// <summary>Something that begins like a JPEG, which is all the engine looks at.</summary>
    static byte[] Jpeg(int size) => [0xFF, 0xD8, 0xFF, .. NcCrypto.Random(size - 3)];

    static string BlobPath(TestPeer p, string id) => Path.Combine(p.Dir, "blobs", id + ".bin");

    // ---------------------------------------------------------------- §15.2

    [Fact]
    public void Keywords_PinTheirItem_AndStayWhenItIsUnpinned()
    {
        var a = Peer("Local");
        using var peer = Member(a);
        var clip = a.Node.SendText("110-000-000000")!;
        peer.Next("clip");
        a.Node.SetKeywords([clip.Id.ToUpperInvariant(), clip.Id], ["#account", " Bank\n of  Korea ", "ACCOUNT"]);
        var changed = a.Wait<NodeEvent.KeywordsChanged>("keywords").Clips.Single();
        Assert.Equal(("account|Bank of Korea", true), (string.Join('|', changed.Keywords), changed.Pinned));
        // The pin and the keywords go out, each once.
        var messages = peer.Sync();
        Assert.True(WireJson.Bool(Items(OfType(messages, "pin").Single()).Single(), "pinned"));
        var sent = Items(OfType(messages, "keywords").Single()).Single();
        Assert.Equal((clip.Id, "account|Bank of Korea", changed.KeywordsTs), (WireJson.Str(sent, "id"), Words(sent), WireJson.Long(sent, "ts")));

        // The same again is no change, not even in another order of the ids.
        a.Mark();
        a.Node.SetKeywords([clip.Id], ["account", "Bank of Korea"]);
        Assert.Equal(["pong"], peer.Sync().Select(m => WireJson.Str(m, "t")));
        Assert.False(a.Saw<NodeEvent.KeywordsChanged>());

        a.Node.SetPinned(clip.Id, false);
        peer.Next("pin");
        Assert.Equal(("account|Bank of Korea", changed.KeywordsTs, false), State(a, clip.Id));
        // Taking all of them away changes no pin, in either state.
        a.Node.SetKeywords([clip.Id], []);
        Assert.Equal("", Words(Items(peer.Next("keywords")).Single()));
        Assert.False(Find(a, clip.Id).Pinned);
        a.Node.SetKeywords([clip.Id], ["again"]);
        peer.Next("keywords");
        a.Node.SetKeywords([clip.Id], []);
        peer.Next("keywords");
        Assert.True(Find(a, clip.Id).Pinned);
        Assert.Empty(OfType(peer.Sync(), "pin"));
        a.Node.SetKeywords([clip.Id], ["one", "two"]);
        peer.Next("keywords");
        var before = State(a, clip.Id);
        a.Restart();
        Assert.Equal(before, State(a, clip.Id));
    }

    [Fact]
    public void Keywords_TheNewerChangeWins_AndATieGoesToTheGreaterKey()
    {
        Assert.True(NearclipNode.KeywordsWin(["a"], 2, ["b"], 1));
        Assert.False(NearclipNode.KeywordsWin(["b"], 1, ["a"], 2));
        Assert.True(NearclipNode.KeywordsWin(["a", "b"], 5, ["a"], 5));
        Assert.False(NearclipNode.KeywordsWin(["a", "b"], 5, ["a b"], 5)); // a line break is less than a space
        Assert.False(NearclipNode.KeywordsWin([], 5, ["a"], 5));
        Assert.False(NearclipNode.KeywordsWin(["a"], 5, ["a"], 5));
        // In UTF-8 an emoji comes after U+FF5E. In .NET's strings its first half is smaller.
        Assert.True(NearclipNode.KeywordsWin(["😀"], 5, ["～"], 5));

        // Two devices that changed them at the same moment agree, whoever hears of the other first.
        var a = Peer("Tie");
        using var peer = Member(a);
        var clip = a.Node.SaveSnippet("address")!;
        var ts = Clock.NowMs() + 1000;
        string[][] lists = [["Home"], ["Travel", "Trip"], ["Bank"], ["Travel"], []];
        foreach (var order in new[] { lists, [.. lists.Reverse()] })
        {
            ts++;
            foreach (var words in order) peer.Send(WireJson.Keywords([(clip.Id, words, ts)]));
            peer.Sync();
            Assert.Equal(("Travel|Trip", ts, true), State(a, clip.Id));
        }
        // A change made here is newer than the one it replaces, also when the other clock is ahead.
        a.Node.SetKeywords([clip.Id], ["Bank"]);
        Assert.Equal(ts + 1, WireJson.Long(Items(peer.Next("keywords")).Single(), "ts"));
    }

    [Fact]
    public void Keywords_FromOtherDevices_AreChecked_AndPassedOn()
    {
        var a = Peer("Careful");
        var clip = a.Node.SendText("110-000-000000")!;
        var code = a.Node.SendText("482915", otp: true)!;
        var card = a.Node.SendText("4242 4242 4242 4242", detectSensitive: true)!;
        using var peer = Member(a);
        using var other = Member(a);
        using var older = Member(a, app: "1.7.0");
        a.Mark();
        string Item(string rest) => $$"""{"id":"{{clip.Id}}",{{rest}}}""";
        foreach (var item in new[]
                 {
                     "5", "null", "[]", "{}", Item(""" "words":["x"] """), Item(""" "ts":5 """), Item(""" "words":"x","ts":5 """), Item(""" "words":{"0":"x"},"ts":5 """), Item(""" "words":5,"ts":5 """),
                     Item(""" "words":["x"],"ts":0 """), Item(""" "words":["x"],"ts":-5 """), Item(""" "words":["x"],"ts":"5" """), Item(""" "words":["x"],"ts":1.5 """),
                     Item(""" "words":["x"],"ts":9007199254740992 """), Item(""" "words":["x"],"ts":1e300 """), """{"id":"../x","words":["x"],"ts":5}""",
                 })
            peer.Send($$"""{"t":"keywords","items":[{{item}}]}""");
        peer.Send("""{"t":"keywords","items":"x"}""");
        peer.Send("""{"t":"keywords"}""");
        // Codes and sensitive text have none, and 1.7 does not know them.
        peer.Send(WireJson.Keywords([(code.Id, ["x"], 5), (card.Id, ["x"], 5)]));
        older.Send(WireJson.Keywords([(clip.Id, ["x"], 5)]));
        older.Sync();
        peer.Sync();
        Assert.False(a.Saw<NodeEvent.KeywordsChanged>());
        Assert.Equal(("", 0L, false), State(a, clip.Id));

        // What is wrong in a list is left out, and a list is cut to what it can be.
        var many = string.Join(',', Enumerable.Range(0, 100_000).Select(n => $"\"{n}\""));
        peer.Send($$"""{"t":"keywords","items":[{"id":"{{clip.Id}}","words":[5,null,{"a":1},["x"],"\ud800","","#","A\u202e  b","a b","{{new string('가', 1_000_000)}}",{{many}}],"ts":7}]}""");
        var stored = a.Wait<NodeEvent.KeywordsChanged>("keywords").Clips.Single();
        Assert.Equal(["A b", new string('가', 20), "0", "1", "2", "3", "4", "5"], stored.Keywords);
        // It changes no pin. It goes on, but neither back nor to 1.7.
        Assert.False(stored.Pinned);
        Assert.Equal(string.Join('|', stored.Keywords), Words(Items(other.Next("keywords")).Single()));
        Assert.Empty(OfType(peer.Sync(), "keywords"));
        Assert.Empty(OfType(older.Sync(), "keywords"));
        a.Mark();
        other.Send(WireJson.Keywords([(clip.Id, stored.Keywords, 7)]));
        other.Sync();
        Assert.False(a.Saw<NodeEvent.KeywordsChanged>());

        // Whoever connects later hears of them, and can know better.
        using (var late = new ScriptedMember(a, features: true, app: "1.8.0"))
        {
            var entry = WireJson.Arr(late.Next("inv"), "clips").Single(x => WireJson.Str(x, "id") == clip.Id);
            Assert.Equal((string.Join('|', stored.Keywords), 7L), (Words(entry), WireJson.Long(entry, "wordsTs")));
            late.Send(WireJson.Inventory([new InvEntry(clip.Id, clip.Clip.Ts, 0, Words: ["Listed ", "#listed"], WordsTs: 9), new InvEntry(card.Id, 1, 0, Words: ["x"], WordsTs: 9)], []));
            Assert.Equal(["Listed"], a.Wait<NodeEvent.KeywordsChanged>("from an inventory").Clips.Single().Keywords);
            Assert.Equal("Listed", Words(Items(other.Next("keywords")).Single()));
            // The same with the clip itself.
            late.Send(WireJson.ClipMessage(clip.Clip, false, 0, new ClipState(null, null, (["With it"], 10))));
            Assert.Equal("With it", Words(Items(other.Next("keywords")).Single()));
        }
        using (var late = new ScriptedMember(a, features: true, app: "1.7.0"))
        {
            Assert.All(WireJson.Arr(late.Next("inv"), "clips"), x => Assert.Null(WireJson.Prop(x, "words") ?? WireJson.Prop(x, "wordsTs")));
            late.Send(WireJson.Want([clip.Id]));
            Assert.Null(WireJson.Prop(late.Next("clip"), "keywords"));
        }
        a.Restart();
        Assert.Equal(("With it", 10L, false), State(a, clip.Id));
    }

    [Fact]
    public void Keywords_ForClipsThatAreNotHereYet_AreRemembered()
    {
        var clock = new FakeClock();
        var a = Peer("Early", clock);
        using var peer = Member(a);
        byte[] Clip(string id, ClipState? state = null, bool otp = false) =>
            WireJson.ClipMessage(new Clip(id, clock.Now, peer.Id, "text", Text: "482915", Otp: otp ? true : null), false, 0, state);
        string first = Ids.New(), second = Ids.New(), code = Ids.New(), gone = Ids.New();
        peer.Send(WireJson.Keywords([(first, ["Older"], 10), (second, ["Early"], 10), (code, ["Code"], 10)]));
        peer.Send(WireJson.Keywords([(first, ["Newer"], 20)]));
        peer.Send(WireJson.Keywords([(first, ["Oldest"], 5)]));
        peer.Send(Clip(first));
        peer.Send(Clip(second, new ClipState(null, null, (["With the clip"], 11))));
        peer.Send(Clip(code, otp: true));
        // A deletion takes them along, and nothing is remembered for what is deleted.
        peer.Send(WireJson.Keywords([(gone, ["Gone"], 10)]));
        peer.Send(WireJson.Delete([new IdTs(gone, clock.Now)]));
        peer.Send(WireJson.Keywords([(gone, ["Gone"], 12)]));
        peer.Sync();
        Assert.Equal((("Newer", 20L, false), ("With the clip", 11L, false), ("", 0L, false)), (State(a, first), State(a, second), State(a, code)));

        // They survive a restart. At most 1,000, the newest ones, for 30 days.
        var ids = Enumerable.Range(0, 1002).Select(_ => Ids.New()).ToList();
        foreach (var part in ids.Chunk(501))
        {
            peer.Send(WireJson.Keywords(part.Select(id => (id, new[] { "Many", "of them" }, 1L))));
            peer.Sync();
            clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(1000, a.Node.PendingKeywordCount);
        a.Restart();
        using (var again = Member(a))
        {
            again.Send(WireJson.ClipMessage(new Clip(ids[^1], clock.Now, again.Id, "text", Text: "the last"), false, 0));
            again.Sync();
            Assert.Equal(("Many|of them", 1L, false), State(a, ids[^1]));
        }
        clock.Advance(TimeSpan.FromDays(31));
        Until(() => a.Node.PendingKeywordCount == 0, "forgotten");
    }

    [Fact]
    public void Keywords_GoOutInPartsOf200_AndOnlyWithTheirClips()
    {
        var a = Peer("Many");
        using var peer = Member(a);
        using var other = Member(a);
        var clips = Enumerable.Range(0, 205).Select(i => a.Node.SaveSnippet("snippet " + i)!.Id).ToList();
        var one = a.Node.SendText("for one device", recipient: peer.Id)!;
        a.Node.SetPinned(one.Id, true);
        peer.Next("pin");
        a.Node.SetKeywords([.. clips, one.Id, Ids.New()], ["All"]);
        Assert.Equal([200, 6], OfType(peer.Sync(), "keywords").Select(m => Items(m).Count));
        Assert.Equal(205, OfType(other.Sync(), "keywords").Sum(m => Items(m).Count));
    }

    [Fact]
    public void AnEditedSnippet_KeepsItsKeywords_UnlessItGetsOthers()
    {
        var a = Peer("Snippets");
        using var peer = Member(a);
        var first = a.Node.SaveSnippet("one", "Work", ["#mail", "mail", "Signature"])!;
        Assert.Equal(("mail|Signature", first.PinTs), (string.Join('|', first.Keywords), first.KeywordsTs));
        var state = WireJson.Prop(peer.Next("clip"), "keywords")!.Value;
        Assert.Equal(("mail|Signature", first.KeywordsTs), (Words(state), WireJson.Long(state, "ts")));
        var second = a.Node.EditSnippet(first.Id, "two")!;
        Assert.Equal(["mail", "Signature"], second.Keywords);
        Assert.Equal(["x"], a.Node.EditSnippet(second.Id, "three", keywords: ["x"])!.Keywords);
        Assert.Equal(0, a.Node.SaveSnippet("plain")!.KeywordsTs);
    }

    // ---------------------------------------------------------------- §15.2 in a backup (§14.7)

    const string Password = "password";

    static byte[] Backup(TestPeer p)
    {
        using var file = new MemoryStream();
        p.Node.WriteBackup(file, Password, cancel: TestContext.Current.CancellationToken);
        return file.ToArray();
    }

    static RestoreResult Restore(TestPeer p, byte[] file)
    {
        using var backup = NearclipNode.ReadBackup(new MemoryStream(file), Password, cancel: TestContext.Current.CancellationToken);
        return p.Node.RestoreBackup(backup, cancel: TestContext.Current.CancellationToken);
    }

    [Fact]
    public void ABackup_BringsKeywordsBack_ToWhatNeverHadAny()
    {
        var a = Peer("Old");
        string[] texts = ["new here", "known", "known with others", "known without any more", "known and pinned", "unpinned"];
        var clips = texts.Select(t => a.Node.SendText(t)!.Id).ToArray();
        a.Node.SetKeywords(clips, ["account", "bank"]);
        a.Node.SetPinned(clips[^1], false);
        Until(() => !Find(a, clips[^1]).Pinned, "unpinned");
        var file = Backup(a);

        var b = Peer("New");
        using var peer = Member(b);
        string Copy(string text) => b.Node.SendText(text)!.Id;
        var (known, others, none, pinned) = (Copy(texts[1]), Copy(texts[2]), Copy(texts[3]), Copy(texts[4]));
        b.Node.SetPinned(pinned, true);
        b.Node.SetKeywords([others], ["mine"]);
        b.Node.SetKeywords([none], ["mine"]);
        b.Node.SetKeywords([none], []);
        foreach (var id in new[] { others, none }) b.Node.SetPinned(id, false);
        Until(() => !Find(b, none).Pinned, "unpinned");
        peer.Sync();
        Assert.Equal(new RestoreResult(2, 4, 0), Restore(b, file));
        // Like its folder, with the time of the change.
        Assert.Equal(State(a, clips[0]), State(b, clips[0]));
        Assert.Equal(State(a, clips[1]), State(b, known));
        Assert.Equal(State(a, clips[4]), State(b, pinned));
        Assert.Equal((("mine", true), ("", true)), ((State(b, others).Words, State(b, others).Pinned), (State(b, none).Words, State(b, none).Pinned)));
        Assert.Equal(State(a, clips[^1]), State(b, clips[^1]));
        // The others hear of them: with the new item, and after the pin of the known one.
        var messages = peer.Sync();
        Assert.Equal("account|bank", Words(WireJson.Prop(OfType(messages, "clip").Single(), "keywords")!.Value));
        Assert.Equivalent(new[] { (known, "account|bank"), (pinned, "account|bank") }, OfType(messages, "keywords").SelectMany(Items).Select(item => (WireJson.Str(item, "id"), Words(item))));
        // One that stayed here goes out as a whole once it gets a keyword, because that pins it.
        b.Node.SetKeywords([clips[^1]], ["found again"]);
        var clip = peer.Next("clip");
        Assert.Equal((clips[^1], true, "found again"), (WireJson.Str(WireJson.Prop(clip, "clip")!.Value, "id"), WireJson.Bool(WireJson.Prop(clip, "pin")!.Value, "pinned"),
            Words(WireJson.Prop(clip, "keywords")!.Value)));
    }

    /// <summary>A file with the right password can still say anything.</summary>
    [Fact]
    public void KeywordsInABackup_AreChecked()
    {
        string[] states =
        [
            """{"words":["#a","A","b"],"ts":5}""", """{"words":"a","ts":5}""", """{"words":["a"],"ts":0}""", """{"words":["a"],"ts":9223372036854775807}""", """{"words":["a"]}""", """["a"]""", "5",
        ];
        using var file = new MemoryStream();
        using (var writer = new BackupWriter(file, Password))
        {
            writer.WriteJson("""{"t":"backup","v":1}"""u8.ToArray());
            for (var i = 0; i < states.Length; i++)
                writer.WriteJson(Encoding.UTF8.GetBytes($$"""{"t":"clip","clip":{"id":"{{Ids.New()}}","ts":5,"src":"{{Ids.New()}}","kind":"text","text":"{{i}}"},"at":5,"keywords":{{states[i]}}}"""));
            writer.WriteJson(Encoding.UTF8.GetBytes($$"""{"t":"end","clips":{{states.Length}}}"""));
        }
        var a = Peer("Careful");
        Assert.Equal(states.Length, Restore(a, file.ToArray()).Added);
        Assert.Equal(["0 a|b 5", .. Enumerable.Range(1, states.Length - 1).Select(i => i + "  0")],
            a.Node.Snapshot().History.Select(c => $"{c.Clip.Text} {string.Join('|', c.Keywords)} {c.KeywordsTs}").Order());
    }

    // ---------------------------------------------------------------- §15.3

    /// <summary>A page can be read faster than the event of its link comes.</summary>
    [Fact]
    public void ANewLink_IsKnownBeforeItsEvent()
    {
        var a = Peer("Early");
        var held = new ManualResetEventSlim();
        a.Node.Event += _ => held.Wait();
        var id = a.Node.SendText("https://example.com/a")!.Id;
        Assert.True(a.Node.Has(id.ToUpperInvariant()));
        a.Node.Delete([id]);
        Assert.False(a.Node.Has(id));
        held.Set();
    }

    [Fact]
    public void PicturesOfLinks_BelongToLinks_AndTheFirstOneStays()
    {
        var a = Peer("Pictures");
        using var peer = Member(a);
        var link = a.Node.SendText(" https://example.com/a ")!;
        var text = a.Node.SendText("see https://example.com/a")!;
        var image = a.Node.SendImage(NcCrypto.Random(500), "image/png")!;
        peer.Sync();
        var picture = Jpeg(Wire.MaxLinkPicture);
        foreach (var id in new[] { text.Id, image.Id, Ids.New(), "../x" }) Assert.False(a.Node.SetLinkPicture(id, picture));
        foreach (var wrong in new[] { [], new byte[] { 0xFF, 0xD8 }, [0x89, .. "PNG"u8], Jpeg(Wire.MaxLinkPicture + 1) }) Assert.False(a.Node.SetLinkPicture(link.Id, wrong));
        Assert.Empty(OfType(peer.Sync(), "linkpic"));
        Assert.True(a.Node.SetLinkPicture(link.Id.ToUpperInvariant(), picture));
        Assert.False(a.Node.SetLinkPicture(link.Id, Jpeg(100)));
        var sha = Hex.Encode(SHA256.HashData(picture));
        Assert.Equal((link.Id, sha), a.Wait<NodeEvent.LinkPictureStored>("stored").Clip is var stored ? (stored.Id, stored.LinkPicture) : default);
        var sent = peer.Next("linkpic");
        Assert.Equal(link.Id, WireJson.Str(sent, "id"));
        Assert.Equal(picture, B64u.Decode(WireJson.Str(sent, "data")));

        // Encrypted on the disk, no image of the history, in no backup, and still there after a restart.
        Assert.Equal(-1, File.ReadAllBytes(BlobPath(a, link.Id)).AsSpan().IndexOf(picture.AsSpan(0, 32)));
        Assert.Equal((1, 500L), a.Node.Usage() is var usage ? (usage.Images, usage.ImageBytes) : default);
        var file = Backup(a);
        Assert.InRange(file.Length, 1, 10_000);
        a.Node.SetPinned(link.Id, true);
        Until(() => Find(a, link.Id) is { Pinned: true, HasLinkPicture: true }, "pinned with its picture");
        a.Restart();
        Assert.Equal((sha, picture.Length), (Find(a, link.Id).LinkPicture, a.Node.ReadBlob(link.Id)!.Length));
        // It goes with the clip.
        a.Node.Delete([link.Id]);
        Until(() => !File.Exists(BlobPath(a, link.Id)), "deleted");
    }

    [Fact]
    public void PicturesFromOtherDevices_AreChecked_AndPassedOn()
    {
        var a = Peer("Careful");
        var link = a.Node.SendText("https://example.com/a")!.Id;
        var text = a.Node.SendText("no link")!.Id;
        var image = a.Node.SendImage(NcCrypto.Random(500), "image/png")!.Id;
        using var peer = Member(a);
        using var other = Member(a);
        using var older = Member(a, app: "1.7.0");
        a.Mark();
        var good = B64u.Encode(Jpeg(1000));
        foreach (var rest in new[]
                 {
                     "", ",\"data\":5", ",\"data\":null", ",\"data\":[\"x\"]", ",\"data\":\"\"", ",\"data\":\"?\"", ",\"data\":\"\\ud800\"", $",\"data\":\"{B64u.Encode([0x89, .. "PNG\r\n"u8])}\"",
                     $",\"data\":\"{B64u.Encode(Jpeg(Wire.MaxLinkPicture + 1))}\"", $",\"data\":\"{new string('A', 5_000_000)}\"",
                 })
            peer.Send($$"""{"t":"linkpic","id":"{{link}}"{{rest}}}""");
        foreach (var id in new[] { "5", "null", "\"../x\"", $"\"{Ids.New()}\"", $"\"{text}\"", $"\"{image}\"" }) peer.Send($$"""{"t":"linkpic","id":{{id}},"data":"{{good}}"}""");
        older.Send(WireJson.LinkPicture(link, Jpeg(1000)));
        older.Sync();
        peer.Sync();
        Assert.False(a.Saw<NodeEvent.LinkPictureStored>());

        // That this device found none does not count when another one did.
        a.Node.SetNoLinkPicture(link);
        Until(() => Find(a, link).LinkPicture == "", "remembered");
        Assert.Empty(OfType(other.Sync(), "linkpic"));
        var picture = Jpeg(1000);
        peer.Send(WireJson.LinkPicture(link, picture));
        peer.Send(WireJson.LinkPicture(link, Jpeg(1000)));
        peer.Sync();
        Assert.Equal(picture, a.Node.ReadBlob(link));
        Assert.Equal(picture, B64u.Decode(WireJson.Str(other.Next("linkpic"), "data")));
        Assert.Empty(OfType(peer.Sync(), "linkpic"));
        Assert.Empty(OfType(older.Sync(), "linkpic"));
        a.Node.SetNoLinkPicture(link);
        other.Sync();
        Assert.True(Find(a, link).HasLinkPicture);
    }

    [Fact]
    public void PicturesOfLinks_ComeAfterTheirClip_AndAfterEverythingElseOfAnInventory()
    {
        var a = Peer("Order");
        string Link(string name)
        {
            var id = a.Node.SendText("https://example.com/" + name)!.Id;
            Assert.True(a.Node.SetTitle(id, "Title of " + name));
            Assert.True(a.Node.SetLinkPicture(id, Jpeg(500)));
            return id;
        }
        var (known, wanted, plain) = (Link("known"), Link("wanted"), a.Node.SendText("https://example.com/plain")!.Id);
        a.Node.SetNoLinkPicture(plain);
        using var late = new ScriptedMember(a, features: true, app: "1.8.0");
        var entries = WireJson.Arr(late.Next("inv"), "clips").ToDictionary(x => WireJson.Str(x, "id")!, x => WireJson.Bool(x, "pic"));
        Assert.Equal((true, true, null), (entries[known], entries[wanted], entries[plain]));
        // It has one of them without title and picture, lacks the other one, and has something that is new here.
        late.Send(WireJson.Inventory([new InvEntry(known, 1, 0), new InvEntry(plain, 1, 0), new InvEntry(Ids.New(), 1, 0), new InvEntry(known, 1, 0)], []));
        Assert.Equal(["want", "title", "linkpic", "pong"], late.Sync().Select(m => WireJson.Str(m, "t")));
        late.Send(WireJson.Want([wanted]));
        Assert.Equal(["clip", "title", "linkpic", "pong"], late.Sync().Select(m => WireJson.Str(m, "t")));
        late.Send(WireJson.Inventory([new InvEntry(known, 1, 0, Titled: true, Pictured: true)], []));
        Assert.Equal(["pong"], late.Sync().Select(m => WireJson.Str(m, "t")));
        // A device that does not get links gets no pictures of them.
        a.Node.SetRule(late.Id, new DeviceRule([RuleKind.Text]));
        late.Send(WireJson.Inventory([new InvEntry(known, 1, 0)], []));
        a.Node.SetKeywords([known], ["not for it"]);
        Assert.DoesNotContain(late.Sync(), m => WireJson.Str(m, "t") is "linkpic" or "title" or "keywords" or "pin");
        using var older = new ScriptedMember(a, features: true, app: "1.7.0");
        Assert.All(WireJson.Arr(older.Next("inv"), "clips"), x => Assert.Null(WireJson.Prop(x, "pic")));
        older.Send(WireJson.Inventory([new InvEntry(known, 1, 0)], []));
        older.Send(WireJson.Want([wanted]));
        Assert.Empty(OfType(older.Sync(), "linkpic"));
    }

    /// <summary>The pictures of a whole history do not wait in memory for a device that is slow to take them.</summary>
    [Fact]
    public void ManyPicturesOfLinks_GoOnlyAsFastAsTheyAreTaken()
    {
        const int count = 150;
        var a = Peer("Many");
        var ids = Enumerable.Range(0, count).Select(i => a.Node.SendText("https://example.com/" + i)!.Id).ToList();
        foreach (var id in ids) Assert.True(a.Node.SetLinkPicture(id, Jpeg(Wire.MaxLinkPicture)));
        using var peer = Member(a);
        peer.Send(WireJson.Inventory(ids.Select(id => new InvEntry(id, Clock.NowMs(), 0)), []));
        Until(() => a.Node.QueuedFor(peer.Id) > 0, "on their way");
        Assert.InRange(a.Node.QueuedFor(peer.Id), 1, NearclipNode.BacklogBytes + 2 * Wire.MaxLinkPicture);
        var got = Enumerable.Range(0, count).Select(_ => WireJson.Str(peer.Next("linkpic"), "id")!).ToList();
        Assert.Equal(ids, got);
    }

    /// <summary>A restored link that was deleted elsewhere goes on under a new id, with its picture.</summary>
    [Fact]
    public void ARenewedLink_TakesItsPictureAndKeywordsAlong()
    {
        var a = Peer("Old");
        var link = a.Node.SendText("https://example.com/a")!.Id;
        a.Node.SetKeywords([link], ["trip"]);
        Until(() => Find(a, link).Pinned, "pinned");
        var file = Backup(a);
        var b = Peer("New");
        Assert.Equal(1, Restore(b, file).Added);
        var picture = Jpeg(1000);
        Assert.True(b.Node.SetLinkPicture(link, picture));
        using var peer = Member(b);
        using var other = Member(b);
        peer.Send(WireJson.Inventory([], [new IdTs(link, Clock.NowMs() - 60_000)]));
        peer.Sync();
        var renewed = Assert.Single(b.Node.Snapshot().History);
        Assert.NotEqual(link, renewed.Id);
        Assert.Equal(("trip", true, Hex.Encode(SHA256.HashData(picture))), (string.Join('|', renewed.Keywords), renewed.Pinned, renewed.LinkPicture));
        Assert.Equal(picture, b.Node.ReadBlob(renewed.Id));
        Assert.False(File.Exists(BlobPath(b, link)));
        Assert.Equal("trip", Words(WireJson.Prop(other.Next("clip"), "keywords")!.Value));
        Assert.Equal(renewed.Id, WireJson.Str(other.Next("linkpic"), "id"));
    }

    // ---------------------------------------------------------------- what is on the disk

    [Fact]
    public void FilesWithoutAnItem_GoAtTheStart_AndADamagedOneIsJustMissing()
    {
        var a = Peer("Files");
        var link = a.Node.SendText("https://example.com/a")!.Id;
        var image = a.Node.SendImage(NcCrypto.Random(500), "image/png")!.Id;
        var text = a.Node.SendText(new string('x', 300_000), html: "<b>x</b>")!.Id;
        Assert.True(a.Node.SetLinkPicture(link, Jpeg(1000)));
        a.Node.Dispose();
        var folder = Path.Combine(a.Dir, "blobs");
        foreach (var ending in new[] { ".bin", ".txt", ".fmt" }) File.Copy(BlobPath(a, image), Path.Combine(folder, Ids.New() + ending));
        var damaged = File.ReadAllBytes(BlobPath(a, link));
        damaged[^1] ^= 1;
        File.WriteAllBytes(BlobPath(a, link), damaged);
        a.Restart();
        Assert.Equal(new[] { link + ".bin", image + ".bin", text + ".txt", text + ".fmt" }.Order(), Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order());
        Assert.Null(a.Node.ReadBlob(link));
        Assert.NotNull(a.Node.ReadBlob(image));
        Assert.Equal((300_000, "<b>x</b>"), a.Node.WithFormats(Find(a, text)).Clip is var clip ? (clip.Text!.Length, clip.Html) : default);
        // A device that asks for the link gets it without the picture.
        using var peer = Member(a);
        peer.Send(WireJson.Want([link]));
        Assert.Equal(["clip", "pong"], peer.Sync().Select(m => WireJson.Str(m, "t")));
    }
}
