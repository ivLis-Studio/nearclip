using System.Globalization;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Model;

internal static class Format
{
    static DateTime Local(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;

    /// <summary>The culture's month-and-day pattern with an abbreviated month ("MMM d", "M월 d일", "M月d日", "d. MMM").</summary>
    static string MonthDay(CultureInfo culture) => culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM");

    static bool EastAsian(CultureInfo culture) => culture.TwoLetterISOLanguageName is "ko" or "ja" or "zh";

    /// <summary>The user's regional settings in Windows, whatever language Nearclip is set to. They can change while it runs.</summary>
    public static CultureInfo Regional
    {
        get
        {
            CultureInfo.CurrentCulture.ClearCachedData();
            var name = new char[85]; // LOCALE_NAME_MAX_LENGTH
            var length = Native.GetUserDefaultLocaleName(name, name.Length);
            try { return new CultureInfo(new string(name, 0, Math.Max(0, length - 1))); }
            catch (CultureNotFoundException) { return CultureInfo.CurrentCulture; }
        }
    }

    /// <summary>"Dec 31, 2026 3:30 PM", or only the day of an all-day event.</summary>
    public static string EventTime(CalendarEvent e)
    {
        var culture = Regional;
        return TextTools.MediumDate(e.Start, culture) + (e.AllDay ? "" : " " + TextTools.ShortTime(e.Start, culture));
    }

    /// <summary>"Dec 31, 2026 3:30 PM" for a moment (DESIGN.md §9.3).</summary>
    public static string FullTime(long ms) => EventTime(new CalendarEvent("", Local(ms), false));

    /// <summary>"Dec 31, 2026"</summary>
    public static string Date(DateOnly day) => TextTools.MediumDate(day.ToDateTime(TimeOnly.MinValue), Regional);

    /// <summary>The user's languages the way a browser sends them: "ko-KR, en-US;q=0.9".</summary>
    public static string AcceptedLanguages => string.Join(", ", Windows.System.UserProfile.GlobalizationPreferences.Languages.Take(5)
        .Select((language, i) => i == 0 ? language : FormattableString.Invariant($"{language};q={1 - i / 10.0:0.0}")));

    public static string Relative(long ms)
    {
        var delta = DateTime.Now - Local(ms);
        if (delta.TotalSeconds < 45) return Loc.S("Time_JustNow");
        if (delta.TotalMinutes < 60) return Loc.F("Time_Minutes", Math.Max(1, (int)Math.Round(delta.TotalMinutes)));
        if (delta.TotalHours < 24) return Loc.F("Time_Hours", (int)delta.TotalHours);
        var days = (DateTime.Today - Local(ms).Date).Days;
        if (days == 1) return Loc.S("Time_Yesterday");
        if (days < 7) return Loc.F("Time_Days", days);
        return Local(ms).ToString(MonthDay(CultureInfo.CurrentUICulture), CultureInfo.CurrentUICulture);
    }

    public static string LastSeen(long? ms)
    {
        if (ms is not > 0) return Loc.S("Devices_NotNearby");
        var rel = Relative(ms.Value);
        // "Last seen just now / yesterday" (English relative phrases start lowercase mid-sentence).
        if (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en" && rel.Length > 1 && !char.IsDigit(rel[0]))
            rel = char.ToLowerInvariant(rel[0]) + rel[1..];
        return Loc.F("Devices_LastSeen", rel);
    }

    public static string DaySection(long ms)
    {
        var d = Local(ms).Date;
        var days = (DateTime.Today - d).Days;
        if (days <= 0) return Loc.S("Section_Today");
        if (days == 1) return Loc.S("Section_Yesterday");
        var culture = CultureInfo.CurrentUICulture;
        if (days < 7) return culture.DateTimeFormat.GetDayName(d.DayOfWeek);
        return d.ToString(EastAsian(culture) ? MonthDay(culture) + " (ddd)" : "ddd, " + MonthDay(culture), culture);
    }

    public static string Bytes(long n)
    {
        if (n < 1024) return n + " B";
        if (n < 1024 * 1024) return (n / 1024.0).ToString("0", CultureInfo.CurrentUICulture) + " KB";
        return (n / 1048576.0).ToString("0.0", CultureInfo.CurrentUICulture) + " MB";
    }

    /// <summary>"12 / 26 MB"</summary>
    public static string Megabytes(long done, long all) => $"{done / 1048576} / {all / 1048576} MB";

    /// <summary>What a sensitive item shows instead of its text (DESIGN.md §7.1).</summary>
    public static string SensitiveTitle(Clip c) => c.Sensitive switch
    {
        "card" => Loc.F("Sensitive_Card", SensitiveText.CardSuffix(c.Text) ?? LastDigits(c.Text ?? "")),
        "token" => Loc.S("Sensitive_Token"),
        "privatekey" => Loc.S("Sensitive_PrivateKey"),
        "rrn" => Loc.S("Sensitive_Rrn"),
        _ => Loc.S("Sensitive_Other"),
    };

    static string LastDigits(string text)
    {
        var digits = new string(text.Where(char.IsAsciiDigit).ToArray());
        return digits.Length >= 4 ? digits[^4..] : "••••";
    }

    /// <summary>"Deleted in 9 min" / "Deleted in under a minute".</summary>
    public static string DeletedIn(long expiresAt)
    {
        var left = expiresAt - Clock.NowMs();
        return left < 60_000 ? Loc.S("Sensitive_DeletedSoon") : Loc.F("Sensitive_DeletedIn", (int)Math.Ceiling(left / 60_000.0));
    }

    /// <summary>First lines of a text, trimmed, for a two-line preview. The rest of it, which can be megabytes, is not looked at.</summary>
    public static string Preview(string text, int maxLines = 2)
    {
        const int most = 400;
        var lines = new List<string>();
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (lines.Count == maxLines) break;
            if (line.Trim(" \t") is { Length: > 0 } words) lines.Add(words[..Math.Min(words.Length, most + 1)].ToString());
        }
        var joined = string.Join("\n", lines);
        return joined.Length > most ? joined[..most] + "…" : joined;
    }

    /// <summary>"#4C5BF5"</summary>
    public static string ColorTitle(ClipItem item) => item.Text.Trim() is var text && text.StartsWith('#') ? text.ToUpperInvariant() : text;

    /// <summary>What an item is, in one line.</summary>
    public static string ShortTitle(ClipItem item) => item.Kind switch
    {
        ClipKind.Image => Loc.S("Kind_Image"),
        ClipKind.Link => item.Title ?? item.Link!.Host,
        _ => Preview(item.Text, 1),
    };

    public static string GroupedCode(string code) => code.Length == 6 ? code[..3] + " " + code[3..] : code;

    public static string PlatformName(string platform, string? model = null) => platform switch
    {
        "mac" => "Mac",
        "win" => "Windows PC",
        "android" => "Android",
        "ios" => (model ?? "").StartsWith("iPad", StringComparison.Ordinal) ? "iPad" : "iPhone",
        _ => "Nearclip CLI",
    };

    /// <summary>Segoe Fluent Icons glyph for a device platform.</summary>
    public static string PlatformGlyph(string platform, string? model = null) => platform switch
    {
        "mac" => "\uE7F8",       // DeviceLaptopNoPic
        "win" => "\uE7F4",       // TVMonitor (desktop PC)
        "android" => "\uE8EA",   // CellPhone
        "ios" => (model ?? "").StartsWith("iPad", StringComparison.Ordinal) ? "\uE70A" : "\uE8EA",
        _ => "\uE756",           // CommandPrompt
    };

    /// <summary>Segoe Fluent Icons glyph of a battery level, with a bolt while it charges.</summary>
    public static string BatteryGlyph(BatteryStatus battery) => ((char)((battery.Charging, battery.Level / 10) switch
    {
        (true, >= 10) => 0xEA93,
        (true, 9) => 0xE83E,
        (true, var tenth) => 0xE85A + tenth,
        (false, >= 10) => 0xE83F,
        (false, var tenth) => 0xE850 + tenth,
    })).ToString();

    /// <summary>"Battery 82%" / "Charging, 82%", for screen readers.</summary>
    public static string BatteryText(BatteryStatus battery) => Loc.F(battery.Charging ? "BatteryCharging" : "BatteryA11y", battery.Level);

    public static Uri? Link(string raw)
    {
        var t = raw.Trim();
        if (t.Length >= 2048 || t.Any(char.IsWhiteSpace)) return null;
        if (Uri.TryCreate(t, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && u.Host.Length > 0) return u;
        if (t.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate("https://" + t, UriKind.Absolute, out var w) && w.Host.Contains('.')) return w;
        return null;
    }
}
