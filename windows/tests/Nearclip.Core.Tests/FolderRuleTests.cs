using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>Folders that fill themselves (PROTOCOL.md §16.4) with real engines, and taking back (§16.8).</summary>
public sealed class FolderRuleTests : IDisposable
{
    readonly List<TestPeer> _peers = [];

    TestPeer Peer(string name, FakeClock? clock = null)
    {
        var p = new TestPeer(name, clock: clock, app: "1.9.0");
        _peers.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _peers) p.Dispose();
    }

    static FolderRule Rule(string folder, ItemKind[]? kinds = null, string[]? words = null, string[]? apps = null, string[]? sources = null, long at = 0) =>
        new(Ids.New(), folder, kinds, words, apps, sources, at);

    /// <summary>The folder of an item that is pinned, "" for one that is in none.</summary>
    static string? FolderOf(TestPeer p, string id) => p.Find(id) is { } sc ? sc.Pinned ? sc.Folder : sc.Folder.Length > 0 ? "unpinned in " + sc.Folder : "" : null;

    static string Shown(IEnumerable<FolderRule> rules) => string.Join(", ", rules.Select(r => r.Folder));

    // ---------------------------------------------------------------- rules

    [Fact]
    public void WhatIsCopied_GoesIntoTheFolderOfItsRule()
    {
        var (a, b) = (Peer("Mac"), Peer("Phone"));
        Pair(a, b);
        var (links, work, colors, terminal) = (Rule("Links", [ItemKind.Link]), Rule("Work", [ItemKind.Link], ["github.com"]), Rule("Colors", [ItemKind.Color]), Rule("Shell", apps: ["Terminal"]));
        foreach (var rule in new[] { links, work, colors, terminal }) Assert.True(a.Node.SetFolderRule(rule));
        Until(() => b.Node.FolderRules.Count == 4, "the rules are there");
        // The device where it is copied applies them, and the others get it like that.
        foreach (var (from, to) in new[] { (a, b), (b, a) })
        {
            foreach (var (text, app, folder) in new[]
                     {
                         ("https://example.com/" + from.Name, null, "Links"), ("https://GitHub.com/" + from.Name, null, "Work"), ("#ff8800", null, "Colors"), ("ls -la " + from.Name, "terminal", "Shell"),
                         ("nothing of it " + from.Name, "Safari", ""),
                     })
            {
                var sent = from.Node.SendText(text, app: app)!;
                Assert.Equal(folder, FolderOf(from, sent.Id));
                var added = to.Wait<NodeEvent.ClipAdded>(text, e => e.Clip.Id == sent.Id);
                Assert.Equal((folder, folder.Length > 0, true), (added.Clip.Folder, added.Clip.Pinned, added.Apply));
            }
        }
        // Codes, sensitive text and snippets are left alone.
        a.Node.SetFolderRule(Rule("Everything", [ItemKind.Text]));
        Assert.Equal("", FolderOf(a, a.Node.SendText("482915", otp: true)!.Id));
        Assert.Equal("", FolderOf(a, a.Node.SendText("4111 1111 1111 1111", detectSensitive: true)!.Id));
        Assert.Equal("", FolderOf(a, a.Node.SaveSnippet("a snippet")!.Id));
        Assert.Equal("", FolderOf(a, a.Node.AddLocalOnly("text", "too large", null, null)!.Id));
        Assert.Equal("Everything", FolderOf(a, a.Node.SendText("any text")!.Id));
    }

    [Fact]
    public void WhatIsLearnedLater_CountsUnlessTheUserDecided()
    {
        var (a, b) = (Peer("Mac"), Peer("Phone"));
        Pair(a, b);
        a.Node.SetFolderRule(Rule("Links", [ItemKind.Link]));
        a.Node.SetFolderRule(Rule("Work", words: ["invoice"], kinds: [ItemKind.Link]));
        a.Node.SetFolderRule(Rule("Receipts", words: ["total"]));
        Until(() => b.Node.FolderRules.Count == 3, "rules");
        // A title that this device has read, and a text in an image that another one has recognized.
        var link = a.Node.SendText("https://example.com/a")!;
        Assert.Equal("Links", FolderOf(a, link.Id));
        Assert.True(a.Node.SetTitle(link.Id, "Your invoice"));
        Until(() => FolderOf(a, link.Id) == "Work" && FolderOf(b, link.Id) == "Work", "moved on both");
        var image = a.Node.SendImage(NcCrypto.Random(500), "image/png")!;
        Until(() => b.Node.Has(image.Id), "image");
        Assert.True(b.Node.StoreImageText("Total 42,000", image.Id));
        Until(() => FolderOf(a, image.Id) == "Receipts" && FolderOf(b, image.Id) == "Receipts", "sorted by its text");
        // The user has put these somewhere else, or taken them out.
        var (moved, unpinned) = (a.Node.SendText("https://example.com/b")!, a.Node.SendText("https://example.com/c")!);
        a.Node.SetFolder([moved.Id], "Mine");
        a.Node.SetPinned(unpinned.Id, false);
        Until(() => a.Find(unpinned.Id) is { Pinned: false }, "changed");
        foreach (var c in new[] { moved, unpinned }) Assert.True(a.Node.SetTitle(c.Id, "An invoice, too"));
        Thread.Sleep(200);
        Assert.Equal(("Mine", "unpinned in Links"), (FolderOf(a, moved.Id), FolderOf(a, unpinned.Id)));
    }

    [Fact]
    public void ARule_CanSortWhatIsThere()
    {
        var a = Peer("Mac");
        var texts = new[] { "https://example.com/1", "https://github.com/2", "no link", "https://example.com/3" }.Select(t => a.Node.SendText(t)!.Id).ToList();
        var snippet = a.Node.SaveSnippet("https://example.com/snippet")!.Id;
        // One that was in a folder once is where the user wants it.
        a.Node.SetFolder([texts[3]], "Mine");
        a.Node.SetFolder([texts[3]], "");
        Until(() => a.Find(texts[3]) is { FolderTs: > 0, Folder: "" }, "taken out");
        var (links, work) = (Rule("Links", [ItemKind.Link]), Rule("Work", [ItemKind.Link], ["github.com"]));
        // The editor shows how many there are before the rule is saved.
        Assert.Equal(new[] { texts[0], texts[1] }.Order(), a.Node.ItemsFor(links).Order());
        a.Node.SetFolderRule(work);
        a.Node.SetFolderRule(links);
        Assert.Equal([texts[0]], a.Node.ItemsFor(links));
        Assert.Equal((1, 1, 0), (a.Node.SortHistory(links.Id), a.Node.SortHistory(work.Id), a.Node.SortHistory(Ids.New())));
        Until(() => FolderOf(a, texts[1]) == "Work", "sorted");
        Assert.Equal(("Links", "", "", ""), (FolderOf(a, texts[0]), FolderOf(a, texts[2]), FolderOf(a, texts[3]), FolderOf(a, snippet)));
        Assert.Empty(a.Node.ItemsFor(links));
    }

    [Fact]
    public void TheNewestChange_Counts_AndDeletionsAreRemembered()
    {
        var clock = new FakeClock();
        var (a, b) = (Peer("Mac", clock), Peer("Phone", clock));
        Pair(a, b);
        var rule = Rule("Links", [ItemKind.Link], at: 5);
        a.Node.SetFolderRule(rule);
        a.Node.SetFolderRule(Rule("Later", [ItemKind.Link]));
        Until(() => Shown(b.Node.FolderRules) == "Links, Later", "in the order in which they were made");
        Assert.False(a.Node.SetFolderRule(new FolderRule("no id", "x", [ItemKind.Link])) || a.Node.SetFolderRule(Rule("Nothing has to fit")));
        // Both are changed while the two are apart.
        b.Node.SetPaused(true);
        a.Wait<NodeEvent.PeerDown>("apart", e => e.Id == b.Id);
        a.Node.SetFolderRule(rule with { Folder = "" });
        clock.Advance(TimeSpan.FromMinutes(1));
        b.Node.SetFolderRule(rule with { Folder = "Web" });
        b.Node.SetFolderRule(a.Node.FolderRules.Single() with { Folder = "" });
        b.Node.SetPaused(false);
        b.Node.Connect("127.0.0.1", a.Port);
        Until(() => Shown(a.Node.FolderRules) == "Web" && Shown(b.Node.FolderRules) == "Web", "the same rules");
        // An older version of a deleted one does not bring it back, for a year.
        a.Restart();
        Assert.Equal((1, 2), (a.Node.FolderRules.Count, a.Node.KeptFolderRules.Count));
        clock.Advance(TimeSpan.FromDays(364));
        Thread.Sleep(1200);
        Assert.Equal(2, a.Node.KeptFolderRules.Count);
        clock.Advance(TimeSpan.FromDays(2));
        Until(() => a.Node.KeptFolderRules.Count == 1, "forgotten");
        // They are the user's, whatever group the device is in.
        a.Node.LeaveGroup();
        a.Wait<NodeEvent.Left>("left");
        Assert.Equal("Web", Shown(a.Node.FolderRules));
    }

    [Fact]
    public void RulesFromOtherDevices_AreChecked()
    {
        var a = Peer("Mac");
        using var peer = new ScriptedMember(a, features: true, app: "1.9.0");
        using var other = new ScriptedMember(a, features: true, app: "1.9.0");
        using var older = new ScriptedMember(a, features: true, app: "1.8.0");
        foreach (var p in new[] { peer, other, older }) p.Next("inv");
        var id = Ids.New();
        foreach (var item in new[]
                 {
                     "5", "null", "{}", """{"id":"x","ts":5,"folder":"A","kinds":["link"]}""", $$"""{"id":"{{id}}","folder":"A","kinds":["link"]}""", $$"""{"id":"{{id}}","ts":0,"folder":"A","kinds":["link"]}""",
                     $$"""{"id":"{{id}}","ts":9007199254740992,"folder":"A","kinds":["link"]}""", $$"""{"id":"{{id}}","ts":5,"folder":"A"}""", $$"""{"id":"{{id}}","ts":5,"folder":"A","kinds":"link"}""",
                     $$"""{"id":"{{id}}","ts":5,"folder":"A","words":[5]}""",
                 }) peer.Send($$"""{"t":"autofolders","items":[{{item}}]}""");
        older.Send($$"""{"t":"autofolders","items":[{"id":"{{id}}","ts":5,"folder":"A","kinds":["link"]}]}""");
        older.Sync();
        peer.Sync();
        Assert.Empty(a.Node.KeptFolderRules);
        // Far too many, with names without an end. The ones that came first stay, and only those go on.
        var many = Enumerable.Range(0, 900).Select(i => $$"""{"id":"{{Ids.New()}}","ts":5,"at":{{i + 1}},"folder":"{{new string('f', 100)}}","words":[{{string.Join(",", Enumerable.Range(0, 20).Select(w => $"\"{w}{new string('w', 100)}\""))}}]}""");
        peer.Send($$"""{"t":"autofolders","items":[{{string.Join(",", many)}}]}""");
        peer.Sync();
        Assert.Equal(AutoFolders.MostRules, a.Node.FolderRules.Count);
        Assert.All(a.Node.FolderRules, r => Assert.Equal((40, 10, 60), (r.Folder.Length, r.Words!.Count, r.Words[0].Length)));
        Assert.Equal(AutoFolders.MostRules, other.Sync().Where(m => WireJson.Str(m, "t") == "autofolders").Sum(m => WireJson.Arr(m, "items").Count()));
        Assert.DoesNotContain(older.Sync(), m => WireJson.Str(m, "t") == "autofolders");
        Assert.False(a.Node.SetFolderRule(Rule("One more", [ItemKind.Link])));
        // A deleted one makes room.
        a.Node.SetFolderRule(a.Node.FolderRules[0] with { Folder = "" });
        Assert.True(a.Node.SetFolderRule(Rule("One more", [ItemKind.Link])));
        // A new device gets all of them, right after what each device gets.
        using var late = new ScriptedMember(a, features: true, app: "1.9.0");
        Assert.Equal(AutoFolders.MostRules, WireJson.Arr(late.Next("autofolders"), "items").Count());
    }

    // ---------------------------------------------------------------- taking back (§16.8)

    static Dictionary<string, bool> Deletions(JsonElement message, string key) => WireJson.ReadIdTs(message, key).ToDictionary(d => d.Id, d => d.Back);

    [Fact]
    public void WhatIsTakenBack_IsSaidToEverybody()
    {
        var a = Peer("Mac");
        using var peer = new ScriptedMember(a, features: true, app: "1.9.0");
        peer.Next("inv");
        var (wrong, plain, cleared) = (a.Node.SendText("wrong")!.Id, a.Node.SendText("plain")!.Id, a.Node.SendText("cleared")!.Id);
        a.Node.Delete([wrong], back: true);
        Assert.Equal([wrong], a.Wait<NodeEvent.TakenBack>("here as well").Ids);
        Assert.Equal(new() { [wrong] = true }, Deletions(peer.Next("del"), "items"));
        a.Node.Delete([plain]);
        Assert.Equal(new() { [plain] = false }, Deletions(peer.Next("del"), "items"));
        Assert.Single(a.All<NodeEvent.TakenBack>());
        // What was deleted or cleared already can still be taken back, once.
        a.Node.ClearHistory();
        a.Wait<NodeEvent.ClipsDeleted>("cleared", e => e.Ids.Contains(cleared));
        a.Mark();
        for (var i = 0; i < 2; i++) a.Node.Delete([plain, cleared, wrong], back: true);
        Assert.Equal(new[] { plain, cleared }.Order(), a.Wait<NodeEvent.TakenBack>("after all").Ids.Order());
        Assert.Equal(new() { [plain] = true, [cleared] = true }, Deletions(peer.Next("del"), "items"));
        Assert.DoesNotContain(peer.Sync(), m => WireJson.Str(m, "t") == "del");
        Assert.False(a.Saw<NodeEvent.ClipsDeleted>());
        // A device that connects later hears of it, also after a restart, and so does an older one, for which it is a deletion like any other.
        a.Restart();
        using (var late = new ScriptedMember(a, features: true, app: "1.9.0"))
            Assert.Equal(new() { [wrong] = true, [plain] = true, [cleared] = true }, Deletions(late.Next("inv"), "dels"));
        // It comes from another device, for an item that this one never had.
        a.Mark();
        using var from = new ScriptedMember(a, features: true, app: "1.9.0");
        using var to = new ScriptedMember(a, features: true, app: "1.9.0");
        to.Next("inv");
        var never = Ids.New();
        from.Send(WireJson.Inventory([], [new IdTs(never, Clock.NowMs(), true)]));
        Assert.Equal([never], a.Wait<NodeEvent.TakenBack>("from another device").Ids);
        Assert.Equal(new() { [never] = true }, Deletions(to.Next("del"), "items"));
    }

    // ---------------------------------------------------------------- one QR code (§16.9)

    [Fact]
    public void ATicket_IsForPhonesWithAndWithoutTheApp()
    {
        var (a, b, c) = (Peer("Mac"), Peer("Phone"), Peer("Tablet"));
        _ = a.Port;
        var ticket = a.Node.CreateTicket();
        Assert.InRange((ticket.ExpiresAt - DateTimeOffset.UtcNow).TotalMinutes, 29, 30);
        Assert.StartsWith("https://ivlis-studio.github.io/nearclip/pair/#v=1&", ticket.Link);
        Assert.StartsWith("nearclip://pair?v=1&", ticket.Uri);
        void Join(TestPeer peer, string link)
        {
            peer.Node.Join(PairingInvite.TryParse(link)!);
            peer.Wait<NodeEvent.PeerUp>("joined", e => e.Member.Id == a.Id);
        }
        Join(b, ticket.Link);
        Join(c, a.Node.CreateTicket().Uri);
    }
}
