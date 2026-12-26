using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Xunit;
using static Nearclip.Core.Tests.GroupRulesTests;

namespace Nearclip.Core.Tests;

/// <summary>Every case of spec/kinds.json, spec/meaning.json and spec/devices.json (PROTOCOL.md §16), and what those cannot say about .NET.</summary>
public sealed class KindTests
{
    static readonly JsonElement Kinds = Load("kinds.json"), Meaning = Load("meaning.json"), Devices = Load("devices.json");

    static DateOnly Day(JsonElement e, string key) => DateOnly.ParseExact(Text(e, key)!, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    static string Names(IEnumerable<ItemKind> kinds) => string.Join(' ', kinds.Select(ItemKinds.Name));

    static ItemKind[] KindsOf(JsonElement e) => Texts(e, "kinds").Select(k => Enum.Parse<ItemKind>(k, ignoreCase: true)).ToArray();

    // ---------------------------------------------------------------- spec/kinds.json (§16.4 to §16.6)

    [Fact]
    public void WhatATextIs() => All(Kinds.GetProperty("kinds"), c => (string.Join(' ', Texts(c, "out")), Names(ItemKinds.Of(Text(c, "in")!))));

    [Fact]
    public void Pieces() => All(Kinds.GetProperty("pieces"), c => (string.Join('|', Texts(c, "out")), string.Join('|', ItemKinds.Pieces(Text(c, "in")!))));

    [Fact]
    public void LongTexts_TakeNoTime()
    {
        var clock = Stopwatch.StartNew();
        // Every cell begins with a quotation mark that ends nowhere, or only looks as if.
        foreach (var cell in new[] { "\"a\t", "\"\"\"\t", "\"\"a\n\t", "\"\"\"\"a\t" })
        {
            var text = string.Concat(Enumerable.Repeat(cell, Wire.MaxText / cell.Length));
            Assert.Equal([ItemKind.Text], ItemKinds.Of(text));
            Assert.InRange(ItemKinds.Pieces(text).Count(), 1, Wire.MaxText);
        }
        Assert.Equal([ItemKind.Text], ItemKinds.Of(new string(' ', Wire.MaxText)));
        Assert.InRange(clock.ElapsedMilliseconds, 0, 10_000);
    }

    static SortedItem Item(JsonElement item) => new(KindsOf(item), Texts(item, "texts"), WireJson.Str(item, "app"), WireJson.Str(item, "src"));

    /// <summary>The rules in these cases have what the check needs, and no id.</summary>
    static FolderRule Raw(JsonElement rule)
    {
        string[]? List(string key) => rule.TryGetProperty(key, out _) ? Texts(rule, key) : null;
        return new(WireJson.Str(rule, "id") ?? "", WireJson.Str(rule, "folder") ?? "", rule.TryGetProperty("kinds", out _) ? KindsOf(rule) : null, List("words"), List("apps"), List("src"),
            WireJson.Long(rule, "at") ?? 0);
    }

    [Fact]
    public void FolderRules_AreCleaned() => All(Kinds.GetProperty("clean"), c =>
    {
        var clean = AutoFolders.Read(c.GetProperty("in"));
        if (clean is null) return ("null", c.GetProperty("out").GetRawText());
        using var written = JsonDocument.Parse(WireJson.Object(w =>
        {
            w.WritePropertyName("rule");
            WireJson.WriteFolderRule(w, clean);
        }));
        Assert.Equal(clean, AutoFolders.Read(written.RootElement.GetProperty("rule")), (a, b) => AutoFolders.Key(a!) == AutoFolders.Key(b!) && a!.At == b!.At);
        return ((true, Text(c, "key")), (JsonElement.DeepEquals(c.GetProperty("out"), written.RootElement.GetProperty("rule")), AutoFolders.Key(clean)));
    });

    [Fact]
    public void FolderRules_FitWhatTheyName() => All(Kinds.GetProperty("fits"), c => (c.GetProperty("out").GetBoolean(), AutoFolders.Fits(Raw(c.GetProperty("rule")), Item(c.GetProperty("item")))));

    [Fact]
    public void OfSeveralFolderRules_OneCounts() => All(Kinds.GetProperty("choose"), c =>
        (Text(c, "out"), AutoFolders.Choose(c.GetProperty("rules").EnumerateArray().Select(Raw), Item(c.GetProperty("item")))?.Id));

    // ---------------------------------------------------------------- spec/meaning.json (§16.7)

    static string Show(SearchTerm term) => string.Join(' ', term.Words) + (term.Kind is { } kind ? " = " + ItemKinds.Name(kind) : "") +
        (term.Days is var (from, to) ? string.Create(CultureInfo.InvariantCulture, $" = {from:yyyy-MM-dd} {to:yyyy-MM-dd}") : "");

    static string Show(string query, DateOnly today, int first) => string.Join(", ", new SearchQuery(query, today, first).Terms.Select(Show));

    [Fact]
    public void EveryWordForAKindOrADay_IsKnown()
    {
        var today = Day(Meaning, "today");
        foreach (var kind in Meaning.GetProperty("words").EnumerateObject())
            foreach (var word in kind.Value.EnumerateArray().Select(w => w.GetString()!)) Assert.Equal($"{word} = {kind.Name}", Show(word, today, 1));
        All(Meaning.GetProperty("days"), c => ($"{Text(c, "word")} = {Text(c, "from")} {Text(c, "to")}", Show(Text(c, "word")!, today, 1)));
    }

    [Fact]
    public void Searches_AreTakenApart() => All(Meaning.GetProperty("terms"), c =>
    {
        var expected = c.GetProperty("out").EnumerateArray().Select(t => string.Join(' ', Texts(t, "words")) + (WireJson.Str(t, "kind") is { } kind ? " = " + kind : "") +
            (WireJson.Str(t, "from") is { } from ? $" = {from} {Text(t, "to")}" : ""));
        return (string.Join(", ", expected), Show(Text(c, "query")!, Day(c, "today"), c.GetProperty("first").GetInt32()));
    });

    [Fact]
    public void WhatFitsByMeaning_ComesLast() => All(Meaning.GetProperty("rank"), c =>
    {
        var item = c.GetProperty("item");
        int? expected = c.GetProperty("out") is { ValueKind: JsonValueKind.Number } rank ? rank.GetInt32() : null;
        return (expected, Search.Rank(Text(c, "query")!, Texts(item, "keywords"), Texts(item, "fields"), KindsOf(item), Day(item, "day"), Day(Meaning, "today"), 1));
    });

    // ---------------------------------------------------------------- spec/devices.json (§16.2, §16.3, §16.9, §16.10)

    [Fact]
    public void AProof_IsTheSameOnBothSides()
    {
        var v = Devices.GetProperty("identity");
        byte[] Bytes(string key) => Hex.Decode(Text(v, key))!;
        byte[] Key(string key) => B64u.Decode(Text(v, key))!;
        using var identity = new KeyPair(Bytes("private"), Key("public_b64u"));
        using var ephemeral = new KeyPair(Bytes("ephemeral_private"), Key("ephemeral_public_b64u"));
        Assert.Equal(Text(v, "proof_b64u"), identity.Proof(ephemeral.PublicX963, Bytes("transcript")));
        Assert.Equal(Text(v, "proof_b64u"), ephemeral.Proof(identity.PublicX963, Bytes("transcript")));
        using var other = new KeyPair();
        Assert.NotEqual(Text(v, "proof_b64u"), other.Proof(ephemeral.PublicX963, Bytes("transcript")));
        Assert.NotEqual(Text(v, "proof_b64u"), identity.Proof(ephemeral.PublicX963, NcCrypto.Random(32)));
        // Stored and read again it is the same one.
        using var again = new KeyPair(other.PrivateScalar, other.PublicX963);
        Assert.Equal(other.Proof(ephemeral.PublicX963, Bytes("transcript")), again.Proof(ephemeral.PublicX963, Bytes("transcript")));
    }

    [Fact]
    public void AHistory_IsSummedUpByDay()
    {
        All(Devices.GetProperty("days"), c =>
        {
            var (all, days) = HistoryDigest.Of(c.GetProperty("clips").EnumerateArray().Select(clip => (Text(clip, "id")!, clip.GetProperty("ts").GetInt64())));
            var o = c.GetProperty("out");
            return (Text(o, "all") + string.Concat(o.GetProperty("items").EnumerateArray().Select(d => $" {d.GetProperty("d")} {d.GetProperty("n")} {Text(d, "x")}")),
                all + string.Concat(days.Select(d => $" {d.Day} {d.Count} {d.Digest}")));
        });
        Assert.Equal((0, -1, -1, -2, 0), (HistoryDigest.DayOf(0), HistoryDigest.DayOf(-1), HistoryDigest.DayOf(-Wire.DayMs), HistoryDigest.DayOf(-Wire.DayMs - 1), HistoryDigest.DayOf(Wire.DayMs - 1)));
        Assert.Equal((-106751991168, 106751991167), (HistoryDigest.DayOf(long.MinValue), HistoryDigest.DayOf(long.MaxValue)));
    }

    [Fact]
    public void PairingLinks_AreReadInBothForms()
    {
        var links = Devices.GetProperty("links");
        All(links.GetProperty("make"), c => (Text(c, "out"), PairingInvite.LinkTo(Text(c, "in")!)));
        All(links.GetProperty("read"), c =>
        {
            var expected = c.GetProperty("out") is { ValueKind: JsonValueKind.Object } fields ? string.Join('&', fields.EnumerateObject().Select(f => f.Name + "=" + f.Value.GetString())) : null;
            return (expected, PairingInvite.ReadLink(Text(c, "in")) is { } read ? string.Join('&', read.Select(f => f.Key + "=" + f.Value)) : null);
        });
        var ticket = new PairingTicket(new PairingInvite(Ids.New(), "남준서의 PC & C++ 100% #1", "win", ["10.0.0.5"], 50123, NcCrypto.Random(16)), DateTimeOffset.UtcNow);
        foreach (var link in new[] { ticket.Uri, ticket.Link }) Assert.Equal((ticket.Invite.InviterId, ticket.Invite.Name, 50123), PairingInvite.TryParse(link) is { } i ? (i.InviterId, i.Name, i.Port) : default);
    }

    [Fact]
    public void NamesOverBluetooth_ChangeEveryDay() => All(Devices.GetProperty("nearby"), c =>
    {
        var (key, day) = (Hex.Decode(Text(c, "key"))!, c.GetProperty("day").GetInt64());
        return ((Text(c, "service"), Text(c, "tag")), (NearbyNames.Service(key, day), NearbyNames.Tag(key, day, Text(c, "device")!)));
    });
}
