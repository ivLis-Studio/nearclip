using System.Globalization;
using System.Text.Json;
using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>Every case of spec/text-tools.json (PROTOCOL.md §13.7) and of spec/image-location-vectors.json (§13.5).</summary>
public sealed class TextToolsTests
{
    static readonly JsonElement Vectors = Load("text-tools.json");

    static JsonElement Load(string name)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, name)));
        return doc.RootElement.Clone();
    }

    static string? Text(JsonElement e, string key) => e.GetProperty(key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    static TheoryData<string, string?> Cases(JsonElement cases)
    {
        var data = new TheoryData<string, string?>();
        foreach (var c in cases.EnumerateArray()) data.Add(Text(c, "in")!, Text(c, "out"));
        return data;
    }

    public static TheoryData<string, string?> Links() => Cases(Vectors.GetProperty("links"));

    [Theory]
    [MemberData(nameof(Links))]
    public void Links_LoseTheirTracking(string text, string? expected) => Assert.Equal(expected, TextTools.CleanLink(text));

    [Fact]
    public void Colors_AsHexRgbAndHsl()
    {
        foreach (var c in Vectors.GetProperty("colors").EnumerateArray())
        {
            var color = TextTools.Color(Text(c, "in")!);
            var expected = c.GetProperty("out");
            if (expected.ValueKind == JsonValueKind.Null) Assert.Null(color);
            else Assert.Equal((Text(expected, "hex"), Text(expected, "rgb"), Text(expected, "hsl")), (color?.Hex, color?.Rgb, color?.Hsl));
        }
        Assert.Equal((76, 91, 245, 128), TextTools.Color("rgb(76 91 245 / 50%)") is { } half ? (half.R, half.G, half.B, half.A) : default);
    }

    [Fact]
    public void Placeholders_AreFilledIn()
    {
        var placeholders = Vectors.GetProperty("placeholders");
        var values = placeholders.GetProperty("values").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        foreach (var c in placeholders.GetProperty("cases").EnumerateArray())
        {
            var text = Text(c, "in")!;
            Assert.Equal(Text(c, "out"), TextTools.Fill(text, values));
            Assert.Equal(Text(c, "out") != text, TextTools.HasPlaceholder(text));
        }
        Assert.Equal("", TextTools.Fill("{clipboard}", new Dictionary<string, string>()));
        // Doubled braces keep the word, so there is nothing to fill in there.
        Assert.Equal([(9, 6)], TextTools.Placeholders("{{date}} {time}"));
    }

    [Fact]
    public void Actions_AreFoundInReadingOrder()
    {
        var actions = Vectors.GetProperty("actions");
        var today = DateOnly.ParseExact(Text(actions, "today")!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        foreach (var c in actions.GetProperty("cases").EnumerateArray())
            Assert.Equal(c.GetProperty("out").EnumerateArray().Select(a => new TextAction(Text(a, "kind")!, Text(a, "value")!)), TextTools.Actions(Text(c, "in")!, today));
        Assert.Equal(5, TextTools.Actions(string.Join(' ', Enumerable.Range(0, 9).Select(i => $"a{i}@example.com")), today).Count);
        Assert.Empty(TextTools.Actions("a@example.com " + new string('x', 10_000), today));
    }

    /// <summary>Where a .NET pattern would differ from the reference: white space, letters without case, characters outside
    /// the BMP, and the user's culture.</summary>
    [Fact]
    public void Patterns_BehaveLikeTheReference()
    {
        var day = new DateOnly(2026, 12, 24);
        Assert.Null(TextTools.CleanLink("https://example.com/a?utm_source=x\x1f"));
        Assert.Equal("https://example.com/", TextTools.CleanLink("http\u017f://example.com/?m\u212at_tok=1")?.Replace('\u017f', 's'));
        Assert.Null(TextTools.CleanLink("https://example.com/?gcl\u0130d=1"));
        Assert.Empty(TextTools.Actions("http://😀😀", day));
        Assert.Equal("2026-12-31T15:00", Assert.Single(TextTools.Actions("12월 31일(😀😀😀) 오후 3시", day)).Value);
        Assert.Empty(TextTools.Actions("\u017fep 5", day));
        // English dates are read as ASCII: a long s is no letter there.
        Assert.Equal("2026-12-31", Assert.Single(TextTools.Actions("\u017fDec 31", day)).Value);
        Assert.Equal("2027-08-01", Assert.Single(TextTools.Actions("Aug 1\u017ft 10:00", day)).Value);
        var culture = CultureInfo.CurrentCulture;
        try
        {
            foreach (var name in new[] { "tr-TR", "th-TH", "ar-SA", "de-DE" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(name);
                Assert.Equal("https://example.com/", TextTools.CleanLink("https://example.com/?FBCLID=1"));
                Assert.Equal("rgba(76, 91, 245, 0.25)", TextTools.Color("RGBA(76, 91, 245, .25)")?.Rgb);
                Assert.Equal("2026-12-31T15:30", Assert.Single(TextTools.Actions("Dec 31, 3:30 PM", day)).Value);
            }
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public void LongTexts_AreFast()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var big = new string('a', Wire.MaxText);
        Assert.Null(TextTools.CleanLink("https://" + big));
        Assert.Null(TextTools.CleanLink("https://a/?" + big + " b"));
        Assert.Null(TextTools.Color("rgb(" + new string(' ', Wire.MaxText) + "x"));
        Assert.Null(TextTools.Color("#" + big));
        TextTools.Fill(new string('{', Wire.MaxText), new Dictionary<string, string>());
        TextTools.Actions(string.Concat(Enumerable.Repeat("가시 ", 1400)), new DateOnly(2026, 12, 24));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "took " + watch.Elapsed);
    }

    public static TheoryData<string, string, string> Images()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var c in Load("image-location-vectors.json").GetProperty("cases").EnumerateArray())
            data.Add(Text(c, "name")!, Text(c, "in")!, Text(c, "sha256")!);
        return data;
    }

    [Theory]
    [MemberData(nameof(Images))]
    public void Images_LoseTheirLocation(string name, string data, string sha)
    {
        var image = Convert.FromBase64String(data);
        var clean = ImageLocation.Remove(image);
        Assert.True(sha == Hex.Encode(NcCrypto.Sha256(clean)), name);
        // Nothing to remove: the same bytes, not a copy.
        Assert.Same(clean, ImageLocation.Remove(clean));
    }
}
