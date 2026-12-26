using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>PROTOCOL.md §16.10 with real engines and bridges. In place of Bluetooth there are connections in memory that carry one value after another and can lose one.</summary>
public sealed class NearbyEngineTests : IDisposable
{
    /// <summary>The air between devices that have found each other.</summary>
    sealed class Air : IDisposable
    {
        readonly Dictionary<string, NearbyBridge> _bridges = [];
        readonly List<Call> _calls = [];

        /// <summary>The value with this number is lost on every connection.</summary>
        public int Loses { get; set; } = int.MaxValue;
        /// <summary>How long a value takes.</summary>
        public TimeSpan Pace { get; set; }
        /// <summary>Nothing arrives any more, and nobody hears of that.</summary>
        public bool IsOut { get; set; }
        /// <summary>The one that was called ends the connection, and the other one does not hear of it.</summary>
        public bool LosesGoodbyes { get; set; }
        /// <summary>Who answers in place of another one: without a tag nobody knows before who a device is.</summary>
        public ConcurrentDictionary<string, string> Mistaken { get; } = [];
        /// <summary>Who has heard whom a connection goes to.</summary>
        public ConcurrentQueue<(string Caller, string Member)> Met { get; } = [];
        public string? Wrong { get; private set; }
        public int Made { get { lock (_calls) return _calls.Count; } }
        public int Open { get { lock (_calls) return _calls.Count(c => !c.IsOver); } }
        /// <summary>Whether somebody still has a connection to this device. The system only says that somebody has gone when it was the last one.</summary>
        public bool IsThere(string caller, NearbyBridge device) { lock (_calls) return _calls.Any(c => !c.IsOver && c.Caller == caller && c.There == device); }

        public NearbyBridge Add(TestPeer p)
        {
            NearbyBridge? own = null;
            own = new NearbyBridge(p.Node, member =>
            {
                if (IsOut || !_bridges.TryGetValue(Mistaken.GetValueOrDefault(member, member), out var there)) return Task.FromResult<INearbyLink?>(null);
                var call = new Call(this, p.Id, own!, there);
                lock (_calls) _calls.Add(call);
                return Task.FromResult<INearbyLink?>(call);
            });
            return _bridges[p.Id] = own;
        }

        /// <param name="arrives">False: there is no connection to it any more.</param>
        public async Task<bool> CarryAsync(byte[] value, int number, int capacity, Func<byte[], bool> arrives)
        {
            if (value.Length < 2 || value.Length > capacity) Wrong = $"a value of {value.Length} bytes, and {capacity} fit";
            if (Pace > TimeSpan.Zero) await Task.Delay(Pace);
            return number == Loses || IsOut || arrives(value);
        }

        public void Dispose()
        {
            foreach (var bridge in _bridges.Values) bridge.Dispose();
        }
    }

    /// <summary>The end of the one that calls. Only that one can disconnect.</summary>
    sealed class Call(Air air, string caller, NearbyBridge here, NearbyBridge there) : INearbyLink
    {
        int _sent;
        public bool IsOver { get; private set; }
        public int Capacity => 182;
        public string Caller => caller;
        public NearbyBridge There => there;

        public Task<bool> SendAsync(byte[] value) =>
            IsOver ? Task.FromResult(false) : air.CarryAsync(value, ++_sent, Capacity, v => there.ReceivedFrom(caller, v, () => new Answer(air, this, here)));

        public void Met(string member) => air.Met.Enqueue((caller, member));

        public void Close()
        {
            IsOver = true;
            if (!air.IsOut && !air.IsThere(caller, there)) there.Left(caller);
        }
    }

    /// <summary>The end of the one that was called. It can only ask the other one to disconnect.</summary>
    sealed class Answer(Air air, Call call, NearbyBridge there) : INearbyLink
    {
        int _sent;
        public int Capacity => 509;

        public Task<bool> SendAsync(byte[] value) => call.IsOver ? Task.FromResult(false) : air.CarryAsync(value, ++_sent, Capacity, v =>
        {
            there.Received(call, v);
            return true;
        });

        public void Close()
        {
            if (!air.IsOut && !air.LosesGoodbyes) there.Received(call, NearbyValues.End);
        }
    }

    readonly List<TestPeer> _peers = [];
    readonly Air _air = new();

    TestPeer Peer(string name, FakeClock? clock = null, IDiscovery? discovery = null)
    {
        var p = new TestPeer(name, clock: clock, discovery: discovery, app: "1.9.0");
        _peers.Add(p);
        return p;
    }

    public void Dispose()
    {
        _air.Dispose();
        foreach (var p in _peers) p.Dispose();
        Assert.Null(_air.Wrong);
    }

    /// <summary>They share no network any more: since it started again each one listens where the others do not look for it, and has no address to tell them.</summary>
    static void Part(params TestPeer[] peers)
    {
        foreach (var p in peers)
        {
            p.Node.Dispose();
            p.HasNetwork = false;
        }
        foreach (var p in peers) p.Restart();
    }

    /// <summary>Two devices that know each other and share no network. The first one dials at once (§4.5).</summary>
    (TestPeer, TestPeer) Apart(IDiscovery? discovery = null)
    {
        var (a, b) = (Peer("Windows", discovery: discovery), Peer("Phone", discovery: discovery));
        Pair(a, b);
        Part(a, b);
        return string.CompareOrdinal(a.Id, b.Id) < 0 ? (a, b) : (b, a);
    }

    static PeerRoute? Route(TestPeer from, string to) => from.Node.Snapshot().Routes.TryGetValue(to, out var route) ? route : null;

    static void AreOn(PeerRoute? route, TestPeer a, TestPeer b) => Until(() => Route(a, b.Id) == route && Route(b, a.Id) == route, route?.ToString() ?? "apart", 30);

    /// <summary>Everything that was sent before has arrived.</summary>
    static void Settle(TestPeer a, TestPeer b)
    {
        foreach (var (from, to) in new[] { (a, b), (b, a), (a, b) })
        {
            var mark = from.Node.SendText("settled " + Ids.New())!;
            Until(() => to.Node.Has(mark.Id), "settled");
        }
    }

    // ---------------------------------------------------------------- two engines

    [Fact]
    public void WithoutANetwork_SmallThingsGo_AndTheRestFollowsOnTheNextOne()
    {
        var (a, b) = (Peer("Windows"), Peer("Phone"));
        Assert.Null(a.Node.PlanNearby());
        Pair(a, b);
        Assert.Empty(a.Node.PlanNearby()!.Missing);
        Part(a, b);
        var (plan, theirs) = (a.Node.PlanNearby()!, b.Node.PlanNearby()!);
        Assert.Equal([b.Id], plan.Missing);
        Assert.Equal(b.Id, plan.Members[theirs.Service][theirs.Tag]);
        var old = a.Node.SendText("copied while nobody was there")!;
        // Nothing happens without a bridge.
        a.Node.NoteNearby(b.Id);
        _air.Add(a);
        _air.Add(b);
        a.Node.NoteNearby(b.Id);
        a.Wait<NodeEvent.PeerUp>("connected over Bluetooth", e => e.Member.Id == b.Id && e.Route == PeerRoute.Nearby);
        b.Wait<NodeEvent.PeerUp>("connected over Bluetooth", e => e.Member.Id == a.Id && e.Route == PeerRoute.Nearby);
        Assert.Empty(a.Node.PlanNearby()!.Missing);
        Until(() => b.Node.Has(old.Id), "what was copied before");

        var text = b.Node.SendText(string.Concat(Enumerable.Repeat("가나다 ", 4000)))!;
        var got = a.Wait<NodeEvent.ClipAdded>("a long text", e => e.Clip.Id == text.Id);
        Assert.Equal((text.Clip.Text, true, true), (got.Clip.Clip.Text, got.Live, got.Apply));
        var (small, large) = (a.Node.SendImage(NcCrypto.Random(120_000), "image/png")!, a.Node.SendImage(NcCrypto.Random(300_000), "image/png")!);
        var file = Path.Combine(a.Dir, "notes.txt");
        File.WriteAllText(file, "a file");
        var sent = a.Node.QueueFile(file, b.Id);
        Until(() => b.Node.ReadBlob(small.Id) is { Length: 120_000 }, "a small image");
        Settle(a, b);
        Assert.False(b.Node.Has(large.Id));
        Assert.Empty(b.Node.FileTransfers());
        Assert.Equal("waiting", Assert.Single(a.Node.FileTransfers()).Status);

        // A network takes over, and everything that waited follows. The device was there all the time.
        b.Node.Connect("127.0.0.1", a.Port);
        AreOn(PeerRoute.Lan, a, b);
        a.Wait<NodeEvent.PeerUp>("the other way is shown", e => e.Member.Id == b.Id && e.Route == PeerRoute.Lan);
        b.Wait<NodeEvent.PeerUp>("the other way is shown", e => e.Member.Id == a.Id && e.Route == PeerRoute.Lan);
        Until(() => b.Node.Has(large.Id), "the large image");
        Until(() => b.Node.FileTransfers().Any(f => f.Id == sent && f.InLibrary), "the file");
        Until(() => _air.Open == 0, "nobody keeps the connection open");
        // The one that dials can hear that the old connection is over a moment before the new one stands.
        Assert.False(a.Saw<NodeEvent.PeerDown>());
    }

    [Fact]
    public void AMemberThatIsOnlyCloseBy_IsStillDialedOnNetworks()
    {
        var network = new FakeDiscovery();
        var (a, b) = Apart(network);
        _air.Add(a);
        _air.Add(b);
        a.Node.NoteNearby(b.Id);
        AreOn(PeerRoute.Nearby, a, b);
        // Seen again, nobody calls again.
        a.Node.NoteNearby(b.Id);
        b.Node.NoteNearby(a.Id);
        network.Publish(new DiscoveredService(b.Name, new Dictionary<string, string> { ["v"] = "1", ["id"] = b.Id, ["nm"] = b.Name, ["pf"] = "cli", ["gt"] = b.Node.CurrentTag },
            [new Endpoint("127.0.0.1", b.Port)]));
        AreOn(PeerRoute.Lan, a, b);
        Until(() => _air.Open == 0, "the connection over Bluetooth is over");
        Settle(a, b);
        Assert.Equal((1, 1, 1), (_air.Made, a.Node.MemberSessionCount(b.Id), b.Node.MemberSessionCount(a.Id)));
        Assert.False(b.Saw<NodeEvent.PeerDown>());
    }

    /// <summary>A router gives an address to another device after a while, and some programs for a VPN accept every connection that is made.</summary>
    [Fact]
    public void SomebodyElseAtTheAddressOfAMember_DoesNotKeepBluetoothWaiting()
    {
        var (a, b) = (Peer("Windows"), Peer("Phone"));
        Pair(a, b);
        // They take connections and say nothing.
        var others = new[] { a, b }.Select(p => new TcpListener(IPAddress.Loopback, p.Port)).ToList();
        Part(a, b);
        foreach (var other in others) other.Start();
        try
        {
            _air.Add(a);
            _air.Add(b);
            a.Node.NoteNearby(b.Id);
            b.Node.NoteNearby(a.Id);
            Until(() => Route(a, b.Id) == PeerRoute.Nearby && Route(b, a.Id) == PeerRoute.Nearby, "they are connected", 9);
        }
        finally
        {
            foreach (var other in others) other.Stop();
        }
    }

    [Fact]
    public void ANetwork_CountsMoreThanBluetooth_WhoeverHasTheSmallerId()
    {
        var a = Peer("Windows");
        var port = a.Node.SetNearby((9, "none"));
        foreach (var id in new[] { "00000000-0000-4000-8000-000000000001", "ffffffff-0000-4000-8000-000000000001" })
        {
            using var near = new ScriptedMember(a, features: true, id: id, port: port);
            Until(() => Route(a, id) == PeerRoute.Nearby, "over Bluetooth");
            using var lan = new ScriptedMember(a, features: true, id: id);
            Assert.Equal("duplicate", WireJson.Str(near.Rest()[^1], "reason"));
            Assert.Equal(PeerRoute.Lan, Route(a, id));
            using var late = new ScriptedMember(a, features: true, id: id, port: port);
            Assert.Equal("duplicate", WireJson.Str(late.Rest()[^1], "reason"));
            Assert.Equal(PeerRoute.Lan, Route(a, id));
            Assert.Equal([PeerRoute.Nearby, PeerRoute.Lan], a.All<NodeEvent.PeerUp>().Where(e => e.Member.Id == id).Select(e => e.Route));
            Assert.False(a.Saw<NodeEvent.PeerDown>(e => e.Id == id));
        }
    }

    /// <summary>A phone leaves the Wi-Fi, and the PC does not notice that.</summary>
    [Fact]
    public void ANetworkOnWhichNobodyAnswers_GivesWayToBluetooth()
    {
        var a = Peer("Windows");
        var port = a.Node.SetNearby((9, "none"));
        using var there = new ScriptedMember(a, features: true);
        using var gone = new ScriptedMember(a, features: true);
        foreach (var lan in new[] { there, gone })
        {
            using var near = new ScriptedMember(a, features: true, id: lan.Id, port: port);
            Assert.Equal("duplicate", WireJson.Str(near.Rest()[^1], "reason"));
        }
        there.Next("ping");
        there.Send(WireJson.Simple("pong"));
        var begin = Clock.Running;
        gone.Rest();
        Assert.InRange(Clock.Running - begin, TimeSpan.Zero, TimeSpan.FromSeconds(10));
        Until(() => Route(a, gone.Id) is null, "nobody is there");
        using var back = new ScriptedMember(a, features: true, id: gone.Id, port: port);
        Until(() => Route(a, gone.Id) == PeerRoute.Nearby, "over Bluetooth");
        Assert.Equal(PeerRoute.Lan, Route(a, there.Id));
    }

    [Fact]
    public void ALostValue_EndsTheConnection_AndTheNextOneHasAllOfIt()
    {
        var (a, b) = Apart();
        _air.Loses = 60;
        _air.Add(a);
        _air.Add(b);
        a.Node.NoteNearby(b.Id);
        AreOn(PeerRoute.Nearby, a, b);
        a.Mark();
        var text = a.Node.SendText(new string('x', 40_000))!;
        a.Wait<NodeEvent.PeerDown>("the connection is over", e => e.Id == b.Id);
        Assert.False(b.Node.Has(text.Id), "nothing is made of what came after it");
        _air.Loses = int.MaxValue;
        a.Node.NoteNearby(b.Id);
        Until(() => b.Find(text.Id)?.Clip.Text == text.Clip.Text, "the text", 30);
    }

    [Fact]
    public void WhenBothCall_OneConnectionStays()
    {
        var (a, b) = Apart();
        _air.Add(a);
        _air.Add(b);
        // The one with the greater id waits 3 s, and then both call.
        b.Node.NoteNearby(a.Id);
        Thread.Sleep(3000);
        a.Node.NoteNearby(b.Id);
        AreOn(PeerRoute.Nearby, a, b);
        Settle(a, b);
        Until(() => _air.Open == 1 && a.Node.MemberSessionCount(b.Id) == 1 && b.Node.MemberSessionCount(a.Id) == 1, "one of them stays");
        Settle(a, b);
    }

    [Fact]
    public void SeveralDevices_CallTheSameOne()
    {
        var (a, b, c) = (Peer("Windows"), Peer("Phone"), Peer("Tablet"));
        Pair(a, b);
        Pair(a, c);
        Until(() => b.Node.Snapshot().Members.Count == 3, "they know each other");
        Part(a, b, c);
        Assert.Equal(new[] { b.Id, c.Id }.Order(), a.Node.PlanNearby()!.Missing.Order());
        foreach (var p in new[] { a, b, c }) _air.Add(p);
        b.Node.NoteNearby(a.Id);
        c.Node.NoteNearby(a.Id);
        AreOn(PeerRoute.Nearby, a, b);
        AreOn(PeerRoute.Nearby, a, c);
        // The two do not see each other, so everything goes through the first one.
        var (one, two) = (b.Node.SendText(new string('b', 50_000))!, c.Node.SendText(new string('c', 50_000))!);
        foreach (var p in new[] { a, b, c }) Until(() => p.Find(one.Id)?.Clip.Text == one.Clip.Text && p.Find(two.Id)?.Clip.Text == two.Clip.Text, p.Name + " has both");
        Assert.Null(Route(b, c.Id));
    }

    [Fact]
    public void AnotherKeyOfTheGroup_ComesOverBluetooth_AndTheNamesChangeWithIt()
    {
        var (a, b, c) = (Peer("Windows"), Peer("Phone"), Peer("Lost phone"));
        Pair(a, b);
        Pair(a, c);
        Until(() => b.Node.Snapshot().Members.Count == 3, "they know each other");
        Part(a, b, c);
        c.Node.Dispose();
        _air.Add(a);
        _air.Add(b);
        a.Node.NoteNearby(b.Id);
        b.Node.NoteNearby(a.Id);
        AreOn(PeerRoute.Nearby, a, b);
        var (tag, before) = (a.Node.CurrentTag, a.Node.PlanNearby()!);
        a.Node.RemoveMember(c.Id);
        Until(() => a.Node.CurrentTag != tag && b.Node.CurrentTag == a.Node.CurrentTag, "the new key");
        AreOn(PeerRoute.Nearby, a, b);
        var (plan, theirs) = (a.Node.PlanNearby()!, b.Node.PlanNearby()!);
        Assert.NotEqual(before.Service, plan.Service);
        Assert.Equal((plan.Service, b.Id), (theirs.Service, plan.Members[theirs.Service][theirs.Tag]));
        Assert.All(plan.Members.Values, tags => Assert.Equal([b.Id], tags.Values));
    }

    [Fact]
    public void WhoeverAnswers_IsConnected_AndTheBridgeHearsWhoItIs()
    {
        var (a, b, c) = (Peer("Windows"), Peer("Phone"), Peer("Tablet"));
        Pair(a, b);
        Pair(a, c);
        Until(() => b.Node.Snapshot().Members.Count == 3, "they know each other");
        Part(a, b, c);
        _air.Add(a);
        _air.Add(b);
        _air.Mistaken[c.Id] = b.Id;
        a.Node.NoteNearby(c.Id);
        AreOn(PeerRoute.Nearby, a, b);
        // It is called again for the one that is still missing. The bridge hears that too, and the two are connected afterwards.
        Until(() => _air.Met.Count > 1, "called again", 30);
        Assert.All(_air.Met, met => Assert.Equal((a.Id, b.Id), met));
        Until(() => _air.Open == 1, "one connection stays");
        Settle(a, b);
        Assert.Null(Route(a, c.Id));
    }

    [Fact]
    public void WhilePaused_NobodyLooks()
    {
        var (a, b) = Apart();
        _air.Add(a);
        _air.Add(b);
        a.Node.NoteNearby(b.Id);
        AreOn(PeerRoute.Nearby, a, b);
        a.Node.SetPaused(true);
        AreOn(null, a, b);
        Assert.Null(a.Node.PlanNearby());
        Until(() => _air.Open == 0, "it has said goodbye");
        a.Node.SetPaused(false);
        Assert.Equal([b.Id], a.Node.PlanNearby()!.Missing);
        a.Node.NoteNearby(b.Id);
        AreOn(PeerRoute.Nearby, a, b);
    }

    // ---------------------------------------------------------------- what goes over it

    /// <summary>A member that is connected over Bluetooth, and whose messages the test reads.</summary>
    static ScriptedMember Near(TestPeer node) => new(node, features: true, app: "1.9.0", port: node.Node.SetNearby((9, "none")));

    static string? Type(JsonElement message) => WireJson.Str(message, "t");

    static List<string?> IdsOf(JsonElement inventory, string list) => inventory.GetProperty(list).EnumerateArray().Select(x => WireJson.Str(x, "id")).ToList();

    static List<JsonElement> ClipsOf(IEnumerable<JsonElement> messages) => messages.Where(m => Type(m) == "clip").Select(m => m.GetProperty("clip")).ToList();

    [Fact]
    public void AnInventory_ListsTheLastHour_AndNotMuchOfIt()
    {
        var clock = new FakeClock();
        var a = Peer("Windows", clock);
        var gone = a.Node.SendText("deleted long ago")!;
        a.Node.Delete([gone.Id]);
        Until(() => a.Node.IsTombstoned(gone.Id), "deleted");
        clock.Advance(TimeSpan.FromMinutes(61));
        var now = clock.Now;
        Clip Copied(double minutes, string text) => new(Ids.New(), now - (long)(minutes * 60_000), a.Id, "text", Text: text);
        var recent = Enumerable.Range(1, 25).Select(i => Copied(i, "text " + i)).ToList();
        var (most, tooMuch, old) = (Copied(0.6, new string('x', 200_000)), Copied(0.5, new string('가', 66_667)), Copied(61, "an hour ago"));
        a.Node.Fill([.. recent.Append(most).Append(tooMuch).Append(old).Select(c => (c, (byte[]?)null))]);
        a.Node.SetPinned(old.Id, true);
        var deleted = a.Node.SendText("deleted now")!;
        a.Node.Delete([deleted.Id]);
        Until(() => a.Node.IsTombstoned(deleted.Id) && a.Find(old.Id)!.Pinned, "deleted and pinned");

        using var phone = Near(a);
        var inventory = phone.Next("inv");
        Assert.Equal([most.Id, .. recent.Take(19).Select(c => c.Id)], IdsOf(inventory, "clips"));
        Assert.Equal([deleted.Id], IdsOf(inventory, "dels"));
        Assert.False(inventory.TryGetProperty("all", out _));
        // On a network it hears of the rest.
        using var lan = new ScriptedMember(a, features: true, app: "1.9.0");
        inventory = lan.Next("inv");
        Assert.Equal(28, inventory.GetProperty("clips").GetArrayLength());
        Assert.Equal(new[] { gone.Id, deleted.Id }.Order(), IdsOf(inventory, "dels").Order());
        Assert.NotNull(WireJson.Str(inventory, "all"));
    }

    [Fact]
    public void ACopy_GoesWhenItIsSmall_AndItsFormatsWhenAllOfItIs()
    {
        var a = Peer("Windows");
        using var phone = Near(a);
        phone.Next("inv");
        a.Node.AnnounceImage();
        var text = a.Node.SendText(new string('x', 200_000))!;
        a.Node.SendText(new string('x', 200_001));
        var image = a.Node.SendImage(NcCrypto.Random(200_000), "image/png")!;
        a.Node.SendImage(NcCrypto.Random(200_001), "image/png");
        var html = new string('h', 100_000);
        var rtf = new byte[74_990]; // 99,987 bytes on the way
        var (whole, bare) = (a.Node.SendText("thirteen char", html: html, rtf: rtf)!, a.Node.SendText("fourteen chars", html: html, rtf: rtf)!);
        var messages = phone.Sync();
        Assert.DoesNotContain(messages, m => Type(m) == "incoming");
        var clips = ClipsOf(messages);
        Assert.Equal([text.Id, image.Id, whole.Id, bare.Id], clips.Select(c => WireJson.Str(c, "id")));
        Assert.Equal((html, B64u.Encode(rtf)), (WireJson.Str(clips[2], "html"), WireJson.Str(clips[2], "rtf")));
        Assert.False(clips[3].TryGetProperty("html", out _) || clips[3].TryGetProperty("rtf", out _));
        Assert.Equal("fourteen chars", WireJson.Str(clips[3], "text"));
        // It keeps them itself, for its own clipboard and for the next network.
        Assert.Equal(html, a.Node.WithFormats(a.Find(bare.Id)!).Clip.Html);
    }

    [Fact]
    public void WhatIsPassedOn_IsNotOlderThanAnHour()
    {
        var a = Peer("Windows");
        using var phone = Near(a);
        using var mac = new ScriptedMember(a, features: true, app: "1.9.0");
        phone.Next("inv");
        mac.Next("inv");
        List<string> Pass(params (long Minutes, bool Live)[] copies)
        {
            var ids = new List<string>();
            foreach (var (minutes, live) in copies)
            {
                var clip = new Clip(Ids.New(), Clock.NowMs() - minutes * 60_000, mac.Id, "text", Text: $"{minutes} minutes ago");
                ids.Add(clip.Id);
                mac.Send(WireJson.ClipMessage(clip, live, minutes * 60_000, null));
            }
            mac.Sync();
            Assert.All(ids, id => Assert.True(a.Node.Has(id)));
            return ids;
        }
        var ids = Pass((61, false), (59, false), (600, false), (0, true), (61, true));
        Assert.Equal([ids[1], ids[3]], ClipsOf(phone.Sync()).Select(c => WireJson.Str(c, "id")));
        // Not even when it asks for it. The next one comes when it says that the last one is there.
        phone.Send(JsonSerializer.SerializeToUtf8Bytes(new { t = "want", ids }));
        Assert.Equal([ids[1]], ClipsOf(phone.Sync()).Select(c => WireJson.Str(c, "id")));
        phone.Send(WireJson.Simple("pong"));
        Assert.Equal([ids[3]], ClipsOf(phone.Sync()).Select(c => WireJson.Str(c, "id")));
        // What changes about an old one is small.
        a.Node.SetPinned(ids[0], true);
        Until(() => a.Find(ids[0])!.Pinned, "pinned");
        Assert.Equal(ids[0], WireJson.Str(phone.Next("pin").GetProperty("items")[0], "id"));
    }

    [Fact]
    public void FilesTheWholeHistoryAndPicturesOfLinks_WaitForANetwork()
    {
        var a = Peer("Windows");
        var link = a.Node.SendText("https://example.com/")!;
        Assert.True(a.Node.SetLinkPicture(link.Id, [0xFF, 0xD8, 0xFF, 0xE0, .. NcCrypto.Random(500)]));
        using var phone = Near(a);
        var inventory = phone.Next("inv");
        Assert.Equal([link.Id], IdsOf(inventory, "clips"));
        Assert.False(inventory.GetProperty("clips")[0].TryGetProperty("pic", out _));
        var file = Path.Combine(a.Dir, "notes.txt");
        File.WriteAllText(file, "a file");
        var (kept, cancelled) = (a.Node.QueueFile(file, phone.Id), a.Node.QueueFile(file, phone.Id));
        a.Node.CancelFile(cancelled);
        // Copied files are only for who can take them now.
        Assert.Empty(a.Node.OfferCopiedFiles([(file, "notes.txt")])!.Ids);
        phone.Send(JsonSerializer.SerializeToUtf8Bytes(new { t = "file_offer", id = Ids.New(), name = "theirs.txt", size = 3, sha = new string('0', 64) }));
        phone.Send(JsonSerializer.SerializeToUtf8Bytes(new { t = "want_days" }));
        phone.Send(JsonSerializer.SerializeToUtf8Bytes(new { t = "want", ids = new[] { link.Id }, mark = 1 }));
        phone.Send(JsonSerializer.SerializeToUtf8Bytes(new { t = "inv", clips = Array.Empty<object>(), dels = Array.Empty<object>(), all = "0000000000000000" }));
        Assert.False(a.Node.GetWholeHistory());
        Assert.Equal(["clip", "ping", "pong"], phone.Sync().Select(Type));
        Assert.Equal([kept], a.Node.FileTransfers().Where(f => !f.Terminal).Select(f => f.Id));
        Assert.DoesNotContain(a.Node.FileTransfers(), f => !f.Outgoing);
        // The next session on a network has all of it.
        using var lan = new ScriptedMember(a, features: true, id: phone.Id, app: "1.9.0");
        Assert.True(lan.Next("inv").GetProperty("clips")[0].GetProperty("pic").GetBoolean());
        Assert.Equal(new[] { kept, cancelled }.Order(), new[] { lan.Next("file_offer"), lan.Next("file_status") }.Select(m => WireJson.Str(m, "id")!).Order());
    }

    // ---------------------------------------------------------------- the bridge

    [Fact]
    public void ALongText_HasMoreTime_AndANetworkThatChangesDoesNotEndIt()
    {
        var a = Peer("Windows");
        using var phone = Near(a);
        using var mac = new ScriptedMember(a, features: true, app: "1.9.0");
        foreach (var member in new[] { phone, mac }) member.Next("inv");
        // From here on the phone sends one long frame, and the Mac nothing at all.
        var now = DateTime.UtcNow;
        void After(int seconds, Action<DateTime> happens, PeerRoute? near, PeerRoute? lan)
        {
            happens(now.AddSeconds(seconds));
            Until(() => Route(a, phone.Id) == near && Route(a, mac.Id) == lan, $"{near?.ToString() ?? "gone"} and {lan?.ToString() ?? "gone"} after {seconds} s", 5);
        }
        After(40, a.Node.TickSessions, PeerRoute.Nearby, PeerRoute.Lan);
        After(46, a.Node.TickSessions, PeerRoute.Nearby, null);
        using var again = new ScriptedMember(a, features: true, id: mac.Id, app: "1.9.0");
        again.Next("inv");
        After(60, a.Node.NetworkChanged, PeerRoute.Nearby, null);
        After(110, a.Node.TickSessions, PeerRoute.Nearby, null);
        After(121, a.Node.TickSessions, null, null);
    }

    [Fact]
    public void ANewCopy_DoesNotWaitForAllOfTheHistory()
    {
        var (a, b) = Apart();
        var images = Enumerable.Range(0, 5).Select(_ => a.Node.SendImage(NcCrypto.Random(100_000), "image/png")!).ToList();
        _air.Pace = TimeSpan.FromMilliseconds(1);
        _air.Add(a);
        _air.Add(b);
        a.Node.NoteNearby(b.Id);
        Until(() => images.Any(i => b.Node.Has(i.Id)), "the first image");
        var text = a.Node.SendText("copied now")!;
        Until(() => b.Node.Has(text.Id), "the new copy", 60);
        Assert.InRange(images.Count(i => b.Node.Has(i.Id)), 1, 3);
        Until(() => images.All(i => b.Node.Has(i.Id)), "all of them", 60);
    }

    [Fact]
    public async Task NobodyPairs_OverBluetooth()
    {
        var cancel = TestContext.Current.CancellationToken;
        var a = Peer("Windows");
        var port = a.Node.SetNearby((9, "none"));
        a.Node.CreateTicket();
        using var key = new KeyPair();
        foreach (var hello in new[] { WireJson.HelloPairCodeJoiner(Ids.New(), key.PublicX963, "Stranger", "cli"), WireJson.HelloPairQr(Ids.New(), key.PublicX963, NcCrypto.Random(16)) })
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync("127.0.0.1", port, cancel);
            await tcp.GetStream().WriteAsync(Framing.Encode(hello), cancel);
            var answer = await Framing.ReadAsync(tcp.GetStream(), cancel).WaitAsync(TimeSpan.FromSeconds(10), cancel);
            using var said = JsonDocument.Parse(answer!);
            Assert.Equal("bad_request", WireJson.Str(said.RootElement, "code"));
        }
        Assert.False(a.Saw<NodeEvent.PairPromptShown>());
    }

    [Fact]
    public async Task ARequest_NeedsTheWord_AndAMemberThatWasFound()
    {
        var cancel = TestContext.Current.CancellationToken;
        var (a, b) = Apart();
        _air.Add(a);
        _air.Add(b);
        var (port, token) = a.Node.NearbyBridgeAt!.Value;
        async Task<int> Ask(params string[] pieces)
        {
            using var tcp = new TcpClient { NoDelay = true };
            await tcp.ConnectAsync("127.0.0.1", port, cancel);
            foreach (var piece in pieces)
            {
                await tcp.GetStream().WriteAsync(Encoding.ASCII.GetBytes(piece), cancel);
                await Task.Delay(30, cancel);
            }
            var answer = new byte[1];
            return await tcp.GetStream().ReadAsync(answer, cancel) == 1 ? answer[0] : -1;
        }
        foreach (var request in new[] { $"NCBT1 wrong {b.Id}\n", $"NCTN1 {token} {b.Id}\n", $"NCBT1 {token}\n", $"NCBT1 {token} {b.Id} now\n", "\n", new string('x', 200) })
            Assert.Equal(1, await Ask(request));
        Assert.Equal(2, await Ask($"NCBT1 {token} {Ids.New()}\n"));
        Assert.Equal(0, _air.Made);
        Assert.Equal(0, await Ask($"NCBT1 {token} ", b.Id, "\n"));
        // It has hung up without a word.
        Until(() => _air is { Made: 1, Open: 0 }, "over");
    }

    [Fact]
    public void ADeviceThatComesBack_IsTaken_AlsoWhenNobodyHasNoticedThatItWasGone()
    {
        var (a, b) = Apart();
        var first = _air.Add(a);
        _air.Add(b);
        a.Node.NoteNearby(b.Id);
        AreOn(PeerRoute.Nearby, a, b);
        // Out of reach, and there it starts again. The one that was called hears nothing of that.
        _air.IsOut = true;
        first.Dispose();
        a.Restart();
        _air.IsOut = false;
        _air.Add(a);
        Assert.Equal(PeerRoute.Nearby, Route(b, a.Id));
        b.Mark();
        a.Node.NoteNearby(b.Id);
        b.Wait<NodeEvent.PeerDown>("the last connection is over", e => e.Id == a.Id);
        AreOn(PeerRoute.Nearby, a, b);
        Settle(a, b);
        Assert.Equal((2, 1), (_air.Made, _air.Open));
    }

    [Fact]
    public void WhoSaysNothingFor45Seconds_IsGone()
    {
        var (a, b) = Apart();
        _air.Add(a);
        var bridge = _air.Add(b);
        Assert.False(bridge.IsUsed);
        a.Node.NoteNearby(b.Id);
        AreOn(PeerRoute.Nearby, a, b);
        Settle(a, b);
        bridge.EndSilent(Clock.Running + TimeSpan.FromSeconds(40));
        Settle(a, b);
        Assert.True(bridge.IsUsed);
        bridge.EndSilent(Clock.Running + TimeSpan.FromSeconds(50));
        Assert.False(bridge.IsUsed);
        a.Wait<NodeEvent.PeerDown>("gone", e => e.Id == b.Id);
        b.Wait<NodeEvent.PeerDown>("gone", e => e.Id == a.Id);
        Assert.Equal(0, _air.Open);
    }

    [Fact]
    public void WhoHasNotHeardOfTheEnd_HearsOfItWithTheNextValue()
    {
        var (a, b) = Apart();
        _air.Add(a);
        var bridge = _air.Add(b);
        a.Node.NoteNearby(b.Id);
        AreOn(PeerRoute.Nearby, a, b);
        _air.LosesGoodbyes = true;
        bridge.EndSilent(Clock.Running + TimeSpan.FromSeconds(50));
        b.Wait<NodeEvent.PeerDown>("over for the one that was called", e => e.Id == a.Id);
        Assert.Equal((PeerRoute.Nearby, 1), (Route(a, b.Id), _air.Open));
        var text = a.Node.SendText("into nothing")!;
        a.Wait<NodeEvent.PeerDown>("over for the one that called", e => e.Id == b.Id);
        // It is there with the next connection.
        Until(() => b.Node.Has(text.Id), "the text", 30);
    }

    [Fact]
    public void TurnedOff_NothingIsLeftOfIt()
    {
        var (a, b) = Apart();
        _air.Add(a);
        var bridge = _air.Add(b);
        a.Node.NoteNearby(b.Id);
        AreOn(PeerRoute.Nearby, a, b);
        bridge.Dispose();
        AreOn(null, a, b);
        Assert.Null(b.Node.NearbyBridgeAt);
        Until(() => _air.Open == 0, "it has said goodbye");
        // Who calls all the same gets no answer.
        a.Node.NoteNearby(b.Id);
        Until(() => _air.Made == 2, "called again");
        Until(() => _air.Open == 0, "nobody answers");
        Assert.Null(Route(a, b.Id));
        // It can be turned on again, and goes with the node.
        _air.Add(b);
        b.Node.NoteNearby(a.Id);
        AreOn(PeerRoute.Nearby, a, b);
        b.Node.Dispose();
        Until(() => Route(a, b.Id) is null && _air.Open == 0, "gone");
    }
}
