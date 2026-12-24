using System.Text;
using System.Text.Json;
using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>Every case of spec/group-rules.json (PROTOCOL.md §14.2, §14.5, §14.6) and of spec/link-titles.json (§14.4), and what those
/// cannot say about .NET.</summary>
public sealed class GroupRulesTests
{
    static readonly JsonElement Rules = Load("group-rules.json"), Titles = Load("link-titles.json");

    static JsonElement Load(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, name)));
        return doc.RootElement.Clone();
    }

    static string? Text(JsonElement e, string key) => e.GetProperty(key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    static string Json(DeviceRule? rule) => rule is null ? "null" : Encoding.UTF8.GetString(WireJson.Object(w => WireJson.WriteRule(w, rule)));

    /// <summary>Runs all cases and names every one that differs.</summary>
    static void All(JsonElement cases, Func<JsonElement, (object? Expected, object? Actual)> run)
    {
        Assert.NotEqual(0, cases.GetArrayLength());
        var wrong = cases.EnumerateArray().Select(c => (Case: c, Result: run(c))).Where(x => !Equals(x.Result.Expected, x.Result.Actual))
            .Select(x => $"{x.Case}: {x.Result.Actual ?? "null"}").ToList();
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void FolderNames() => All(Rules.GetProperty("folderNames"), c => (Text(c, "out"), GroupRules.FolderName(Text(c, "in")!)));

    [Fact]
    public void Links() => All(Rules.GetProperty("links"), c => (c.GetProperty("out").GetBoolean(), GroupRules.IsLink(Text(c, "in")!)));

    [Fact]
    public void ReceivedRules_AreCleaned() => All(Rules.GetProperty("clean"), c => (JsonSerializer.Serialize(c.GetProperty("out")), Json(GroupRules.CleanRule(c.GetProperty("in")))));

    [Fact]
    public void Keys() => All(Rules.GetProperty("keys"), c => (Text(c, "key"), GroupRules.Key(GroupRules.CleanRule(c.GetProperty("rule"))!)));

    [Fact]
    public void Rules_AllowTheirKindsAtTheirTimes() => All(Rules.GetProperty("allows"), c =>
    {
        var rule = GroupRules.CleanRule(c.GetProperty("rule"))!;
        var kind = Enum.Parse<RuleKind>(Text(c, "kind")!, ignoreCase: true);
        var (day, minute) = (c.GetProperty("weekday").GetInt32(), c.GetProperty("minute").GetInt32());
        return ((c.GetProperty("out").GetBoolean(), c.GetProperty("slack2").GetBoolean()),
            (GroupRules.Allows(rule, kind, day, minute), GroupRules.Allows(rule, kind, day, minute, 2)));
    });

    [Fact]
    public void Files_AreTakenByTheirSizeAndTheConnection() => All(Rules.GetProperty("reception"), c =>
    {
        long? Limit(string key) => c.GetProperty(key) is { ValueKind: JsonValueKind.Number } n ? n.GetInt64() : null;
        return (Text(c, "out"), GroupRules.Reception(c.GetProperty("size").GetInt64(), c.GetProperty("metered").GetBoolean(), Limit("wifi"), Limit("mobile")).ToString().ToLowerInvariant());
    });

    [Fact]
    public void Versions() => All(Rules.GetProperty("older"), c => (c.GetProperty("out").GetBoolean(), GroupRules.IsOlder(Text(c, "app"), Text(c, "than")!)));

    [Fact]
    public void AddressesToRead() => All(Titles.GetProperty("links"), c => (Text(c, "open"), LinkTitles.AddressToRead(Text(c, "in")!)));

    [Fact]
    public void PageTitles() => All(Titles.GetProperty("pages"), c => (Text(c, "title"), LinkTitles.PageTitle(Convert.FromBase64String(Text(c, "body")!), Text(c, "type"))));

    [Fact]
    public void Names_SurviveAnything()
    {
        Assert.Equal("a\ufffdb", GroupRules.FolderName("a\ud800b"));
        Assert.Equal(40, GroupRules.FolderName(string.Concat(Enumerable.Repeat("😀", 100))).EnumerateRunes().Count());
        Assert.DoesNotContain('\ufffd', GroupRules.FolderName(string.Concat(Enumerable.Repeat("😀", 1000))));
        Assert.Null(GroupRules.AppName("\u200b \t"));
        Assert.Null(GroupRules.AppName(null));
        // .NET composes no text with one of these in it.
        Assert.Equal("\uac01\ufffeé", GroupRules.FolderName("\u1100\u1161\u11a8\ufffee\u0301"));
        Assert.Equal("é\ufffdé", GroupRules.FolderName("e\u0301\udc00e\u0301"));
        // Only what can be seen counts for the length.
        Assert.Equal("a b", GroupRules.FolderName(new string(' ', 5000) + "a" + string.Concat(Enumerable.Repeat(" \u200b", 5000)) + "b"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        // Composing this as a whole takes minutes.
        GroupRules.FolderName("e" + string.Concat(Enumerable.Repeat("\u0316\u0301", 2_000_000)));
        Assert.False(GroupRules.IsLink("https://" + new string('a', Wire.MaxText)));
        Assert.False(GroupRules.IsLink(new string(' ', Wire.MaxText)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), "took " + watch.Elapsed);
    }

    [Fact]
    public void Rules_AreKeptInOneForm_AndCompareByContent()
    {
        var work = new RuleTimes([5, 1, 1, 3], 540, 1080);
        var rule = GroupRules.CleanRule(new DeviceRule([RuleKind.Code, RuleKind.Link, RuleKind.Link], work))!;
        Assert.Equal(new DeviceRule([RuleKind.Link, RuleKind.Code], new RuleTimes([1, 3, 5], 540, 1080)), rule);
        Assert.NotEqual(rule, rule with { Kinds = null });
        Assert.NotEqual(rule, rule with { When = work });
        Assert.True(GroupRules.CleanRule(new DeviceRule(Enum.GetValues<RuleKind>()))!.IsEmpty);
        Assert.False(GroupRules.CleanRule(new DeviceRule([]))!.IsEmpty);
        foreach (var bad in new[] { new RuleTimes([], 0, 0), new RuleTimes([8], 0, 0), new RuleTimes([1], 0, 1440), new RuleTimes([1], -1, 0) })
            Assert.Null(GroupRules.CleanRule(new DeviceRule(null, bad)));
        // As it is written to disk.
        Assert.Equal(rule, JsonSerializer.Deserialize<DeviceRule>(JsonSerializer.Serialize(rule)));
        Assert.Contains("\"Link\"", JsonSerializer.Serialize(rule));
        // A kind that a later version stored is left out, and the rest still loads.
        Assert.Equal(rule, JsonSerializer.Deserialize<DeviceRule>(JsonSerializer.Serialize(rule).Replace("\"Link\"", "\"Video\",\"Link\",\"7\"")));
    }

    [Fact]
    public void KindsOfClips()
    {
        Clip Clip(string text) => new(Ids.New(), 0, Ids.New(), "text", Text: text);
        Assert.Equal(RuleKind.Link, GroupRules.KindOf(Clip(" https://example.com ")));
        Assert.Equal(RuleKind.Text, GroupRules.KindOf(Clip("see https://example.com")));
        Assert.Equal(RuleKind.Code, GroupRules.KindOf(Clip("482915") with { Otp = true }));
        Assert.Equal(RuleKind.Image, GroupRules.KindOf(new Clip(Ids.New(), 0, Ids.New(), "image")));
    }

    [Fact]
    public void Titles_ThatSayNoMoreThanTheLink_AreNone()
    {
        Assert.Equal("Example Domain", LinkTitles.Clean(" Example\n Domain ", "https://example.com/a"));
        Assert.Equal("a", LinkTitles.Clean("a", "https://www.example.com/a"));
        foreach (var title in new[] { "", " \u200b", "Example.com", "www.example.com", "https://example.com/a", "example.com/a", "https://example.com/a/", "http://www.EXAMPLE.com/" })
            Assert.Equal((title, ""), (title, LinkTitles.Clean(title, " https://www.example.com/a\n")));
    }

    /// <summary>A page is written by a stranger: whatever is in it, finding its title takes no time.</summary>
    [Fact]
    public void Pages_AreReadFast_HoweverTheyAreMade()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var piece in new[] { "<title>", "<", "<!--", "<a b='", "<meta charset", "<meta ", "&#x41;", "<script>", "\u0301\u0316", "=", "<a = = =" })
        {
            var page = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(piece, LinkTitles.MaxBody / piece.Length)));
            LinkTitles.PageTitle(page, "text/html");
            LinkTitles.PageTitle([.. "<title>"u8, .. page], "text/html; charset=" + piece);
        }
        Assert.Null(LinkTitles.AddressToRead("https://example.com/" + string.Concat(Enumerable.Repeat("a-", 4000))));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "took " + watch.Elapsed);
        // Only the first MiB counts.
        Assert.Equal("", LinkTitles.PageTitle([.. new byte[LinkTitles.MaxBody], .. "<title>Late</title>"u8], null));
    }

    /// <summary>A title that a page cuts off in the middle of a character ends where it ends all the same.</summary>
    [Theory]
    [InlineData("euc-kr", 949, "네이버 뉴스")]
    [InlineData("shift_jis", 932, "日本語のページ")]
    [InlineData("gb18030", 54936, "中文网页")]
    [InlineData("big5", 950, "中文網頁")]
    [InlineData("euc-jp", 51932, "日本語のページ")]
    public void HalfACharacter_DoesNotTakeTheEndOfTheTitleWithIt(string name, int page, string title)
    {
        var text = CodePagesEncodingProvider.Instance.GetEncoding(page)!.GetBytes(title);
        Assert.Equal(title, LinkTitles.PageTitle([.. "<title>"u8, .. text, .. "</title>"u8], "text/html; charset=" + name));
        Assert.Equal(title[..^1] + "\ufffd", LinkTitles.PageTitle([.. "<title>"u8, .. text[..^1], .. "</title><p>No title</p>"u8], "text/html; charset=" + name));
    }

    /// <summary>Redirects are checked without the step that removes tracking.</summary>
    [Theory]
    [InlineData("https://example.com/a?utm_source=x", true)]
    [InlineData("http://example.com/a", false)]
    [InlineData("https://127.0.0.1/", false)]
    [InlineData("https://router/", false)]
    [InlineData("https://example.com/login", false)]
    [InlineData("https://nas.LOCAL./", false)]
    [InlineData("https://example.com/to\u212aen/x", false)]
    [InlineData("javascript:alert(1)", false)]
    // What .NET asks for is the host in ASCII, and that can be an address in this network.
    [InlineData("https://192.168.0.\uff11/", false)]
    [InlineData("https://192\u3002168\u30020\u30021/", false)]
    [InlineData("https://192.168.0.1\u00ad/", false)]
    [InlineData("https://127.0.0.\u2460/", false)]
    [InlineData("https://router.\uff4cocal/", false)]
    [InlineData("https://router.l\u00adocal/", false)]
    [InlineData("https://router.lo\u200dcal/", false)]
    [InlineData("https://0300.0250.1/", false)]
    [InlineData("https://예시.kr/길", true)]
    [InlineData("https://пример.рф:443/", true)]
    public void Redirects(string url, bool readable) => Assert.Equal(readable, LinkTitles.IsReadable(url));
}
