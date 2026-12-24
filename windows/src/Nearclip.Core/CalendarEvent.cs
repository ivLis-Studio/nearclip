using System.Globalization;
using System.Text;

namespace Nearclip.Core;

/// <summary>A calendar event made from a date in a text (DESIGN.md §8.1) and written as an iCalendar file (RFC 5545), which
/// the user's calendar app opens for them to save.</summary>
/// <param name="Start">Local time; midnight for an all-day event.</param>
public sealed record CalendarEvent(string Title, DateTime Start, bool AllDay)
{
    const int MaxTitle = 80;
    const int MaxLine = 75;

    public DateTime End => AllDay ? Start.AddDays(1) : Start.AddHours(1);

    /// <param name="date">The value of a date action (PROTOCOL.md §13.7): <c>2026-12-31</c> or <c>2026-12-31T15:30</c>.</param>
    public static CalendarEvent? From(string date, string text)
    {
        var allDay = !date.Contains('T');
        if (!DateTime.TryParseExact(date, allDay ? "yyyy-MM-dd" : "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)) return null;
        var title = text.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? "";
        return new CalendarEvent(Utf8.TruncateChars(title, MaxTitle).TrimEnd(), start, allDay);
    }

    /// <summary>The event as an .ics file. Its times have no time zone: they are the reader's local time.</summary>
    public string ToIcs(DateTime utcNow)
    {
        var time = AllDay ? ";VALUE=DATE:{0:yyyyMMdd}" : ":{0:yyyyMMdd'T'HHmmss}";
        var ics = new StringBuilder();
        foreach (var line in new[]
                 {
                     "BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//ivLis Studio//Nearclip//EN", "BEGIN:VEVENT", "UID:" + Ids.New(),
                     "DTSTAMP:" + utcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture),
                     "DTSTART" + string.Format(CultureInfo.InvariantCulture, time, Start), "DTEND" + string.Format(CultureInfo.InvariantCulture, time, End),
                     "SUMMARY:" + Escape(Title), "END:VEVENT", "END:VCALENDAR",
                 })
            AppendFolded(ics, line);
        return ics.ToString();
    }

    /// <summary>A TEXT value (RFC 5545 §3.3.11).</summary>
    static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (var c in text.ReplaceLineEndings("\n"))
            if (c == '\n') escaped.Append("\\n");
            else if (c is '\\' or ';' or ',') escaped.Append('\\').Append(c);
            else if (c == '\t' || !char.IsControl(c)) escaped.Append(c);
        return escaped.ToString();
    }

    /// <summary>Lines are at most 75 bytes; a longer one goes on after a line break and a space (RFC 5545 §3.1).</summary>
    static void AppendFolded(StringBuilder ics, string line)
    {
        var bytes = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > MaxLine)
            {
                ics.Append("\r\n ");
                bytes = 1;
            }
            ics.Append(rune);
            bytes += rune.Utf8SequenceLength;
        }
        ics.Append("\r\n");
    }
}
