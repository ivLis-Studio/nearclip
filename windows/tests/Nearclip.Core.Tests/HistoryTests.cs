using System.Text;
using System.Text.Json;
using Xunit;
using Xunit.Sdk;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>PROTOCOL.md §12 with real engines on localhost: clear markers, refused delivery, synced pins and snippets,
/// formatted text, sensitive text, copied files, devices that need pairing again and storage.</summary>
public sealed class HistoryTests : IDisposable
{
    readonly List<TestPeer> _peers = [];

    TestPeer Peer(string name, FakeClock? clock = null, IDiscovery? discovery = null, TimeSpan liveRetry = default)
    {
        var p = new TestPeer(name, clock: clock, discovery: discovery, liveRetry: liveRetry);
        _peers.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _peers) p.Dispose();
    }

    static StoredClip? Find(TestPeer p, string id) => p.Node.Snapshot().History.FirstOrDefault(c => c.Id == id);

    static List<string> IdsIn(JsonElement message, string key) => WireJson.ReadIdTs(message, key).Select(x => x.Id).ToList();

    // ---------------------------------------------------------------- §6.2

    [Fact]
    public void WhatWasJustCopied_StillReachesTheClipboardOfADeviceThatConnectsNow()
    {
        var clock = new FakeClock();
        var a = Peer("Copying PC", clock, liveRetry: TimeSpan.FromMinutes(1));
        var b = Peer("Late PC", clock);
        Pair(a, b);
        Assert.Equal(["history", "clipboard"], Places(() => [Copy("first"), Copy("last")]));
        Assert.Equal(["clipboard"], Places(() => [a.Node.SendImage(NcCrypto.Random(300_000), "image/png", 10, 10)!]));
        Assert.Equal(["history"], Places(() => Then(Copy("a minute ago"), () => clock.Advance(TimeSpan.FromMinutes(1)))));
        Assert.Equal(["history"], Places(() => Then(Copy("before something from the history"), () =>
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            a.Node.NoteClipboardWritten();
        })));
        // The other one has a newer copy of its own, and keeps it.
        Assert.Equal(["nowhere"], Places(() => Then(Copy("before the copy there"), () => Copy("copied there", b))));

        StoredClip Copy(string text, TestPeer? on = null)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            return (on ?? a).Node.SendText(text)!;
        }

        static StoredClip[] Then(StoredClip clip, Action next)
        {
            next();
            return [clip];
        }

        // Where the other device puts what was copied while the two were not connected.
        List<string> Places(Func<StoredClip[]> copied)
        {
            b.Mark();
            a.Node.SetPaused(true);
            b.Wait<NodeEvent.PeerDown>("a away", e => e.Id == a.Id);
            var clips = copied();
            clock.Advance(TimeSpan.FromMilliseconds(500));
            b.Mark();
            a.Node.SetPaused(false);
            a.Node.Connect("127.0.0.1", b.Port);
            return clips.Select(c => b.Wait<NodeEvent.ClipAdded>("what was copied", e => e.Clip.Id == c.Id)).Select(e => e.Apply ? "clipboard" : e.Live ? "nowhere" : "history").ToList();
        }
    }

    // ---------------------------------------------------------------- §12.2

    [Fact]
    public void Clear_ReachesAPeerThatWasOffline_KeepsPins_AndIsNotUndoneByItsInventory()
    {
        var a = Peer("Clear A");
        var b = Peer("Clear B");
        Pair(a, b);
        var shared = a.Node.SendText("shared before clearing")!;
        var pinned = a.Node.SendText("pinned everywhere")!;
        b.Wait<NodeEvent.ClipAdded>("shared", e => e.Clip.Id == shared.Id);
        b.Wait<NodeEvent.ClipAdded>("to pin", e => e.Clip.Id == pinned.Id);
        a.Node.SetPinned(pinned.Id, true);
        b.Wait<NodeEvent.ClipUpdated>("pin synced", e => e.Clip.Id == pinned.Id && e.Clip.Pinned);

        // B goes offline and copies something only it has; then A clears history.
        a.Mark();
        b.Node.Stop();
        a.Wait<NodeEvent.PeerDown>("b offline", e => e.Id == b.Id);
        var onlyB = b.Node.SendText("only B has this")!;
        Thread.Sleep(20);
        a.Node.ClearHistory();
        a.Wait<NodeEvent.ClipsDeleted>("cleared on A", e => e.Ids.Contains(shared.Id));
        Assert.Contains(a.Node.Snapshot().History, c => c.Id == pinned.Id);
        var marker = a.Node.ClearMarkerId;
        Assert.NotNull(marker);

        // The marker survives a restart and reaches B when it is back.
        a.Restart();
        Assert.Equal(marker, a.Node.ClearMarkerId);
        b.Restart();
        b.Node.Connect("127.0.0.1", a.Port);
        b.Wait<NodeEvent.ClipsDeleted>("B applies the marker", e => e.Ids.Contains(onlyB.Id) && e.Ids.Contains(shared.Id), 20);
        Assert.Equal(marker, b.Node.ClearMarkerId);
        Assert.True(Find(b, pinned.Id)?.Pinned);
        Assert.True(b.Node.IsTombstoned(onlyB.Id));
        // A never asks for the clip B cleared, though B's inventory listed it.
        Thread.Sleep(800);
        Assert.Null(Find(a, onlyB.Id));
        Assert.False(a.Saw<NodeEvent.ClipAdded>(e => e.Clip.Id == onlyB.Id));
        // Clips copied after clearing still sync.
        var after = b.Node.SendText("after clearing")!;
        a.Wait<NodeEvent.ClipAdded>("new clip", e => e.Clip.Id == after.Id);
    }

    [Fact]
    public void ClearMarker_IsDroppedAfterAYear_AndOnAGroupChange()
    {
        var clock = new FakeClock();
        var a = Peer("Marker", clock);
        a.Node.ClearHistory();
        Until(() => a.Node.ClearMarkerId is not null, "marker");
        clock.Advance(TimeSpan.FromDays(364));
        Thread.Sleep(1200);
        Assert.NotNull(a.Node.ClearMarkerId);
        clock.Advance(TimeSpan.FromDays(2));
        Until(() => a.Node.ClearMarkerId is null, "marker expiry");
        a.Node.ClearHistory();
        Until(() => a.Node.ClearMarkerId is not null, "second marker");
        a.Node.LeaveGroup();
        a.Wait<NodeEvent.Left>("left");
        Assert.Null(a.Node.ClearMarkerId);
    }

    /// <summary>The tombstones a clear leaves are clear tombstones: an inventory for a clear1 peer leaves them out (that peer
    /// applies the marker, which keeps what is pinned there), an older peer still gets them, live and in its inventory.</summary>
    [Fact]
    public void ClearTombstones_StayOutOfInventoriesForClear1Peers_AndExpireWithTheirTombstones()
    {
        var clock = new FakeClock();
        var a = Peer("Clear inv", clock);
        var cleared = a.Node.SendText("cleared")!;
        var pinned = a.Node.SendText("pinned")!;
        a.Node.SetPinned(pinned.Id, true);
        Until(() => Find(a, pinned.Id)?.Pinned == true, "pinned");
        using (var older = new ScriptedMember(a, features: false))
        using (var current = new ScriptedMember(a, features: true))
        {
            older.Next("inv");
            current.Next("inv");
            a.Node.ClearHistory();
            // Online peers still hear of the clear as del (no clear1) or as clear.
            Assert.Equal(new[] { cleared.Id }, IdsIn(older.Next("del"), "items"));
            Assert.Equal(a.Node.ClearMarkerId, WireJson.Str(current.Next("clear"), "id"));
            // An ordinary del for a clip that already has a clear tombstone changes nothing.
            current.Send(WireJson.Delete([new IdTs(cleared.Id, clock.Now)]));
            current.Sync();
        }
        var deleted = a.Node.SendText("deleted on purpose")!;
        a.Node.Delete([deleted.Id]);
        Until(() => a.Node.IsTombstoned(deleted.Id), "deleted");
        Assert.True(a.Node.IsClearTombstone(cleared.Id));
        Assert.False(a.Node.IsClearTombstone(deleted.Id));

        using (var older = new ScriptedMember(a, features: false))
        {
            var inv = older.Next("inv");
            Assert.Equal(new[] { cleared.Id, deleted.Id }.Order(), IdsIn(inv, "dels").Order());
            Assert.Null(WireJson.Prop(inv, "clear"));
        }
        using (var current = new ScriptedMember(a, features: true))
        {
            var inv = current.Next("inv");
            Assert.Equal(new[] { deleted.Id }, IdsIn(inv, "dels"));
            Assert.Equal(a.Node.ClearMarkerId, WireJson.Str(WireJson.Prop(inv, "clear")!.Value, "id"));
        }

        // Both are kept for a year (§16.3), but no longer listed after 30 days. Older versions would take an older marker for one of 30 days ago.
        clock.Advance(TimeSpan.FromDays(31));
        foreach (var (app, listed) in new[] { ("1.8.0", false), ("1.9.0", true) })
        {
            using var member = new ScriptedMember(a, features: true, app: app);
            var inv = member.Next("inv");
            Assert.Empty(IdsIn(inv, "dels"));
            Assert.Equal(listed, WireJson.Prop(inv, "clear") is not null);
        }
        Assert.True(a.Node.IsClearTombstone(cleared.Id));
        clock.Advance(TimeSpan.FromDays(335));
        Until(() => !a.Node.IsTombstoned(cleared.Id), "tombstone expiry");
        Assert.False(a.Node.IsClearTombstone(cleared.Id));
    }

    /// <summary>Applying an inventory's dels keeps a clip that is pinned here and at or before the clear marker (a clear
    /// tombstone from a device that had not seen the pin): no tombstone, no forward. Unpinned clips and clips newer than
    /// the marker are deleted, and a live del still deletes a pinned clip (§6.3).</summary>
    [Fact]
    public void InventoryDels_KeepPinnedClipsTheMarkerCovers_AndALiveDelStillDeletesThem()
    {
        var clock = new FakeClock();
        var a = Peer("Inv dels", clock);
        var pinnedOld = a.Node.SendText("pinned before the clear")!;
        a.Node.SetPinned(pinnedOld.Id, true);
        Until(() => Find(a, pinnedOld.Id)?.Pinned == true, "pinned");
        clock.Advance(TimeSpan.FromMinutes(10));
        var plainNew = a.Node.SendText("unpinned, after the clear")!;
        var pinnedNew = a.Node.SendText("pinned, after the clear")!;
        a.Node.SetPinned(pinnedNew.Id, true);
        Until(() => Find(a, pinnedNew.Id)?.Pinned == true, "pinned too");
        using var observer = new ScriptedMember(a, features: false);
        using var peer = new ScriptedMember(a, features: true);
        observer.Next("inv");
        peer.Next("inv");

        // A clear five minutes ago, and tombstones for all three clips.
        var marker = Ids.New();
        var now = clock.Now;
        peer.Send(WireJson.Inventory([], [new IdTs(pinnedOld.Id, now), new IdTs(plainNew.Id, now), new IdTs(pinnedNew.Id, now)],
            (marker, (long)TimeSpan.FromMinutes(5).TotalMilliseconds)));
        peer.Sync();
        Assert.Equal(marker, a.Node.ClearMarkerId);
        Assert.True(Find(a, pinnedOld.Id)?.Pinned);
        Assert.False(a.Node.IsTombstoned(pinnedOld.Id));
        Assert.Null(Find(a, plainNew.Id));
        Assert.Null(Find(a, pinnedNew.Id));
        Assert.False(a.Node.IsClearTombstone(plainNew.Id));
        Assert.Equal(new[] { plainNew.Id, pinnedNew.Id }.Order(), IdsIn(observer.Next("del"), "items").Order());

        // A live del deletes a pinned clip whatever the marker covers.
        a.Mark();
        peer.Send(WireJson.Delete([new IdTs(pinnedOld.Id, clock.Now)]));
        a.Wait<NodeEvent.ClipsDeleted>("live del", e => e.Ids.Contains(pinnedOld.Id));
        Assert.True(a.Node.IsTombstoned(pinnedOld.Id));
    }

    // ---------------------------------------------------------------- §12.4

    [Fact]
    public void Pins_Sync_LastWriterWins_AndAChangeMadeOfflineCatchesUp()
    {
        var a = Peer("Pin A");
        var b = Peer("Pin B");
        Pair(a, b);
        var clip = a.Node.SendText("pin me everywhere")!;
        b.Wait<NodeEvent.ClipAdded>("clip", e => e.Clip.Id == clip.Id);
        a.Node.SetPinned(clip.Id, true);
        var atB = b.Wait<NodeEvent.ClipUpdated>("pin", e => e.Clip.Id == clip.Id && e.Clip.Pinned).Clip;
        Assert.Equal(Find(a, clip.Id)!.PinTs, atB.PinTs);

        // B unpins while A is offline; A catches up when it is back, and its older pin does not win.
        a.Mark();
        b.Mark();
        a.Node.Stop();
        b.Wait<NodeEvent.PeerDown>("a offline", e => e.Id == a.Id);
        b.Node.SetPinned(clip.Id, false);
        b.Wait<NodeEvent.ClipUpdated>("unpinned at B", e => e.Clip.Id == clip.Id && !e.Clip.Pinned);
        a.Restart();
        Assert.True(Find(a, clip.Id)!.Pinned);
        b.Node.Connect("127.0.0.1", a.Port);
        a.Wait<NodeEvent.ClipUpdated>("caught up", e => e.Clip.Id == clip.Id && !e.Clip.Pinned, 20);
        Thread.Sleep(500);
        Assert.False(Find(b, clip.Id)!.Pinned);
        Assert.Equal(Find(b, clip.Id)!.PinTs, Find(a, clip.Id)!.PinTs);

        // Last writer wins; a tie pins.
        Assert.False(NearclipNode.PinWins(true, 5, false, 6));
        Assert.True(NearclipNode.PinWins(false, 7, true, 6));
        Assert.True(NearclipNode.PinWins(true, 6, false, 6));
        Assert.False(NearclipNode.PinWins(false, 6, true, 6));
    }

    [Fact]
    public void PinnedClips_AreCaughtUpBeyondRetentionAndTheWeek()
    {
        var clock = new FakeClock(-(long)TimeSpan.FromDays(10).TotalMilliseconds);
        var a = Peer("Old A", clock);
        var b = Peer("Old B");
        var oldPinned = a.Node.SendText("pinned ten days ago")!;
        var oldPlain = a.Node.SendText("plain ten days ago")!;
        clock.Advance(TimeSpan.FromDays(10));
        a.Node.SetPinned(oldPinned.Id, true);
        Until(() => Find(a, oldPinned.Id)?.Pinned == true, "pinned");
        b.Node.SetRetention(1, 1);
        Pair(a, b);
        var got = b.Wait<NodeEvent.ClipAdded>("old pinned clip", e => e.Clip.Id == oldPinned.Id);
        Assert.True(got.Clip.Pinned);
        Assert.False(got.Live);
        Thread.Sleep(800);
        Assert.Null(Find(b, oldPlain.Id));
        Assert.NotNull(Find(b, oldPinned.Id));
    }

    /// <summary>A clip pinned before pins synced (1.3, pinTs 0) loads with pinTs 1, the oldest possible pin change: a pin1
    /// peer learns about the pin from the inventory, and any later pin change still wins.</summary>
    [Fact]
    public void PinsFrom13_LoadAsTheOldestPinChange_AndAreAdvertised()
    {
        var a = Peer("Pinned in 1.3");
        var gid = a.Node.Snapshot().GroupId;
        a.Node.Dispose();
        var pinned = new Clip(Ids.New(), Clock.NowMs(), a.Id, "text", Text: "pinned in 1.3");
        var code = new Clip(Ids.New(), Clock.NowMs(), a.Id, "text", Text: "482915", Otp: true);
        using (var queue = new SerialQueue("test-seed"))
        using (var store = new NodeStore(a.Dir, a.Name, queue, new FileSecretStore(Path.Combine(a.Dir, "secrets"))))
        {
            store.Add(new StoredClip(pinned, gid, true, Clock.NowMs(), null, null), null);
            store.Add(new StoredClip(code, gid, true, Clock.NowMs(), null, null), null);
            store.SaveNow();
        }
        a.Restart();
        Assert.Equal(1, Find(a, pinned.Id)!.PinTs);
        Assert.Equal(0, Find(a, code.Id)!.PinTs); // codes cannot be pinned

        using var peer = new ScriptedMember(a, features: true);
        var entry = WireJson.Arr(peer.Next("inv"), "clips").Single(x => WireJson.Str(x, "id") == pinned.Id);
        Assert.True(WireJson.Bool(entry, "pinned"));
        Assert.Equal(1, WireJson.Long(entry, "pinTs"));
        peer.Send(WireJson.Pin([(pinned.Id, false, 2L)]));
        a.Wait<NodeEvent.ClipUpdated>("a later unpin wins", e => e.Clip.Id == pinned.Id && !e.Clip.Pinned);
    }

    [Fact]
    public void CodesAndSensitiveText_CannotBePinned()
    {
        var a = Peer("Unpinnable");
        var code = a.Node.SendText("482915", otp: true)!;
        var card = a.Node.SendText("4111 1111 1111 1111", detectSensitive: true)!;
        var plain = a.Node.SendText("plain")!;
        a.Node.SetPinned(code.Id, true);
        a.Node.SetPinned(card.Id, true);
        a.Node.SetPinned(plain.Id, true);
        a.Wait<NodeEvent.ClipUpdated>("plain pinned", e => e.Clip.Id == plain.Id && e.Clip.Pinned);
        Assert.False(Find(a, code.Id)!.Pinned);
        Assert.False(Find(a, card.Id)!.Pinned);
    }

    [Fact]
    public void Snippets_ArePinnedHistory_NeverAppliedOrSensitive_AndEditingReplacesThem()
    {
        var a = Peer("Snippet A");
        var b = Peer("Snippet B");
        Pair(a, b);
        a.Node.SendText("copied first");
        var before = a.Node.LastClipboardAction;
        var snippet = a.Node.SaveSnippet("Card 4111 1111 1111 1111 is in this address book")!;
        Assert.True(snippet.Pinned && snippet.PinTs > 0 && snippet.Clip.IsSnippet);
        Assert.Null(snippet.Clip.Sensitive);
        Assert.Equal(before, a.Node.LastClipboardAction);
        var got = b.Wait<NodeEvent.ClipAdded>("snippet", e => e.Clip.Id == snippet.Id);
        Assert.False(got.Live);
        Assert.False(got.Apply);
        Assert.True(got.Clip.Pinned);
        Assert.True(got.Clip.Clip.IsSnippet);

        b.Mark();
        var edited = a.Node.EditSnippet(snippet.Id, "edited snippet")!;
        b.Wait<NodeEvent.ClipsDeleted>("old snippet gone", e => e.Ids.Contains(snippet.Id));
        var replaced = b.Wait<NodeEvent.ClipAdded>("new snippet", e => e.Clip.Id == edited.Id);
        Assert.Equal("edited snippet", replaced.Clip.Clip.Text);
        Assert.True(replaced.Clip.Pinned);
        Assert.False(replaced.Apply);
        Assert.Null(Find(a, snippet.Id));
    }

    // ---------------------------------------------------------------- §12.3

    [Fact]
    public void RefusedDelivery_IsKeptOnTheSentItem_AndRetryClearsIt()
    {
        var a = Peer("Sender");
        var b = Peer("Recipient");
        Pair(a, b);
        b.Node.SetPolicy(a.Id, new SyncPolicy(Receive: false));
        var text = a.Node.SendText("for B only", recipient: b.Id, requestReceipt: true)!;
        var refused = a.Wait<NodeEvent.ClipUpdated>("refusal", e => e.Clip.Id == text.Id && e.Clip.Refused is not null).Clip;
        Assert.Equal("policy", refused.Refused);
        Assert.NotEqual(true, refused.Delivered);
        Assert.Null(Find(b, text.Id));
        Assert.False(b.Node.IsTombstoned(text.Id));

        // Retrying clears the reason; the receipt follows once B takes it.
        b.Node.SetPolicy(a.Id, new SyncPolicy());
        a.Mark();
        Assert.True(a.Node.RetryClip(text.Id));
        a.Wait<NodeEvent.ClipUpdated>("reason cleared", e => e.Clip.Id == text.Id && e.Clip.Refused is null);
        a.Wait<NodeEvent.ClipUpdated>("delivered", e => e.Clip.Id == text.Id && e.Clip.Delivered == true);

        // An image to a device that does not sync images; the reason is kept across a restart.
        b.Node.SetSyncImages(false);
        var image = a.Node.SendImage(NcCrypto.Random(5000), "image/png", recipient: b.Id, requestReceipt: true)!;
        Assert.Equal("images", a.Wait<NodeEvent.ClipUpdated>("image refusal", e => e.Clip.Id == image.Id && e.Clip.Refused is not null).Clip.Refused);
        a.Restart();
        Assert.Equal("images", Find(a, image.Id)!.Refused);
        Assert.Null(Find(b, image.Id));
    }

    // ---------------------------------------------------------------- §12.5

    [Fact]
    public void Formats_RoundTrip_Persist_AndKeepToTheirLimits()
    {
        var a = Peer("Rich A");
        var b = Peer("Rich B");
        Pair(a, b);
        var html = "<b>Bold</b> and <i>italic</i> · 굵게";
        var rtf = Encoding.ASCII.GetBytes(@"{\rtf1\ansi {\b Bold} and {\i italic}}");
        var sent = a.Node.SendText("Bold and italic · 굵게", html: html, rtf: rtf)!;
        var added = b.Wait<NodeEvent.ClipAdded>("formatted text", e => e.Clip.Id == sent.Id).Clip;
        // In the history they are only on the disk.
        Assert.Equal((true, null, null), (added.HasFormats, added.Clip.Html, added.Clip.Rtf));
        var got = b.Node.WithFormats(added).Clip;
        Assert.Equal(html, got.Html);
        Assert.Equal(rtf, B64u.Decode(got.Rtf));
        b.Restart();
        var stored = b.Node.WithFormats(Find(b, sent.Id)!).Clip;
        Assert.Equal(html, stored.Html);
        Assert.Equal(rtf, B64u.Decode(stored.Rtf));
        // Also to a device that comes later.
        var c = Peer("Rich C");
        Pair(b, c);
        Assert.Equal(html, c.Node.WithFormats(c.Wait<NodeEvent.ClipAdded>("formatted text later", e => e.Clip.Id == sent.Id).Clip).Clip.Html);

        // Over 2 MiB: dropped by the sender, the plain text still syncs. Codes carry none.
        var big = a.Node.SendText("plain survives", html: new string('x', Wire.MaxFormat + 1), rtf: new byte[Wire.MaxFormat + 1])!;
        Assert.False(big.HasFormats);
        Assert.False(a.Node.SendText("482915", otp: true, html: "<b>482915</b>")!.HasFormats);

        // A receiver drops malformed or oversized formats and keeps the clip.
        Clip Read(object o)
        {
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(o));
            return WireJson.ReadClip(doc.RootElement)!;
        }
        var oversized = Read(new { id = Ids.New(), ts = 1, src = Ids.New(), kind = "text", text = "kept", html = new string('y', Wire.MaxFormat + 1), rtf = "!!!" });
        Assert.Equal("kept", oversized.Text);
        Assert.Null(oversized.Html);
        Assert.Null(oversized.Rtf);
        Assert.Null(Read(new { id = Ids.New(), ts = 1, src = Ids.New(), kind = "text", text = "kept", rtf = B64u.Encode(new byte[Wire.MaxFormat + 1]) }).Rtf);
        Assert.Equal("<p>ok</p>", Read(new { id = Ids.New(), ts = 1, src = Ids.New(), kind = "text", text = "ok", html = "<p>ok</p>" }).Html);
        Assert.Null(Read(new { id = Ids.New(), ts = 1, src = Ids.New(), kind = "text", text = "123456", otp = true, html = "<p>123456</p>" }).Html);
    }

    [Fact]
    public void CfHtml_SendsTheFragment_AndWrapsTheBodyOfADocument()
    {
        var fragment = "<b>굵게</b> and <i>italic</i>";
        var envelope = CfHtml.Envelope(fragment);
        Assert.Equal(fragment, CfHtml.Fragment(envelope));
        var text = Encoding.UTF8.GetString(envelope);
        Assert.StartsWith("Version:0.9\r\nStartHTML:", text);
        // Offsets are UTF-8 byte offsets.
        int Offset(string name) => int.Parse(text.Split(name + ":")[1][..10]);
        Assert.Equal("<html>", Encoding.UTF8.GetString(envelope, Offset("StartHTML"), 6));
        Assert.Equal(fragment, Encoding.UTF8.GetString(envelope, Offset("StartFragment"), Offset("EndFragment") - Offset("StartFragment")));
        Assert.Equal(0, envelope[^1]);
        // A whole document: its body becomes the fragment.
        Assert.Equal("<p>Hi</p>", CfHtml.Fragment(CfHtml.Envelope("<html><head><style>p{}</style></head><body class=\"x\"><p>Hi</p></body></html>")));
        // Fragment comments when the offsets are missing; null for something else.
        Assert.Equal("<p>x</p>", CfHtml.Fragment(Encoding.UTF8.GetBytes("<html><body><!--StartFragment--><p>x</p><!--EndFragment--></body></html>")));
        Assert.Null(CfHtml.Fragment(Encoding.UTF8.GetBytes("plain text")));
        Assert.Equal("1111", SensitiveText.CardSuffix("카드번호는 4111-1111-1111-1111 입니다, 12/27 만료"));
        Assert.Null(SensitiveText.CardSuffix("4111 1111 1111 1112"));
    }

    // ---------------------------------------------------------------- §12.6

    [Fact]
    public void SensitiveText_GoesTenMinutesAfterItsOrderingTime_EverywhereWithTombstones()
    {
        var clockA = new FakeClock();
        var clockB = new FakeClock(-(long)TimeSpan.FromMinutes(3).TotalMilliseconds); // clocks apart still agree (ageMs)
        var a = Peer("Secret A", clockA);
        var b = Peer("Secret B", clockB);
        Pair(a, b);
        var plain = a.Node.SendText("4242 4242 4242 4242 (detection off)", detectSensitive: false)!;
        Assert.Null(plain.Clip.Sensitive);
        // Two texts of the same millisecond can change places at B, and only the newer one is applied.
        b.Wait<NodeEvent.ClipAdded>("text", e => e.Clip.Id == plain.Id);
        clockA.Advance(TimeSpan.FromSeconds(1));
        clockB.Advance(TimeSpan.FromSeconds(1));
        var card = a.Node.SendText("4242 4242 4242 4242", detectSensitive: true)!;
        Assert.Equal("card", card.Clip.Sensitive);
        var got = b.Wait<NodeEvent.ClipAdded>("sensitive clip", e => e.Clip.Id == card.Id);
        Assert.Equal("card", got.Clip.Clip.Sensitive);
        Assert.True(got.Apply);

        clockA.Advance(TimeSpan.FromMinutes(9));
        clockB.Advance(TimeSpan.FromMinutes(9));
        Thread.Sleep(1300);
        Assert.NotNull(Find(a, card.Id));
        Assert.NotNull(Find(b, card.Id));
        clockA.Advance(TimeSpan.FromMinutes(1));
        clockB.Advance(TimeSpan.FromMinutes(1));
        a.Wait<NodeEvent.ClipsDeleted>("gone at A", e => e.Ids.Contains(card.Id));
        b.Wait<NodeEvent.ClipsDeleted>("gone at B", e => e.Ids.Contains(card.Id));
        Assert.True(a.Node.IsTombstoned(card.Id));
        Assert.True(b.Node.IsTombstoned(card.Id));
    }

    // ---------------------------------------------------------------- §12.7 and §12.9

    [Fact]
    public void CopiedFiles_SmallBatchesAutomatically_LargeOnesWhole_ApplyFlag_AndStorage()
    {
        var a = Peer("Files A");
        var b = Peer("Files B");
        Pair(a, b);
        var dir = Directory.CreateTempSubdirectory("nearclip-batch-").FullName;
        try
        {
            var one = Path.Combine(dir, "one.txt");
            File.WriteAllText(one, "first file");
            var two = Path.Combine(dir, "two.bin");
            File.WriteAllBytes(two, NcCrypto.Random(2_500_000));

            // Small: taken automatically, and applied (newer than anything copied on B).
            var batch = a.Node.OfferCopiedFiles([(one, "one.txt"), (two, "two.bin")])!;
            Assert.Equal(2, batch.Ids.Count);
            var done = b.Wait<NodeEvent.BatchCompleted>("small batch", e => e.Batch == batch.Batch, 30);
            Assert.True(done.Apply);
            Assert.Equal(a.Id, done.From);
            Assert.Equal(new[] { "one.txt", "two.bin" }, done.Files.Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal));
            using (var output = new MemoryStream())
            {
                b.Node.ExportReceivedFile(done.Files.Single(f => f.Name == "two.bin").Id, output);
                Assert.Equal(File.ReadAllBytes(two), output.ToArray());
            }
            Assert.DoesNotContain(b.Node.Snapshot().History, c => c.Clip.Text == "first file");

            // Setting off: the batch waits and is accepted whole. B copied something meanwhile, so it is not applied.
            b.Node.SetAutoReceiveCopiedFiles(false);
            var second = a.Node.OfferCopiedFiles([(one, "one.txt"), (two, "two.bin")])!;
            Until(() => b.Node.FileTransfers().Count(f => f.Batch == second.Batch && f.Status == "offered") == 2, "offered batch");
            b.Node.SendText("copied on B after the files");
            var answers = b.Node.AcceptBatch(second.Batch);
            Assert.Equal(2, answers.Count);
            Assert.All(answers, x => Assert.True(x.Accepted));
            Assert.False(b.Wait<NodeEvent.BatchCompleted>("second batch", e => e.Batch == second.Batch, 30).Apply);

            // Over 30,000,000 bytes: waits even with the setting on; declining covers the whole batch.
            b.Node.SetAutoReceiveCopiedFiles(true);
            var large = Path.Combine(dir, "large.bin");
            using (var f = File.Create(large)) f.SetLength(31_000_000);
            var third = a.Node.OfferCopiedFiles([(large, "large.bin"), (one, "one.txt")])!;
            Until(() => b.Node.FileTransfers().Count(f => f.Batch == third.Batch && f.Status == "offered") == 2, "large batch waits");
            b.Node.DeclineBatch(third.Batch);
            Until(() => a.Node.FileTransfers().Where(f => f.Batch == third.Batch).All(f => f.Status == "declined"), "declined at the sender");
            Assert.Null(a.Node.OfferCopiedFiles(Enumerable.Range(0, 21).Select(_ => (one, "one.txt")).ToList()));

            // Storage: four received files and an image in history; deleting received files leaves the image.
            var image = a.Node.SendImage(NcCrypto.Random(7000), "image/png")!;
            b.Wait<NodeEvent.ClipAdded>("image", e => e.Clip.Id == image.Id);
            var usage = b.Node.Usage();
            Assert.Equal(4, usage.Files);
            Assert.Equal(2 * (10 + 2_500_000), usage.FileBytes);
            Assert.Equal(1, usage.Images);
            Assert.Equal(7000, usage.ImageBytes);
            Assert.Equal(4, b.Node.DeleteAllReceivedFiles());
            Assert.Equal(new StorageUsage(0, 0, 1, 7000), b.Node.Usage());
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>§12.7: on a device that asks first, only the newest waiting copy stays, and the older one closes on both ends.</summary>
    [Fact]
    public void CopiedFiles_NewerWaitingCopyReplacesOlder()
    {
        var a = Peer("Copies A");
        var b = Peer("Copies B");
        Pair(a, b);
        b.Node.SetAutoReceiveCopiedFiles(false);
        var dir = Directory.CreateTempSubdirectory("nearclip-copies-").FullName;
        try
        {
            var one = Path.Combine(dir, "one.txt");
            File.WriteAllText(one, "one");
            var two = Path.Combine(dir, "two.txt");
            File.WriteAllText(two, "two");
            var first = a.Node.OfferCopiedFiles([(one, "one.txt"), (two, "two.txt")])!;
            Until(() => b.Node.FileTransfers().Count(f => f.Batch == first.Batch && f.Status == "offered") == 2, "first copy waits");
            var second = a.Node.OfferCopiedFiles([(one, "three.txt")])!;
            Until(() => b.Node.FileTransfers().Any(f => f.Batch == second.Batch && f.Status == "offered"), "second copy waits");
            Until(() => b.Node.FileTransfers().Where(f => f.Batch == first.Batch).All(f => f.Status == "declined"), "first copy replaced");
            Until(() => a.Node.FileTransfers().Where(f => f.Batch == first.Batch).All(f => f.Status == "declined"), "sender closed the first copy");
            Assert.All(a.Node.FileTransfers().Where(f => f.Batch == second.Batch), f => Assert.False(f.Terminal));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void FileNames_TravelInNfc()
    {
        var nfc = "한글 파일.txt".Normalize(NormalizationForm.FormC);
        var nfd = nfc.Normalize(NormalizationForm.FormD);
        Assert.NotEqual(nfc, nfd);
        // Receivers normalize what they store and show, whatever the sender did (PROTOCOL.md §6.8).
        Assert.Equal(nfc, NearclipNode.SafeFileName(nfd));
        Assert.Equal(nfc, NearclipNode.SafeFileName("/Users/me/" + nfd));
        Assert.Equal("x\ud800.txt", NearclipNode.SafeFileName("x\ud800.txt"));

        var a = Peer("Nfc A");
        var b = Peer("Nfc B");
        Pair(a, b);
        var id = a.Node.QueueFile(new MemoryStream(Encoding.UTF8.GetBytes("single")), nfd, b.Id);
        Assert.Equal(nfc, a.Node.FileTransfers().Single(f => f.Id == id).Name);
        Until(() => b.Node.FileTransfers().Any(f => !f.Outgoing && f.Name == nfc), "single file offered in NFC");

        var dir = Directory.CreateTempSubdirectory("nearclip-nfc-").FullName;
        try
        {
            var path = Path.Combine(dir, "source.txt");
            File.WriteAllText(path, "copied");
            var batch = a.Node.OfferCopiedFiles([(path, nfd)])!;
            Assert.Equal(nfc, a.Node.FileTransfers().Single(f => f.Batch == batch.Batch).Name);
            var done = b.Wait<NodeEvent.BatchCompleted>("batch", e => e.Batch == batch.Batch, 30);
            Assert.Equal(nfc, done.Files.Single().Name);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---------------------------------------------------------------- §12.8

    [Fact]
    public void Repair_AMemberThatMissedTheRotation_AnotherGroupTagOnDnsSd_ClearedWhenPairedAgain()
    {
        var discovery = new FakeDiscovery();
        var a = Peer("Repair A", discovery: discovery);
        var b = Peer("Repair B");
        var c = Peer("Repair C");
        Pair(a, b);
        Pair(a, c);
        Assert.Empty(a.Node.Snapshot().Repair);
        a.Mark();
        c.Node.Stop();
        a.Wait<NodeEvent.PeerDown>("c offline", e => e.Id == c.Id);
        // C has not been here since both have the version that knows identities. Otherwise it would come back by itself (§16.2).
        a.ChangeState(TestPeer.WithoutIdentities);
        a.Node.RemoveMember(b.Id); // rotates the group key while C is away
        var changed = a.Wait<NodeEvent.MembersChanged>("c needs pairing again", e => e.Repair.GetValueOrDefault(c.Id) == "rekey");
        Assert.False(changed.Repair.ContainsKey(b.Id));
        Assert.Empty(changed.Waiting);
        Assert.Equal("rekey", a.Node.Snapshot().Repair[c.Id]);

        // Pairing again clears it.
        c.Restart();
        a.Mark();
        Pair(a, c);
        Until(() => !a.Node.Snapshot().Repair.ContainsKey(c.Id), "repaired");

        // A service with C's id and another group tag: mismatch while C is not connected.
        a.Mark();
        c.Node.Stop();
        a.Wait<NodeEvent.PeerDown>("c offline again", e => e.Id == c.Id);
        discovery.Publish(new DiscoveredService("Repair C", new Dictionary<string, string>
        {
            ["v"] = "1", ["id"] = c.Id, ["nm"] = "Repair C", ["pf"] = "cli", ["gt"] = "0123456789abcdef",
        }, [new Endpoint("127.0.0.1", 9)]));
        a.Wait<NodeEvent.MembersChanged>("mismatch", e => e.Repair.GetValueOrDefault(c.Id) == "mismatch");
    }
}
