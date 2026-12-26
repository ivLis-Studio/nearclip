using System.Text;
using System.Text.Json;
using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>Every case of spec/group-rules.json (PROTOCOL.md §14.2, §14.5, §14.6), of spec/link-titles.json (§14.4, §15.3) and of
/// spec/search.json (§15.2, §15.4), and what those cannot say about .NET.</summary>
public sealed class GroupRulesTests
{
    static readonly JsonElement Rules = Load("group-rules.json"), Titles = Load("link-titles.json"), Searches = Load("search.json");

    internal static JsonElement Load(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, name)));
        return doc.RootElement.Clone();
    }

    internal static string? Text(JsonElement e, string key) => e.GetProperty(key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    internal static string[] Texts(JsonElement e, string key) => e.GetProperty(key).EnumerateArray().Select(x => x.GetString()!).ToArray();

    static string Json(DeviceRule? rule) => rule is null ? "null" : Encoding.UTF8.GetString(WireJson.Object(w => WireJson.WriteRule(w, rule)));

    /// <summary>Runs all cases and names every one that differs.</summary>
    internal static void All(JsonElement cases, Func<JsonElement, (object? Expected, object? Actual)> run)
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
    public void PagePictures()
    {
        var page = Text(Titles, "page")!;
        All(Titles.GetProperty("pages"), c => (Text(c, "picture"), LinkTitles.PagePicture(Convert.FromBase64String(Text(c, "body")!), Text(c, "type"), page)));
        All(Titles.GetProperty("pictures"), c => (Text(c, "out"), LinkTitles.PictureAddress(Text(c, "in")!, page)));
    }

    [Fact]
    public void Addresses_ShowTheirLetters() => All(Titles.GetProperty("addresses"), c => (Text(c, "out"), LinkTitles.Legible(Text(c, "in")!)));

    [Fact]
    public void Searches_FindWhatAWordStandsFor() => All(Searches.GetProperty("find"), c => (Text(c, "out"), Search.Find(Text(c, "word")!, Text(c, "text")!)));

    [Fact]
    public void Searches_PutTheBestFirst() => All(Searches.GetProperty("rank"), c =>
        (c.GetProperty("out") is { ValueKind: JsonValueKind.Number } rank ? rank.GetInt32() : null, Search.Rank(Text(c, "query")!, Texts(c, "keywords"), Texts(c, "fields"))));

    [Fact]
    public void Keywords_AreCleaned() => All(Searches.GetProperty("keywords"), c =>
        (string.Join('|', Texts(c, "out")), string.Join('|', Search.CleanKeywords(Texts(c, "in")))));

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
            LinkTitles.PagePicture([.. "<meta property='og:image' content='"u8, .. page], "text/html", "https://example.com");
        }
        Assert.Null(LinkTitles.AddressToRead("https://example.com/" + string.Concat(Enumerable.Repeat("a-", 4000))));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "took " + watch.Elapsed);
        // Only the first 2 MiB count.
        Assert.Equal("", LinkTitles.PageTitle([.. new byte[LinkTitles.MaxBody], .. "<title>Late</title>"u8], null));
    }

    /// <summary>Reading ends as soon as title and picture are known, or where the text of the page begins. What is cut off at that moment never
    /// counts: at no place is the answer another one than that for the whole page.</summary>
    [Theory]
    [InlineData("<meta property='og:title' content='A > b'><meta property='og:image' content='https://cdn.example.com/a.png?w=1&amp;h=2'>", "A > b", "https://cdn.example.com/a.png?w=1&h=2", true)]
    [InlineData("<title>Page</title><meta name=twitter:image content=/a/b.png><body class='x'>", "Page", "https://example.com/a/b.png", true)]
    [InlineData("<title>Page</title><script>if (a<body) b('<title>')</script><body>", "Page", null, true)]
    [InlineData("<title>Only a title</title><meta property='og:image' content='http://localhost/x.png'>", "Only a title", null, false)]
    [InlineData("<meta property='og:image' content='https://cdn.example.com/a.png'><title>No og:title</title>", "No og:title", "https://cdn.example.com/a.png", false)]
    public void APage_IsReadOnlyAsFarAsItCounts(string head, string title, string? picture, bool early)
    {
        const string page = "https://example.com/news/";
        var start = Encoding.UTF8.GetBytes("<html><!--" + new string('-', 4096) + ">" + head);
        byte[] whole = [.. start, .. Encoding.UTF8.GetBytes("<p>" + new string('x', 200) + "</p>")];
        Assert.Equal((title, picture), LinkTitles.ReadPage(whole, "text/html", page, more: false));
        var answers = Enumerable.Range(0, whole.Length).Select(end => LinkTitles.ReadPage(whole.AsSpan(0, end), "text/html", page, more: true)).ToList();
        Assert.All(answers.OfType<(string, string?)>(), answer => Assert.Equal((title, picture), answer));
        // One more character shows that the last tag is complete.
        Assert.Equal((null, early), (answers[start.Length - 1], answers[start.Length + 1] is not null));
        // It can say anywhere in the first 4 KB how it is written, so nothing is read before those are here.
        Assert.Null(LinkTitles.ReadPage("<title>x</title><body> "u8, "text/html", page, more: true));
    }

    /// <summary>Texts are megabytes long, and the search goes through all of them with every key: it neither copies them nor takes long.</summary>
    [Fact]
    public void LongTexts_AreSearchedWhereTheyAre()
    {
        var texts = new[] { "국민은행 계좌번호 000000 회의실에서 복사한 글이에요. ", "The quick brown fox jumps over the lazy dog, twice. ", "eeeeeeeeeeeeeee ", "가나다라마바사아자차카타파하 " }
            .Select(line => Search.Compose(string.Concat(Enumerable.Repeat(line, 2_000_000 / line.Length)))).ToList();
        foreach (var query in new[] { "ㅎㅊ", "각", "ez", "the slow", "계좌 1234", "ㄳ", "😀", "zebra", new string('e', 200) + "x" })
        {
            var search = new SearchQuery(query);
            search.Rank([], ["warm up"]);
            var (before, watch) = (GC.GetAllocatedBytesForCurrentThread(), System.Diagnostics.Stopwatch.StartNew());
            foreach (var text in texts) Assert.Null(search.Rank([], [text]));
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000 && watch.Elapsed < TimeSpan.FromSeconds(3), $"{query}: {watch.Elapsed}");
        }
    }

    [Fact]
    public void Searches_TakeAnyText()
    {
        // Capitals beyond the first 65,536 characters, and what is no text.
        Assert.Equal("\U0001E900b", Search.Find("\U0001E922B", "a\U0001E900b"));
        Assert.Equal("\U0001E922", Search.Find("\U0001E900", "a\U0001E922b"));
        Assert.Equal("b", Search.Find("B", "a\ud800b\udc00"));
        Assert.Equal("\ud800", Search.Find("\ud800", "a\ud800b"));
        Assert.Equal("é", Search.Find("É", "\ufffee\u0301"));
        Assert.Null(Search.Find("i", "İ"));
        Assert.Equal(["a\ufffdb"], Search.CleanKeywords(["a\ud800b", "a\udc00b"]));

        Assert.Equal([true, true, false], new[] { "계좌", "국민은행 모임통장", "가계" }.Select(new SearchQuery("계ㅈ #모임 none").Finds));
        Assert.Equal([true, true, false], new[] { "계좌 번호", "내 계좌", "가계" }.Select(new SearchQuery("none ＃계ㅈ").Finds));
        Assert.Equal([true, true, false], new[] { "가구", "내 가구", "가수" }.Select(new SearchQuery("각").Finds));
        Assert.False(new SearchQuery(" ").Finds("x"));
        Assert.Equal((2, 1), new SearchQuery("x ㄴ 가").FirstIn("가 나"));
        Assert.Null(new SearchQuery("").FirstIn("x"));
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
