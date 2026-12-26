using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.GroupRulesTests;

namespace Nearclip.Core.Tests;

/// <summary>What goes over Bluetooth and which device is which member (PROTOCOL.md §16.10), without engines and without Bluetooth.</summary>
public sealed class NearbyTests
{
    // ---------------------------------------------------------------- values

    [Fact]
    public void Values_CountTo255_AndStartAgain()
    {
        var (sender, receiver) = (new NearbyValues(), new NearbyValues());
        var stream = NcCrypto.Random(600 * 19 + 7);
        var values = stream.Chunk(19).Select(piece => sender.Next(piece)).ToList();
        Assert.Equal(601, values.Count);
        Assert.Equal((20, 8), (values[0].Length, values[^1].Length));
        Assert.Equal([0, 1, 2], values.Take(3).Select(v => v[0]));
        Assert.Equal([254, 255, 0, 1], values.Skip(254).Take(4).Select(v => v[0]));
        Assert.Equal(stream, values.SelectMany(v => receiver.Take(v).ToArray()));
    }

    [Fact]
    public void AValueThatIsMissing_OrHasNothingInIt_IsTheEnd()
    {
        byte[][] ends = [[1, 7], [3, 7], [255, 7], [2], [0], []];
        foreach (var end in ends)
        {
            var (sender, receiver) = (new NearbyValues(), new NearbyValues());
            byte[] first = sender.Next([5]), second = sender.Next([6, 7]), third = sender.Next([8]);
            Assert.Equal([5], receiver.Take(first).ToArray());
            Assert.Equal([6, 7], receiver.Take(second).ToArray());
            Assert.True(receiver.Take(end).IsEmpty);
            // What comes after it is worth nothing, even when it would fit.
            Assert.True(receiver.Take(third).IsEmpty);
        }
        // Twice the same one is as wrong as one too few.
        var again = new NearbyValues();
        Assert.False(again.Take([0, 1]).IsEmpty);
        Assert.True(again.Take([0, 1]).IsEmpty);
        Assert.True(new NearbyValues().Take(NearbyValues.End).IsEmpty);
    }

    [Fact]
    public void OnlyAValueWithTheFirstCounter_BeginsAConnection()
    {
        Assert.True(NearbyValues.IsFirst([0, 0]) && NearbyValues.IsFirst(new NearbyValues().Next([9, 9])));
        Assert.False(NearbyValues.IsFirst([]) || NearbyValues.IsFirst([0]) || NearbyValues.IsFirst([1, 0]) || NearbyValues.IsFirst(NearbyValues.End));
    }

    [Theory]
    [InlineData(23, 20)]
    [InlineData(185, 182)]
    [InlineData(514, 511)]
    [InlineData(515, 512)]
    [InlineData(517, 512)]
    [InlineData(527, 512)]
    public void Values_FitIntoTheMtu(int mtu, int size) => Assert.Equal(size, NearbyValues.SizeFor(mtu));

    // ---------------------------------------------------------------- names

    [Fact]
    public void ThePlan_KnowsYesterdayTodayAndTomorrow()
    {
        var names = Load("devices.json").GetProperty("nearby").EnumerateArray().ToList();
        var (key, day, device) = (Hex.Decode(Text(names[0], "key"))!, names[0].GetProperty("day").GetInt64(), Text(names[0], "device")!);
        NearbyPlan At(long now, string me = "another") => NearbyPlan.For(key, now, me, [device], new HashSet<string> { device }, Nobody);
        Guid Service(JsonElement name) => Guid.Parse(Text(name, "service")!);

        var plan = At(day * Wire.DayMs);
        Assert.Equal(Service(names[0]), plan.Service);
        Assert.Equal(3, plan.Members.Count);
        foreach (var name in names) Assert.Equal(device, plan.Members[Service(name)][Text(name, "tag")!]);
        Assert.Equal([device], plan.Missing);
        // The day of UTC changes the name and the tag, not a moment before it is over.
        Assert.Equal((plan.Service, plan.Tag), At((day + 1) * Wire.DayMs - 1) is var last ? (last.Service, last.Tag) : default);
        var next = At((day + 1) * Wire.DayMs, device);
        Assert.Equal((Service(names[1]), Text(names[1], "tag")), (next.Service, next.Tag));
        // A clock that is a day behind or ahead still knows it, one that is two days ahead does not.
        Assert.Contains(Service(names[0]), At((day - 1) * Wire.DayMs).Members.Keys);
        Assert.Contains(Service(names[0]), At((day + 2) * Wire.DayMs - 1).Members.Keys);
        Assert.DoesNotContain(Service(names[0]), At((day + 2) * Wire.DayMs).Members.Keys);
    }

    // ---------------------------------------------------------------- which device is which member

    const string Me = "10000000-0000-4000-8000-000000000000", Mac = "20000000-0000-4000-8000-000000000000", Phone = "30000000-0000-4000-8000-000000000000";
    static readonly byte[] Key = NcCrypto.Random(32);
    static readonly long Today = Clock.NowMs();
    static readonly TimeSpan Start = Clock.Running;
    static readonly HashSet<string> Nobody = [];

    readonly NearbyFinder<string> _finder = new();

    /// <summary>What one of them does.</summary>
    static NearbyPlan PlanOf(string device, params string[] missing) =>
        NearbyPlan.For(Key, Today, device, new[] { Me, Mac, Phone }.Where(d => d != device).ToList(), missing.ToHashSet(), Nobody);

    static NearbyPlan Plan => PlanOf(Me, Mac, Phone);

    static byte[] ServiceData(Guid service, string tag) => [.. Enumerable.Reverse(service.ToByteArray(bigEndian: true)), .. Hex.Decode(tag)!];

    string? Note(string device, double seconds = 0, Guid[]? services = null, byte[]? data = null, string name = "", NearbyPlan? plan = null) =>
        _finder.Note(plan ?? Plan, device, services ?? [], data is null ? [] : [data], name, Start + TimeSpan.FromSeconds(seconds));

    /// <summary>Some devices of the group without a tag are heard.</summary>
    List<string?> Nameless(double seconds, NearbyPlan plan, params string[] devices) => [.. devices.Select(device => Note(device, seconds, services: [plan.Service], plan: plan))];

    string? DeviceOf(string member, double seconds = 0, NearbyPlan? plan = null) => _finder.Find(plan ?? Plan, member, Start + TimeSpan.FromSeconds(seconds))?.Device;

    [Fact]
    public void AMember_IsKnownByItsTag()
    {
        var (mac, phone) = (PlanOf(Mac), PlanOf(Phone));
        // Next to the service, as from Android and Windows. It comes by itself with what a device answers.
        Assert.Equal(Phone, Note("a", data: ServiceData(phone.Service, phone.Tag)));
        Assert.Equal(("a", phone.Service), _finder.Find(Plan, Phone, Start));
        // As the name, as from Apple devices, in the same piece as the service or in the next one.
        Assert.Equal(Mac, Note("b", services: [Guid.NewGuid(), mac.Service], name: mac.Tag.ToUpperInvariant()));
        Assert.Null(Note("c", services: [phone.Service]));
        Assert.Equal(Phone, Note("c", 0.2, name: phone.Tag));
        // From then on every piece of it says so, also one with another name.
        Assert.Equal(Phone, Note("c", 0.4, services: [phone.Service]));
        Assert.Equal(Phone, Note("a", 0.5, services: [phone.Service], name: "deadbeef"));
        // The phone has another address now. The last one counts.
        Assert.Equal("a", DeviceOf(Phone, 1));
        Assert.Equal(Phone, Note("c", 1));
        Assert.Equal("c", DeviceOf(Phone, 1));
        Assert.Equal("b", DeviceOf(Mac, 1));
    }

    [Fact]
    public void TheBytesInTheAir_AreReadAsTheyAreSent()
    {
        var name = Load("devices.json").GetProperty("nearby")[0];
        var plan = NearbyPlan.For(Hex.Decode(Text(name, "key"))!, name.GetProperty("day").GetInt64() * Wire.DayMs, Me, [Text(name, "device")!], Nobody, Nobody);
        // 51aa01ae-1e5a-4592-b2fc-ba13b3dd5848 with the last byte first, then 4dfe626a.
        var bytes = Hex.Decode("4858ddb313bafcb292455a1eae01aa51" + "4dfe626a")!;
        Assert.Equal(Text(name, "device"), Note("a", data: bytes, plan: plan));
        foreach (var broken in new[] { bytes[..19], bytes[..16], [], [.. bytes[..16], 0, 0, 0, 0] }) Assert.Null(new NearbyFinder<string>().Note(plan, "b", [], [broken], "", Start));
    }

    [Fact]
    public void WhoIsNotOfTheGroup_IsNobody()
    {
        var phone = PlanOf(Phone);
        Assert.Null(Note("a", services: [Guid.NewGuid()], name: phone.Tag));
        Assert.Null(Note("a", 9, name: phone.Tag));
        Assert.Null(Note("b", data: ServiceData(Guid.NewGuid(), phone.Tag)));
        // A device that was added to the group a moment ago, or this one itself: nobody to connect to, however long it is there.
        foreach (var seconds in new[] { 0, 1, 5, 20 })
        {
            Assert.Null(Note("c", seconds, data: ServiceData(phone.Service, "00000000")));
            Assert.Null(Note("d", seconds, services: [phone.Service], name: Plan.Tag));
            Assert.Null(Note("c", seconds, services: [phone.Service]));
        }
        Assert.Null(DeviceOf(Phone, 20) ?? DeviceOf(Mac, 20));
    }

    [Fact]
    public void WithoutATag_ItCanBeAnyoneThatNobodyHasSeen()
    {
        var phone = PlanOf(Phone);
        // The tag may still come.
        Assert.Equal([null], Nameless(0, Plan, "a"));
        Assert.Null(Note("a", 2.9, services: [phone.Service], name: "Galaxy S25"));
        Assert.Null(DeviceOf(Mac, 2.9));
        // Then the engine calls for each of them.
        Assert.Equal([Mac, Phone], Nameless(3, Plan, "a", "a").Order());
        Assert.Equal(("a", "a"), (DeviceOf(Mac, 3), DeviceOf(Phone, 3)));
        // The Mac is connected by now, on a network perhaps. Then it can only be the phone, or nobody.
        Assert.Equal([Phone, Phone], Nameless(4, PlanOf(Me, Phone), "a", "a"));
        Assert.Equal([null], Nameless(5, PlanOf(Me), "a"));
        // The same when the phone is seen by its tag.
        Assert.Equal(Phone, Note("b", 6, data: ServiceData(phone.Service, phone.Tag)));
        Assert.Equal([Mac, Mac], Nameless(6, Plan, "a", "a"));
        Assert.Equal(("a", "b"), (DeviceOf(Mac, 6), DeviceOf(Phone, 6)));
        // A tag that comes late says more than that.
        Assert.Equal(Phone, Note("a", 7, data: ServiceData(phone.Service, phone.Tag)));
        Assert.Null(DeviceOf(Mac, 7));
    }

    [Fact]
    public void WhoItIs_ShowsWhenItIsConnected()
    {
        foreach (var seconds in new[] { 0, 3 }) Nameless(seconds, Plan, "a", "b");
        var first = DeviceOf(Mac, 4)!;
        var second = first == "a" ? "b" : "a";
        _finder.Met(Plan, first, Phone);
        // From then on it is as if it had a tag, and the other one is the Mac.
        foreach (var seconds in new[] { 5, 6, 7 })
        {
            Assert.Equal([Phone, Mac], Nameless(seconds, Plan, first, second));
            Assert.Equal((first, second), (DeviceOf(Phone, seconds), DeviceOf(Mac, seconds)));
        }
        // When nobody is missing but one that is far away, neither of the two is taken for that one.
        _finder.Met(Plan, second, Mac);
        const string tablet = "40000000-0000-4000-8000-000000000000";
        var plan = NearbyPlan.For(Key, Today, Me, [Mac, Phone, tablet], new HashSet<string> { tablet }, Nobody);
        foreach (var seconds in new[] { 8, 12, 20 }) Assert.Equal([Phone, Mac], Nameless(seconds, plan, first, second));
        Assert.Null(DeviceOf(tablet, 20, plan));
        // It says nothing about a device that nobody sees, nothing about a stranger, and nothing against a tag.
        _finder.Met(Plan, "c", Mac);
        _finder.Met(Plan, first, tablet);
        _finder.Met(Plan, first, Mac);
        Assert.Equal((first, second), (DeviceOf(Phone, 20), DeviceOf(Mac, 20)));
    }

    [Fact]
    public void WithoutATag_EachDeviceHasATurn()
    {
        var plan = PlanOf(Me, Mac);
        foreach (var seconds in new[] { 0, 3 }) Nameless(seconds, plan, "a", "b", "c");
        // One that never answers does not keep the Mac from being found.
        var turns = Enumerable.Range(4, 6).Select(seconds => DeviceOf(Mac, seconds, plan)).ToList();
        Assert.Equal(["a", "b", "c"], turns.Take(3).Order());
        Assert.Equal(turns.Take(3), turns.Skip(3));
        // One with the right tag comes first, however often it was called.
        Note("d", 10, data: ServiceData(plan.Service, PlanOf(Mac).Tag));
        Assert.Equal(["d", "d"], new[] { DeviceOf(Mac, 10, plan), DeviceOf(Mac, 11, plan) });
    }

    [Fact]
    public void WhoIsConnected_IsNotCalledForAnotherOne()
    {
        // The Mac has called, and nobody has seen a tag of it. The only device without one is the Mac then.
        var plan = NearbyPlan.For(Key, Today, Me, [Mac, Phone], new HashSet<string> { Phone }, new HashSet<string> { Mac });
        foreach (var seconds in new[] { 0, 3, 6 }) Assert.Equal([null], Nameless(seconds, plan, "a"));
        Assert.Null(DeviceOf(Phone, 6, plan));
        // Another one like that can be the phone.
        foreach (var seconds in new[] { 7, 9 }) Nameless(seconds, plan, "a", "b");
        Assert.Equal([Phone, Phone], Nameless(10, plan, "a", "b"));
        // While a connection is being made nobody listens. That changes nothing.
        var first = DeviceOf(Phone, 20, plan)!;
        _finder.Met(plan, first, Mac);
        var second = DeviceOf(Phone, 21, plan)!;
        Assert.Equal(["a", "b"], new[] { first, second }.Order());
        // The Mac has another address, and the phone has gone.
        Nameless(22, plan, first);
        Nameless(23, plan, "c");
        Assert.Equal([null], Nameless(26, plan, "c"));
        Assert.Null(DeviceOf(Phone, 52, plan));
        // Both are there again, the Mac by its tag. Then the one without a tag is the phone.
        Nameless(60, plan, "d");
        Note("e", 63, data: ServiceData(plan.Service, PlanOf(Mac).Tag), plan: plan);
        Assert.Equal([Phone], Nameless(63, plan, "d"));
        Assert.Equal("d", DeviceOf(Phone, 63, plan));
    }

    [Fact]
    public void WhatWasSeen_CountsForAWhile()
    {
        var (phone, old) = (PlanOf(Phone), NearbyPlan.For(NcCrypto.Random(32), Today, Phone, [Me, Mac], Nobody, Nobody));
        Assert.Equal(Phone, Note("a", data: ServiceData(phone.Service, phone.Tag)));
        Assert.Equal("a", DeviceOf(Phone, 30));
        Assert.Null(DeviceOf(Phone, 31));
        // After that it says anew what it is.
        Assert.Null(Note("a", 31));
        // Under another key of the group nobody knows it by the last one.
        Assert.Equal(Phone, Note("a", 32, data: ServiceData(phone.Service, phone.Tag)));
        var changed = NearbyPlan.For(NcCrypto.Random(32), Today, Me, [Mac, Phone], new HashSet<string> { Phone }, Nobody);
        Assert.Null(Note("a", 33, plan: changed));
        Assert.Null(Note("a", 33, data: ServiceData(old.Service, old.Tag), plan: changed));
        // Its name changes at midnight. The tag of the last day is none for this one.
        var tomorrow = NearbyPlan.For(Key, Today + Wire.DayMs, Phone, [Me, Mac], Nobody, Nobody);
        Assert.Null(Note("a", 34, services: [tomorrow.Service]));
        Assert.Equal(Phone, Note("a", 34, name: tomorrow.Tag));
        Assert.Equal(("a", tomorrow.Service), _finder.Find(Plan, Phone, Start + TimeSpan.FromSeconds(34)));
    }
}
