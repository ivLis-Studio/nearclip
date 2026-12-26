using Xunit;
using static Nearclip.Core.Tests.TestPeer;

namespace Nearclip.Core.Tests;

/// <summary>Merging two groups while members are away or were removed before (PROTOCOL.md §5.3).</summary>
public sealed class MergeTests : IDisposable
{
    readonly List<TestPeer> _peers = [];

    TestPeer Peer(string name)
    {
        var p = new TestPeer(name);
        _peers.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _peers) p.Dispose();
    }

    static HashSet<string> Active(TestPeer p) => p.Node.Snapshot().Members.Where(m => !m.Removed).Select(m => m.Id).ToHashSet();

    static bool AllHave(IEnumerable<TestPeer> peers, HashSet<string> ids) => peers.All(p => Active(p).SetEquals(ids));

    /// <summary>What a session with an old key needs is still there.</summary>
    static bool HasKey(TestPeer p, string tag) => p.Secrets.Load("old-key-" + tag) is not null;

    static void GoOffline(TestPeer p, TestPeer from)
    {
        from.Mark();
        p.Node.Stop();
        from.Wait<NodeEvent.PeerDown>(p.Name + " offline", e => e.Id == p.Id);
    }

    /// <summary><paramref name="a"/> starts by code and the prompt opens on <paramref name="b"/>.</summary>
    static PairPrompt Ask(TestPeer a, TestPeer b)
    {
        a.Mark();
        b.Mark();
        a.Node.PairWithCode("127.0.0.1", b.Port);
        return b.Wait<NodeEvent.PairPromptShown>("prompt").Prompt;
    }

    /// <summary>Both people agree: b's group moves into a's.</summary>
    internal static PairPrompt Merge(TestPeer a, TestPeer b)
    {
        var prompt = Ask(a, b);
        Assert.True(prompt.Merge);
        b.Node.AnswerPairPrompt(true, a.Id);
        var code = a.Wait<NodeEvent.PairCode>("confirmation", e => e.ConfirmOffer);
        Assert.Equal((prompt.Code, true), (code.Code, code.Merge));
        a.Node.ConfirmOffer(code.Code);
        a.Wait<NodeEvent.Paired>("paired (starting side)", e => e.PeerId == b.Id);
        b.Wait<NodeEvent.Paired>("paired (moving side)", e => e.PeerId == a.Id);
        return prompt;
    }

    [Fact]
    public async Task AMemberThatIsAway_FollowsWhenItIsBack()
    {
        var (x, a, b, y) = (Peer("Windows"), Peer("A"), Peer("B"), Peer("Phone"));
        TestPeer[] peers = [x, a, b, y];
        var everyone = peers.Select(p => p.Id).ToHashSet();
        Pair(x, a);
        Pair(y, b);
        var (old, tag) = (b.Node.Snapshot().GroupId, b.Node.CurrentTag);
        GoOffline(y, b);
        var prompt = Merge(a, b);
        Assert.All(peers, p => Assert.Contains(p.Name, prompt.Name));
        Assert.Equal(["Phone"], prompt.Waiting);
        Until(() => AllHave([x, a, b], everyone), "merged without the phone");
        Assert.Equal([y.Id], b.Node.Snapshot().Waiting);
        Assert.Empty(a.Node.Snapshot().Waiting);
        Assert.Equal(MemberState.Waiting, (await b.Node.CheckConnectionsAsync()).Single(m => m.Id == y.Id).State);
        Assert.True(HasKey(b, tag), "the key the phone still uses is gone");
        Assert.Null(b.Secrets.Load("group-key-" + old));

        // Also after the device that moved was restarted.
        b.Restart();
        Assert.Equal([y.Id], b.Node.Snapshot().Waiting);
        y.Restart();
        Assert.Equal(old, y.Node.Snapshot().GroupId);
        y.Node.Connect("127.0.0.1", b.Port);
        Until(() => Active(y).SetEquals(everyone), "the phone followed");
        b.Wait<NodeEvent.PeerUp>("connected in the new group", e => e.Member.Id == y.Id, 30);
        Assert.Equal(a.Node.Snapshot().GroupId, y.Node.Snapshot().GroupId);
        Assert.Empty(b.Node.Snapshot().Waiting);
        Until(() => !HasKey(b, tag), "old key dropped");
        var clip = b.Node.SendText("after the merge")!;
        y.Wait<NodeEvent.ClipAdded>("sync", e => e.Clip.Id == clip.Id);
    }

    /// <summary>B removed A before. Either A comes back itself, or B merges with a group A has joined since.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeviceRemovedBefore_CanMergeAgain(bool itself)
    {
        var (x, a, b, y) = (Peer("Windows"), Peer("A"), Peer("B"), Peer("Mac"));
        TestPeer[] peers = [x, a, b, y];
        var everyone = peers.Select(p => p.Id).ToHashSet();
        Pair(b, a);
        Pair(b, y);
        a.Mark();
        b.Mark();
        b.Node.RemoveMember(a.Id);
        a.Wait<NodeEvent.Left>("removed", e => e.Reason == "removed");
        y.Node.Connect("127.0.0.1", b.Port); // the key changed
        b.Wait<NodeEvent.PeerUp>("y back", e => e.Member.Id == y.Id, 30);
        Assert.True(b.Node.Snapshot().Members.Single(m => m.Id == a.Id).Removed);
        Pair(x, a);
        foreach (var p in peers) p.Mark();

        var prompt = itself ? Merge(a, b) : Merge(b, x);
        Assert.Equal(peers.Select(p => p.Name).Order(), prompt.Name.Split(", ").Order());
        Assert.Empty(prompt.Waiting!);
        Until(() => AllHave(peers, everyone), "four members", 30);
        // The old record of A must not remove it again, also not through a member that was not asked.
        a.Restart();
        a.Node.Connect("127.0.0.1", b.Port);
        a.Wait<NodeEvent.PeerUp>("b up", e => e.Member.Id == b.Id, 30);
        Thread.Sleep(500);
        Assert.True(AllHave(peers, everyone));
        Assert.All(peers, p => Assert.False(p.Saw<NodeEvent.Left>()));
    }

    /// <summary>Everybody keeps what either group said about its devices (PROTOCOL.md §14.5).</summary>
    [Fact]
    public void Rules_OfBothGroups_HoldInTheNewOne()
    {
        var (x, a, b, y) = (Peer("Windows"), Peer("A"), Peer("B"), Peer("Phone"));
        TestPeer[] peers = [x, a, b, y];
        Pair(x, a);
        Pair(y, b);
        var rules = new Dictionary<string, DeviceRule>
        {
            [x.Id] = new([RuleKind.Link]), [b.Id] = new(null, new RuleTimes([1, 2], 0, 60)), [y.Id] = new([]),
        };
        a.Node.SetRule(x.Id, rules[x.Id]);
        b.Node.SetRule(b.Id, rules[b.Id]);
        y.Node.SetRule(y.Id, rules[y.Id]);
        Until(() => x.Node.Rules.Count == 1 && b.Node.Rules.Count == 2 && y.Node.Rules.Count == 2, "rules in both groups");
        Merge(a, b);
        Until(() => peers.All(p => p.Node.Rules.Count == 3), "all rules everywhere", 30);
        Assert.All(peers, p => Assert.All(rules, r => Assert.Equal(r.Value, p.Node.RuleFor(r.Key))));
    }

    /// <summary>The key of the group that was left opens nothing for somebody who was removed since. The others show who they are (§16.2).</summary>
    [Fact]
    public void RemovingAMemberOfTheOldGroup_LeavesItsKeyToTheOthers()
    {
        var (x, a, b, y, z) = (Peer("Windows"), Peer("A"), Peer("B"), Peer("Removed"), Peer("Late"));
        Pair(x, a);
        Pair(b, y);
        Pair(b, z);
        var (old, tag) = (b.Node.Snapshot().GroupId, b.Node.CurrentTag);
        GoOffline(z, b);
        GoOffline(y, b);
        Assert.Equal(["Late", "Removed"], Merge(a, b).Waiting!.Order());
        Assert.False(b.Node.OldKeyList.Single().NeedsProof);
        b.Node.RemoveMember(y.Id);
        Until(() => b.Node.OldKeyList.All(k => k.NeedsProof), "a proof is needed");
        Assert.True(HasKey(b, tag));
        Assert.DoesNotContain(y.Id, b.Node.Snapshot().Waiting);
        Assert.Contains(z.Id, b.Node.Snapshot().Waiting);
        b.Mark();
        y.Restart();
        y.Node.Connect("127.0.0.1", b.Port);
        Thread.Sleep(1500);
        Assert.Equal(old, y.Node.Snapshot().GroupId);
        Assert.DoesNotContain(x.Id, Active(y));
        Assert.False(b.Saw<NodeEvent.PeerUp>(e => e.Member.Id == y.Id));
        z.Restart();
        z.Node.Connect("127.0.0.1", b.Port);
        b.Wait<NodeEvent.PeerUp>("the late one", e => e.Member.Id == z.Id, 30);
        Until(() => Active(z).SetEquals([x.Id, a.Id, b.Id, z.Id]), "nobody who was removed");
    }

    [Fact]
    public void AListThatChangedInTheMeantime_StopsTheMerge()
    {
        var (x, a, b, y) = (Peer("Windows"), Peer("A"), Peer("B"), Peer("Mac"));
        Pair(x, a);
        Pair(y, b);
        var (groupA, groupB) = (a.Node.Snapshot().GroupId, b.Node.Snapshot().GroupId);

        // On the side that is asked, before it answers.
        var prompt = Ask(a, b);
        y.Node.Rename("Renamed");
        b.Wait<NodeEvent.MembersChanged>("new name", e => e.Members.Any(m => m.Name == "Renamed"));
        b.Node.AnswerPairPrompt(true, a.Id);
        Assert.Equal("group_changed", a.Wait<NodeEvent.PairFailed>("asked side changed").Reason);

        // On the side that started, before it confirms.
        Ask(a, b);
        b.Node.AnswerPairPrompt(true, a.Id);
        var code = a.Wait<NodeEvent.PairCode>("confirmation", e => e.ConfirmOffer);
        x.Node.LeaveGroup();
        a.Wait<NodeEvent.MembersChanged>("x left", e => e.Members.Any(m => m.Id == x.Id && m.Removed));
        a.Node.ConfirmOffer(code.Code);
        Assert.Equal("group_changed", a.Wait<NodeEvent.PairFailed>("starting side changed").Reason);
        b.Wait<NodeEvent.PairPromptDismissed>("prompt closed");
        Assert.Equal((groupA, groupB), (a.Node.Snapshot().GroupId, b.Node.Snapshot().GroupId));
        Assert.Equal(new HashSet<string> { y.Id, b.Id }, Active(b));
        Assert.NotEqual("", prompt.Code);
    }
}
