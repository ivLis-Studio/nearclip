using System.Globalization;
using System.Text;
using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>What the Windows app makes of texts: calendar files, recognized text, filled-in snippets and versions
/// (DESIGN.md §8).</summary>
public sealed class AppTextTests
{
    static readonly DateTime Stamp = new(2026, 12, 24, 1, 2, 3, DateTimeKind.Utc);

    static string[] Lines(CalendarEvent e) => e.ToIcs(Stamp).Split("\r\n");

    [Fact]
    public void CalendarEvent_AtATimeOrAllDay()
    {
        var meeting = CalendarEvent.From("2026-12-31T23:30", "\r\n  Meeting with Junseo  \r\nDec 31, 11:30 PM")!;
        Assert.Equal("Meeting with Junseo", meeting.Title);
        var lines = Lines(meeting);
        Assert.Equal(["BEGIN:VCALENDAR", "VERSION:2.0"], lines[..2]);
        Assert.Contains("DTSTAMP:20261224T010203Z", lines);
        Assert.Contains("DTSTART:20261231T233000", lines);
        Assert.Contains("DTEND:20270101T003000", lines);
        Assert.Contains("SUMMARY:Meeting with Junseo", lines);
        Assert.Equal(["END:VCALENDAR", ""], lines[^2..]);

        var allDay = Lines(CalendarEvent.From("2026-12-31", "Party")!);
        Assert.Contains("DTSTART;VALUE=DATE:20261231", allDay);
        Assert.Contains("DTEND;VALUE=DATE:20270101", allDay);
        Assert.Null(CalendarEvent.From("2026-13-01", "x"));
        Assert.Null(CalendarEvent.From("tomorrow", "x"));
    }

    [Fact]
    public void CalendarEvent_TextIsEscapedAndFolded()
    {
        Assert.Contains(@"SUMMARY:a\\b\; c\, d:\ne", Lines(new CalendarEvent("a\\b; c, d:\r\ne\u0007", Stamp, true)));
        var title = CalendarEvent.From("2026-12-31", string.Concat(Enumerable.Repeat("연말 모임😀", 30)))!.Title;
        Assert.Equal(80, new StringInfo(title).LengthInTextElements);
        // Cut between two words, it does not end with the space.
        Assert.Equal(new string('a', 79), CalendarEvent.From("2026-12-31", new string('a', 79) + " and more")!.Title);
        var ics = new CalendarEvent(title, Stamp, true).ToIcs(Stamp);
        Assert.All(ics.Split("\r\n"), line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75, line));
        Assert.DoesNotContain('\ufffd', ics);
        Assert.Contains("SUMMARY:" + title + "\r\n", ics.Replace("\r\n ", ""));
    }

    [Theory]
    [InlineData("Total 42,000 won", "Total", "42,000", "won")]
    [InlineData("日本語の設定", "日", "本", "語", "の", "設", "定")]
    [InlineData("第3章、Windowsの設定", "第", "3", "章", "、", "Windows", "の", "設", "定")]
    [InlineData("오늘 회의 3시", "오늘", "회의", "3시")]
    [InlineData("김치 漢字", "김치", "漢", "字")]
    [InlineData("𠮷野家", "𠮷", "野", "", "家")]
    public void RecognizedWords_AreJoined(string line, params string[] words) => Assert.Equal(line, RecognizedText.Join(words));

    [Fact]
    public void RecognizedText_ShowsTheMatchingLine()
    {
        const string text = "Invoice 2024-113\nTotal 42,000\n합계 ４２，０００원";
        static string? Find(string text, string query) => RecognizedText.Find(text, new SearchQuery(query));
        Assert.Equal("Total 42,000", Find(text, "total"));
        Assert.Equal("Invoice 2024-113", Find(text, "113"));
        Assert.Equal("Total 42,000", Find(text, "４２"));
        Assert.Equal("합계 ４２，０００원", Find(text, "ㅎㄱ"));
        // The first word that is in there: the others can be in the name of the device or a keyword.
        Assert.Equal("합계 ４２，０００원", Find(text, "iphone 합ㄱ invoice"));
        Assert.Null(Find(text, "receipt"));
        Assert.Null(Find(text, " "));

        var line = string.Join(' ', Enumerable.Range(100, 60)) + " needle " + string.Join(' ', Enumerable.Range(200, 60));
        var found = Find("first\n" + line + "\nlast", "NEEDLE")!;
        Assert.StartsWith("…", found);
        Assert.EndsWith("…", found);
        Assert.InRange(found.Length, 50, 64);
        Assert.InRange(found.IndexOf("needle", StringComparison.Ordinal), 1, 20);
        Assert.StartsWith("needle", Find("needle " + line, "needle"));
        // Never half of a character.
        for (var i = 0; i < 4; i++)
        {
            var emoji = Find(new string('a', i) + string.Concat(Enumerable.Repeat("😀", 60)) + "x" + string.Concat(Enumerable.Repeat("😀", 60)), "x")!;
            Assert.DoesNotContain('\ufffd', Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(emoji)));
        }
    }

    [Theory]
    [InlineData("dddd, MMMM d, yyyy", "Dec 31, 2026")]
    [InlineData("dddd, d. MMMM yyyy", "31. Dec 2026")]
    [InlineData("yyyy'년' M'월' d'일' dddd", "2026년 12월 31일")]
    [InlineData("yyyy'年'M'月'd'日'", "2026年12月31日")]
    [InlineData("dddd, d' de 'MMMM' de 'yyyy", "31 Dec 2026")]
    [InlineData("dddd, d 'de' MMMM 'de' yyyy", "31 Dec 2026")]
    [InlineData("yyyy, dddd, MMMM d", "2026, Dec 31")]
    [InlineData("dddd", "12/31/2026")]
    public void SnippetDate_FollowsTheRegionalLongDate(string pattern, string expected)
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        culture.DateTimeFormat.LongDatePattern = pattern;
        culture.DateTimeFormat.ShortDatePattern = "M/d/yyyy";
        culture.DateTimeFormat.ShortTimePattern = "h:mm\u202ftt";
        var values = TextTools.PlaceholderValues(new DateTime(2026, 12, 31, 15, 5, 0), culture, null);
        Assert.Equal(expected + " | 3:05 PM | Thursday | ", TextTools.Fill("{date} | {time} | {weekday} | {clipboard}", values));
    }

    [Theory]
    [InlineData("1.5.0", "1.6.0", true)]
    [InlineData("1.6.0", "1.6.2", false)]
    [InlineData("1.10", "1.9.1", false)]
    [InlineData("0.9.9", "1.0.0", true)]
    [InlineData("beta", "1.6.0", false)]
    [InlineData(null, "1.6.0", false)]
    public void OlderVersions_AreNoticed(string? theirs, string ours, bool older) =>
        Assert.Equal(older, new MemberRecord(Ids.New(), "Pixel", "android", null, theirs, 0, 0, false).HasOlderAppThan(ours));
}
