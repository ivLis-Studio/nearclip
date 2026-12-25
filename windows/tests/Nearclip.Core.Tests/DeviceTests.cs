using System.Text;
using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>PROTOCOL.md §13 with real engines on localhost: opening links, battery levels, text in images, photos without
/// their location and the connection check.</summary>
public sealed class DeviceTests : IDisposable
{
    readonly List<TestPeer> _peers = [];

    TestPeer Peer(string name, FakeClock? clock = null, IDiscovery? discovery = null, string platform = "cli")
    {
        var p = new TestPeer(name, clock: clock, discovery: discovery, platform: platform);
        _peers.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _peers) p.Dispose();
    }

    static StoredClip? Find(TestPeer p, string id) => p.Node.Snapshot().History.FirstOrDefault(c => c.Id == id);

    static List<JsonElement> OfType(IEnumerable<JsonElement> messages, string type) => messages.Where(m => WireJson.Str(m, "t") == type).ToList();

    // ---------------------------------------------------------------- §13.2

    [Theory]
    [InlineData("https://example.com/article?id=1&q=a%20b#part", true)]
    [InlineData("HTTP://example.com", true)]
    [InlineData("https://예제.한국/경로", true)]
    [InlineData("https://user@example.com:8443/", true)]
    [InlineData("tel:+82105550123", true)]
    [InlineData("tel:*#1", true)]
    [InlineData("tel:12", false)]
    [InlineData("tel:123456789012345678901", false)]
    [InlineData("tel:010 1234", false)]
    [InlineData("tel:1;2", false)]
    [InlineData("https://", false)]
    [InlineData("https:///path", false)]
    [InlineData("https://?q", false)]
    [InlineData("https://:80/", false)]
    [InlineData("https:example.com", false)]
    [InlineData("https://example.com/a b", false)]
    [InlineData("https://example.com/\n", false)]
    [InlineData("https://example.com/\u0001", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("nearclip://pair?v=1", false)]
    [InlineData("example.com", false)]
    [InlineData("", false)]
    public void OnlyWebLinksAndCallsAreOpened(string url, bool valid) => Assert.Equal(valid, NearclipNode.IsOpenable(url));

    [Fact]
    public async Task OpenLink_TheAnswerReachesTheSender_AndNothingIsStored()
    {
        var a = Peer("Asker");
        var b = Peer("Opener");
        Assert.False(a.Node.SupportsOpen(b.Id));
        Pair(a, b);
        Assert.True(a.Node.SupportsOpen(b.Id));
        const string link = "https://example.com/기사?q=a%20b";
        foreach (var answer in new[] { OpenResult.Opened, OpenResult.Tap, OpenResult.Failed })
        {
            b.Mark();
            var asked = a.Node.OpenLinkAsync(link, b.Id);
            var request = b.Wait<NodeEvent.OpenRequest>("request");
            Assert.Equal((link, a.Id), (request.Url, request.From));
            Assert.False(asked.IsCompleted);
            b.Node.AnswerOpen(request.Id, answer);
            Assert.Equal(answer, await asked);
        }
        Assert.Empty(a.Node.Snapshot().History);
        Assert.Empty(b.Node.Snapshot().History);

        // Refused by the engine, without the app hearing of it.
        b.Mark();
        b.Node.SetOpensLinks(false);
        Assert.Equal(OpenResult.Refused, await a.Node.OpenLinkAsync(link, b.Id));
        b.Node.SetOpensLinks(true);
        b.Node.SetPolicy(a.Id, new SyncPolicy(Receive: false));
        Assert.Equal(OpenResult.Refused, await a.Node.OpenLinkAsync(link, b.Id));
        b.Node.SetPolicy(a.Id, new SyncPolicy());
        Assert.Equal(OpenResult.Refused, await a.Node.OpenLinkAsync("tel:+82105550123", b.Id));
        Assert.False(b.Saw<NodeEvent.OpenRequest>());

        // Not even asked: no web link, sending to that device is off, or not connected.
        Assert.Equal(OpenResult.Failed, await a.Node.OpenLinkAsync("file:///etc/passwd", b.Id));
        a.Node.SetPolicy(b.Id, new SyncPolicy(Send: false));
        Assert.Equal(OpenResult.Failed, await a.Node.OpenLinkAsync(link, b.Id));
        a.Node.SetPolicy(b.Id, new SyncPolicy());
        a.Mark();
        b.Node.Stop();
        a.Wait<NodeEvent.PeerDown>("b offline", e => e.Id == b.Id);
        Assert.False(a.Node.SupportsOpen(b.Id));
        Assert.Equal(OpenResult.Failed, await a.Node.OpenLinkAsync(link, b.Id));
    }

    [Fact]
    public async Task OpenLink_PhonesTakeCalls()
    {
        var a = Peer("Computer");
        var b = Peer("Phone", platform: "android");
        Pair(a, b);
        var asked = a.Node.OpenLinkAsync("tel:+82105550123", b.Id);
        var request = b.Wait<NodeEvent.OpenRequest>("call");
        Assert.Equal("tel:+82105550123", request.Url);
        b.Node.AnswerOpen(request.Id, OpenResult.Opened);
        Assert.Equal(OpenResult.Opened, await asked);
    }

    [Fact]
    public async Task OpenLink_FailsWithoutAnAnswer()
    {
        var a = Peer("Unanswered");
        using (var older = new ScriptedMember(a, features: false))
        {
            older.Next("inv");
            Assert.False(a.Node.SupportsOpen(older.Id));
            Assert.Equal(OpenResult.Failed, await a.Node.OpenLinkAsync("https://example.com", older.Id));
            Assert.Empty(OfType(older.Sync(), "open"));
        }
        using var peer = new ScriptedMember(a, features: true);
        peer.Next("inv");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(OpenResult.Failed, await a.Node.OpenLinkAsync("https://example.com", peer.Id));
        Assert.InRange(watch.Elapsed.TotalSeconds, 4.5, 8);
        // Too late: this answer belongs to nothing any more, and one with an unknown value is a failure.
        peer.Send(WireJson.OpenAnswer(WireJson.Str(peer.Next("open"), "id")!, OpenResult.Opened));
        var asked = a.Node.OpenLinkAsync("https://example.com", peer.Id);
        var message = peer.Next("open");
        Assert.Equal(("https://example.com", 0L), (WireJson.Str(message, "url"), WireJson.Long(message, "ageMs")));
        peer.Send($$"""{"t":"open_result","id":"{{WireJson.Str(message, "id")}}","result":"later"}""");
        Assert.Equal(OpenResult.Failed, await asked);
        // The session closes while the answer is still due.
        asked = a.Node.OpenLinkAsync("https://example.com", peer.Id);
        peer.Next("open");
        watch.Restart();
        peer.Dispose();
        Assert.Equal(OpenResult.Failed, await asked);
        Assert.True(watch.Elapsed.TotalSeconds < 3, "waited for the timeout");
    }

    [Fact]
    public void OpenRequests_AreAnsweredOnce_AndLimited()
    {
        var clock = new FakeClock();
        var a = Peer("Asked", clock);
        var peer = new ScriptedMember(a, features: true);
        peer.Next("inv");
        string Try(string url, long age = 0, string? id = null)
        {
            peer.Send(WireJson.Open(id ?? Ids.New(), url, age));
            return WireJson.Str(peer.Next("open_result"), "result")!;
        }

        // Repeated before the app answered: still one request and one answer. Afterwards: the same answer again.
        var id = Ids.New();
        peer.Send(WireJson.Open(id, "https://example.com", 0));
        peer.Send(WireJson.Open(id.ToUpperInvariant(), "https://example.com", 0));
        Assert.Empty(OfType(peer.Sync(), "open_result"));
        Assert.Equal(id, a.Wait<NodeEvent.OpenRequest>("request").Id);
        a.Mark();
        a.Node.AnswerOpen(id, OpenResult.Tap);
        Assert.Equal("tap", WireJson.Str(peer.Next("open_result"), "result"));
        a.Node.AnswerOpen(id, OpenResult.Opened);
        Assert.Equal("tap", Try("https://example.com", id: id));
        // Also after the device was gone for a moment.
        peer.Dispose();
        a.Wait<NodeEvent.PeerDown>("gone");
        using var asker = peer = new ScriptedMember(a, features: true, peer.Id);
        peer.Next("inv");
        Assert.Equal("tap", Try("https://example.com", id: id));
        Assert.False(a.Saw<NodeEvent.OpenRequest>());

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("refused", Try("https://example.com/" + new string('a', Wire.MaxOpenUrl)));
        Assert.Equal("refused", Try("javascript:alert(1)"));
        Assert.Equal("refused", Try("https://example.com", age: 60_001));
        asker.Send("""{"t":"open","id":"not an id","url":"https://example.com"}""");
        asker.Send($$"""{"t":"open","id":"{{Ids.New()}}","url":5}""");
        Assert.Equal("refused", WireJson.Str(asker.Next("open_result"), "result"));
        Assert.False(a.Saw<NodeEvent.OpenRequest>());
        // Four asked within this minute: six more are passed on, the next one is not.
        var requests = Enumerable.Range(0, 6).Select(_ => Ids.New()).ToList();
        foreach (var request in requests) asker.Send(WireJson.Open(request, "https://example.com", 60_000));
        asker.Sync();
        foreach (var request in requests) a.Wait<NodeEvent.OpenRequest>("within the limit", e => e.Id == request);
        Assert.Equal("refused", Try("https://example.com"));
        // Every request counts, also a refused one. A minute later it is allowed again.
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal("refused", Try("https://example.com"));
        clock.Advance(TimeSpan.FromSeconds(60));
        a.Mark();
        asker.Send(WireJson.Open(Ids.New(), "https://example.com", 0));
        a.Wait<NodeEvent.OpenRequest>("a minute later");
        // Ten minutes later the id is forgotten.
        clock.Advance(TimeSpan.FromMinutes(10));
        a.Mark();
        asker.Send(WireJson.Open(id, "https://example.com", 0));
        a.Wait<NodeEvent.OpenRequest>("asked anew", e => e.Id == id);
    }

    // ---------------------------------------------------------------- §13.3

    [Fact]
    public void Battery_IsSentWhenItChangedEnough_AndAtMostOnceAMinute()
    {
        var clock = new FakeClock();
        var a = Peer("Laptop", clock);
        using var older = new ScriptedMember(a, features: false);
        using var peer = new ScriptedMember(a, features: true);
        older.Next("inv");
        Assert.Empty(OfType(peer.Sync(), "status")); // no battery, nothing to say
        (long?, bool?) Read(JsonElement m) => (WireJson.Long(m, "battery"), WireJson.Bool(m, "charging"));
        a.Node.SetBattery(82, false);
        Assert.Equal((82, false), Read(peer.Next("status")));
        a.Node.SetBattery(78, false);
        clock.Advance(TimeSpan.FromMinutes(2));
        Thread.Sleep(1200);
        Assert.Empty(OfType(peer.Sync(), "status")); // moved by 4
        a.Node.SetBattery(77, false);
        Assert.Equal((77, false), Read(peer.Next("status")));
        // Within the minute: sent when it is over, once, with the latest values.
        a.Node.SetBattery(77, true);
        a.Node.SetBattery(79, true);
        Assert.Empty(OfType(peer.Sync(), "status"));
        clock.Advance(TimeSpan.FromSeconds(50));
        Thread.Sleep(1200);
        Assert.Empty(OfType(peer.Sync(), "status"));
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal((79, true), Read(peer.Next("status", 5)));
        // Back to where it was before the minute was over: nothing to send.
        a.Node.SetBattery(79, false);
        a.Node.SetBattery(79, true);
        peer.Sync();
        clock.Advance(TimeSpan.FromSeconds(61));
        Thread.Sleep(1200);
        Assert.Empty(OfType(peer.Sync(), "status"));
        // A new session starts with the current level.
        a.Node.SetBattery(80, true);
        using (var next = new ScriptedMember(a, features: true)) Assert.Equal((80, true), Read(next.Next("status")));
        a.Node.SetBattery(null, false);
        using (var next = new ScriptedMember(a, features: true))
        {
            next.Next("inv");
            Assert.Empty(OfType(next.Sync(), "status"));
        }
        Assert.Empty(OfType(older.Sync(), "status"));
    }

    [Fact]
    public void Battery_OfAnotherDevice_IsKnownWhileItIsConnected()
    {
        var a = Peer("Watcher");
        using (var older = new ScriptedMember(a, features: false))
        {
            older.Send(WireJson.Status(new BatteryStatus(50, false))); // never advertised status1
            older.Sync();
        }
        using (var peer = new ScriptedMember(a, features: true))
        {
            foreach (var bad in new[] { "101", "-1", "\"50\"", "null", "1e99" }) peer.Send($$"""{"t":"status","battery":{{bad}},"charging":true}""");
            peer.Sync();
            Assert.False(a.Saw<NodeEvent.PeerStatus>());
            peer.Send(WireJson.Status(new BatteryStatus(35, true)));
            Assert.Equal(new BatteryStatus(35, true), a.Wait<NodeEvent.PeerStatus>("level", e => e.Id == peer.Id).Battery);
            Assert.Equal(new BatteryStatus(35, true), a.Node.Snapshot().Batteries[peer.Id]);
            a.Mark();
        }
        Assert.Null(a.Wait<NodeEvent.PeerStatus>("gone with the session").Battery);
        Assert.Empty(a.Node.Snapshot().Batteries);
    }

    // ---------------------------------------------------------------- §13.4

    [Fact]
    public void ImageText_IsNormalized_AndNeverHoldsAnythingSensitive()
    {
        Assert.Equal("Invoice\nTotal 42,000원\n\nend", NearclipNode.NormalizeImageText("Invoice\r\nTotal 42,000원\r\rend"));
        Assert.Equal(new string('가', 2730), NearclipNode.NormalizeImageText(new string('가', 5000)));
        Assert.Equal("", NearclipNode.NormalizeImageText("Card\r4242 4242 4242 4242\rJunseo"));
        // Too long to be checked as a whole, and beyond what is kept.
        Assert.Equal("", NearclipNode.NormalizeImageText(new string('x', 9000) + "\n4242 4242 4242 4242"));
        Assert.Equal("", NearclipNode.NormalizeImageText("4242 4242 4242 4242 " + new string('x', 9000)));
        Assert.Equal("", NearclipNode.NormalizeImageText(""));
    }

    [Fact]
    public void ImageText_TravelsWithTheImage_ThroughTheMesh_AndIsKept()
    {
        var a = Peer("Reader A");
        var b = Peer("Middle B");
        var c = Peer("Phone C");
        Pair(a, b);
        Pair(b, c);
        var text = a.Node.SendText("not an image")!;
        var first = a.Node.SendImage(NcCrypto.Random(5000), "image/png")!;
        var second = a.Node.SendImage(NcCrypto.Random(5000), "image/png")!;
        foreach (var p in new[] { b, c }) p.Wait<NodeEvent.ClipAdded>("image", e => e.Clip.Id == second.Id);
        Assert.Equal([second.Id, first.Id], a.Node.ImagesWithoutText(10).Select(x => x.Id));
        Assert.Equal(second.Id, Assert.Single(a.Node.ImagesWithoutText(1)).Id);

        Assert.True(a.Node.StoreImageText("Invoice 113\r\nTotal", id: first.Id));
        Assert.Equal("Invoice 113\nTotal", a.Wait<NodeEvent.ClipUpdated>("own result", e => e.Clip.Id == first.Id).Clip.ImageText);
        Assert.Equal("Invoice 113\nTotal", c.Wait<NodeEvent.ClipUpdated>("result", e => e.Clip.Id == first.Id).Clip.ImageText);
        // The first result stays, wherever another one comes from.
        Assert.False(a.Node.StoreImageText("something else", id: first.Id));
        Assert.False(a.Node.StoreImageText("text", id: text.Id));
        Assert.False(a.Node.StoreImageText("text", id: Ids.New()));
        Assert.False(c.Node.StoreImageText("something else", id: first.Id));
        Assert.True(c.Node.StoreImageText("4242 4242 4242 4242", id: second.Id));
        Assert.Equal("", a.Wait<NodeEvent.ClipUpdated>("empty result", e => e.Clip.Id == second.Id).Clip.ImageText);
        Assert.Empty(a.Node.ImagesWithoutText(10));
        Until(() => Find(b, second.Id)?.ImageText == "", "stored in between");

        // A pin keeps it, a restart too.
        c.Node.SetPinned(first.Id, true);
        Until(() => Find(c, first.Id) is { Pinned: true, ImageText: "Invoice 113\nTotal" }, "pinned");
        c.Restart();
        Assert.Equal("Invoice 113\nTotal", Find(c, first.Id)!.ImageText);
        Assert.Equal("", Find(c, second.Id)!.ImageText);

        // Another device may read more languages: a text takes the place of an empty result.
        Until(() => c.Node.Snapshot().Online.Count > 0, "connected again");
        Assert.False(b.Node.StoreImageText("", id: second.Id));
        Assert.True(a.Node.StoreImageText("搭乗券", id: second.Id));
        Until(() => Find(b, second.Id)?.ImageText == "搭乗券" && Find(c, second.Id)?.ImageText == "搭乗券", "a text instead of nothing");
        Assert.False(c.Node.StoreImageText("another", id: second.Id));
    }

    [Fact]
    public void ImageText_ReachesADeviceThatWasAway_AndOnlyThoseThatMayHaveTheImage()
    {
        var a = Peer("Images A");
        var image = a.Node.SendImage(NcCrypto.Random(3000), "image/png")!;
        var plain = a.Node.SendImage(NcCrypto.Random(3000), "image/png")!;
        Assert.True(a.Node.StoreImageText("known", id: image.Id));
        using var older = new ScriptedMember(a, features: false);
        var listed = WireJson.Arr(older.Next("inv"), "clips").ToList();
        Assert.Equal(2, listed.Count);
        Assert.All(listed, x => Assert.Null(WireJson.Prop(x, "txt")));

        using var peer = new ScriptedMember(a, features: true);
        var entries = WireJson.Arr(peer.Next("inv"), "clips").ToDictionary(x => WireJson.Str(x, "id")!, x => WireJson.Bool(x, "txt"));
        Assert.True(entries[image.Id]);
        Assert.Null(entries[plain.Id]);
        // Requested: the image, and its text behind it.
        peer.Send(WireJson.Want([image.Id]));
        var sent = peer.Next("imgtext");
        var item = Assert.Single(WireJson.Arr(sent, "items"));
        Assert.Equal((image.Id, "known"), (WireJson.Str(item, "id"), WireJson.Str(item, "text")));
        // Listed without txt, however often: sent once. Listed with txt, or unknown here: not sent.
        var now = Clock.NowMs();
        peer.Send(WireJson.Inventory([new InvEntry(image.Id, now, 0), new InvEntry(image.Id, now, 0), new InvEntry(plain.Id, now, 0), new InvEntry(Ids.New(), now, 0)], []));
        Assert.Single(WireJson.Arr(peer.Next("imgtext"), "items"));
        peer.Send(WireJson.Inventory([new InvEntry(image.Id, now, 0, Read: true)], []));
        Assert.Empty(OfType(peer.Sync(), "imgtext"));

        // An image for one device only.
        var secret = a.Node.SendImage(NcCrypto.Random(3000), "image/png", recipient: peer.Id)!;
        using var third = new ScriptedMember(a, features: true);
        third.Next("inv");
        Assert.True(a.Node.StoreImageText("for one", id: secret.Id));
        Assert.Equal(secret.Id, WireJson.Str(WireJson.Arr(peer.Next("imgtext"), "items").Single(), "id"));
        Assert.Empty(OfType(third.Sync(), "imgtext"));
        Assert.Empty(OfType(older.Sync(), "imgtext"));
    }

    [Fact]
    public void ImageText_FromOtherDevices_IsChecked()
    {
        var a = Peer("Careful");
        using var peer = new ScriptedMember(a, features: true);
        using var other = new ScriptedMember(a, features: true);
        using var older = new ScriptedMember(a, features: false);
        foreach (var p in new[] { peer, other, older }) p.Next("inv");
        var ids = Enumerable.Range(0, 52).Select(_ => a.Node.SendImage(NcCrypto.Random(100), "image/png")!.Id).ToList();
        var text = a.Node.SendText("a text")!;
        void Tell(ScriptedMember from, params (string, string)[] items)
        {
            from.Send(WireJson.ImageText(items));
            from.Sync();
        }
        string? Known(int i) => Find(a, ids[i])!.ImageText;
        a.Mark();
        Tell(older, (ids[0], "never advertised imgtext1"));
        Tell(peer, (ids[0], new string('x', Wire.MaxImageText + 1)), (text.Id, "x"), (Ids.New(), "x"), ("../x", "x"));
        peer.Send($$"""{"t":"imgtext","items":[5,null,{"id":"{{ids[0]}}"},{"id":"{{ids[0]}}","text":7},{"text":"x"}]}""");
        peer.Send("""{"t":"imgtext","items":"x"}""");
        peer.Sync();
        Assert.False(a.Saw<NodeEvent.ClipUpdated>());
        other.Sync();
        // What a careless device lets through is dropped here, and what is dropped goes on empty.
        Tell(peer, (ids[0], "Card 4242 4242 4242 4242"), (ids[1], "fine\r\nhere"));
        Assert.Equal(("", "fine\nhere"), (Known(0), Known(1)));
        Assert.Equal(["", "fine\nhere"], WireJson.Arr(other.Next("imgtext"), "items").Select(x => WireJson.Str(x, "text")));
        Tell(other, (ids[1], "replaced"));
        Assert.Equal("fine\nhere", Known(1));
        // At most 50 items count, and a longer list goes on in parts of 50.
        peer.Send(WireJson.ImageText(ids.Skip(1).Select(id => (id, "many"))));
        peer.Sync();
        Assert.Equal("many", Known(50));
        Assert.Null(Known(51));
        Assert.True(a.Node.StoreImageText("last", id: ids[51]));
        using var late = new ScriptedMember(a, features: true);
        late.Send(WireJson.Inventory(ids.Select(id => new InvEntry(id, Clock.NowMs(), 0)), []));
        Assert.Equal([50, 2], new[] { late.Next("imgtext"), late.Next("imgtext") }.Select(m => WireJson.Arr(m, "items").Count()));
    }

    [Fact]
    public void ImageText_TurnedOff_IsForgottenAndIgnored()
    {
        var a = Peer("Off");
        var image = a.Node.SendImage(NcCrypto.Random(3000), "image/png")!;
        var other = a.Node.SendImage(NcCrypto.Random(3000), "image/png")!;
        Assert.True(a.Node.StoreImageText("known", id: image.Id));
        using var peer = new ScriptedMember(a, features: true);
        Assert.Contains("imgtext1", WireJson.Arr(peer.Next("welcome"), "features").Select(x => x.GetString()));
        a.Mark();
        a.Node.SetReadsImageText(false);
        a.Wait<NodeEvent.ClipUpdated>("forgotten", e => e.Clip.Id == image.Id && e.Clip.ImageText is null);
        Assert.Empty(a.Node.ImagesWithoutText(10));
        Assert.False(a.Node.StoreImageText("again", id: image.Id));
        peer.Send(WireJson.ImageText([(other.Id, "from elsewhere")]));
        peer.Sync();
        Assert.Null(Find(a, other.Id)!.ImageText);
        using (var next = new ScriptedMember(a, features: true))
        {
            var features = WireJson.Arr(next.Next("welcome"), "features").Select(x => x.GetString()).ToList();
            Assert.DoesNotContain("imgtext1", features);
            Assert.Contains("open1", features);
        }
        a.Node.SetReadsImageText(true);
        Assert.Equal(2, a.Node.ImagesWithoutText(10).Count);
        a.Restart();
        Assert.Null(Find(a, image.Id)!.ImageText);
    }

    // ---------------------------------------------------------------- §13.5

    [Fact]
    public void Photos_GoWithoutTheirLocation_AsClipsAndAsFiles()
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "image-location-vectors.json")));
        var vector = doc.RootElement.GetProperty("cases").EnumerateArray().First(c => c.GetProperty("name").GetString() == "jpeg exif big endian");
        var photo = Convert.FromBase64String(vector.GetProperty("in").GetString()!);
        var clean = Convert.FromBase64String(vector.GetProperty("out").GetString()!);
        static string Sha(byte[] data) => Hex.Encode(NcCrypto.Sha256(data));
        var a = Peer("Camera");
        var b = Peer("Album");
        Pair(a, b);
        var sent = a.Node.SendImage(photo, "image/jpeg", 10, 10)!;
        Assert.Equal((clean.Length, Sha(clean)), (sent.Clip.Size, sent.Clip.Sha));
        Assert.Equal(clean, a.Node.ReadBlob(sent.Id));
        b.Wait<NodeEvent.ClipAdded>("photo", e => e.Clip.Id == sent.Id);
        Assert.Equal(clean, b.Node.ReadBlob(sent.Id));
        Assert.Equal(clean, a.Node.ReadBlob(a.Node.AddLocalOnly("image", null, photo, "image/jpeg")!.Id));
        // Too large for a clip: a file without the location. A file the user picked stays as it is.
        a.Node.QueueImage(photo, "Nearclip.jpg", b.Id);
        a.Node.QueueFile(new MemoryStream(photo), "original.jpg", b.Id);
        Until(() => b.Node.FileTransfers().Count(f => f.Status == "completed") == 2, "files");
        var files = b.Node.FileTransfers().ToDictionary(f => f.Name, f => f.Sha);
        Assert.Equal((Sha(clean), Sha(photo)), (files["Nearclip.jpg"], files["original.jpg"]));

        a.Node.SetRemovesPhotoLocation(false);
        Assert.Equal(Sha(photo), a.Node.SendImage(photo, "image/jpeg")!.Clip.Sha);
        a.Node.QueueImage(photo, "with.jpg", b.Id);
        Until(() => b.Node.FileTransfers().Any(f => f.Name == "with.jpg" && f.Sha == Sha(photo)), "unchanged file");
    }

    // ---------------------------------------------------------------- §13.6

    [Fact]
    public async Task ConnectionCheck_NamesWhatKeepsEachDeviceAway()
    {
        var discovery = new FakeDiscovery();
        var a = Peer("Checker", discovery: discovery);
        Assert.Empty(await a.Node.CheckConnectionsAsync());
        var peers = new[] { "Connected", "Back again", "Blocked", "Missing", "Other key" }.Select(name => Peer(name)).ToList();
        foreach (var p in peers) Pair(a, p);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.All(await a.Node.CheckConnectionsAsync(), m => Assert.Equal((MemberState.Connected, PeerRoute.Lan), (m.State, m.Route)));
        Assert.True(watch.Elapsed.TotalSeconds < 2, "waited although all are connected");

        foreach (var p in peers.Skip(1))
        {
            a.Mark();
            p.Node.Stop();
            a.Wait<NodeEvent.PeerDown>("offline", e => e.Id == p.Id);
        }
        // One is back at an address only DNS-SD knows, one shows up but its port is closed, one answers with another key.
        var (back, blocked, mismatch) = (peers[1], peers[2], peers[4]);
        back.Restart();
        mismatch.Restart();
        mismatch.Node.LeaveGroup();
        mismatch.Wait<NodeEvent.Left>("left");
        DiscoveredService Service(TestPeer p, string tag, int port) => new(p.Name, new Dictionary<string, string>
        {
            ["v"] = "1", ["id"] = p.Id, ["nm"] = p.Name, ["pf"] = "cli", ["gt"] = tag,
        }, [new Endpoint("127.0.0.1", port)]);
        var group = a.Node.Snapshot().GroupTag;
        discovery.Publish(Service(back, group, back.Port), Service(blocked, group, 9), Service(mismatch, group, mismatch.Port));
        watch.Restart();
        var first = a.Node.CheckConnectionsAsync();
        var states = (await a.Node.CheckConnectionsAsync()).ToDictionary(m => m.Id, m => m.State);
        Assert.InRange(watch.Elapsed.TotalSeconds, 5, 9);
        Assert.Same(await first, await first);
        Assert.Equal([MemberState.Connected, MemberState.Connected, MemberState.Blocked, MemberState.Missing, MemberState.Pairing],
            peers.Select(p => states[p.Id]));

        // A removed device is not looked for. Paused, there is nothing to wait for.
        a.Node.RemoveMember(peers[3].Id);
        a.Node.SetPaused(true);
        watch.Restart();
        Assert.DoesNotContain(await a.Node.CheckConnectionsAsync(), m => m.Id == peers[3].Id);
        Assert.True(watch.Elapsed.TotalSeconds < 2, "waited although syncing is paused");
    }

    // ---------------------------------------------------------------- §13.7

    [Fact]
    public void NewestText_IsWhatTheUserCopiedLast()
    {
        var a = Peer("Newest");
        Assert.Null(a.Node.NewestText());
        a.Node.SendText("older");
        Thread.Sleep(5);
        a.Node.SendText("copied last");
        Thread.Sleep(5);
        a.Node.SaveSnippet("Today is {date}");
        a.Node.SendText("482915", otp: true);
        a.Node.SendText("4242 4242 4242 4242", detectSensitive: true);
        a.Node.SendImage(NcCrypto.Random(100), "image/png");
        Assert.Equal("copied last", a.Node.NewestText());
        a.Node.LeaveGroup();
        a.Wait<NodeEvent.Left>("left");
        Assert.Null(a.Node.NewestText());
    }
}
