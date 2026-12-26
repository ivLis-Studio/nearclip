using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Nearclip.Core;

/// <summary>A color as HEX, RGB and HSL, and its channels.</summary>
public sealed record TextColor(string Hex, string Rgb, string Hsl, byte R, byte G, byte B, byte A);

/// <summary>Something a text offers to do. <see cref="Kind"/>: <c>url</c>, <c>email</c>, <c>phone</c>, <c>address</c> or
/// <c>date</c> (<c>2026-12-31</c> or <c>2026-12-31T15:30</c>).</summary>
public sealed record TextAction(string Kind, string Value);

/// <summary>Links without tracking, colors, placeholders in snippets and things to act on (PROTOCOL.md §13.7; reference:
/// spec/text_tools.py, vectors: spec/text-tools.json).</summary>
/// <remarks>The patterns spell out what Python's do and .NET's do not: <c>\s</c> with U+001C–U+001F, the four letters
/// outside ASCII that match ASCII ones without case, and a character outside the BMP counting as one.</remarks>
public static partial class TextTools
{
    const int TimeLimit = 1000;
    internal const string Space = @"\t-\r\x1c-\x20\x85\xa0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000";
    /// <summary>Python's <c>[a-z]</c> without case.</summary>
    const string Letter = @"[a-z\u0130\u0131\u017f\u212a]";
    /// <summary>Ends a class of the form <c>(?&gt;[^…</c>, so that a surrogate pair counts as one character.</summary>
    const string OrPair = @"\ud800-\udfff]|[\ud800-\udbff][\udc00-\udfff]|[\ud800-\udfff])";
    const RegexOptions NoCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    internal static readonly char[] LineSpace = [' ', '\t', '\r', '\n'];

    internal static bool IsSpace(char c) => char.IsWhiteSpace(c) || c is >= '\x1c' and <= '\x1f';

    static string Strip(string s)
    {
        int start = 0, end = s.Length;
        while (start < end && IsSpace(s[start])) start++;
        while (end > start && IsSpace(s[end - 1])) end--;
        return s[start..end];
    }

    /// <summary>Lowercase for comparing with ASCII names: outside ASCII only the Kelvin sign becomes an ASCII letter.</summary>
    internal static string Lower(string s) => string.Create(s.Length, s, static (to, from) =>
    {
        for (var i = 0; i < to.Length; i++)
            to[i] = from[i] is >= 'A' and <= 'Z' ? (char)(from[i] | 0x20) : from[i] == '\u212a' ? 'k' : from[i];
    });

    // ---- links ----

    static readonly HashSet<string> Tracking = new((
        "fbclid gclid gclsrc gbraid wbraid dclid msclkid yclid twclid ttclid igshid igsh mc_cid mc_eid _hsenc _hsmi " +
        "__hstc __hssc __hsfp hsctatracking mkt_tok vero_id vero_conv oly_anon_id oly_enc_id li_fat_id wickedid s_cid srsltid " +
        "napm n_media n_query n_rank n_ad_group n_ad n_keyword_id n_keyword n_campaign_type ref_src ref_url _branch_match_id " +
        "_branch_referrer epik").Split(' '), StringComparer.Ordinal);
    static readonly string[] TrackingPrefixes = ["utm_", "mtm_", "pk_", "hsa_"];
    static readonly Dictionary<string, string[]> TrackingByHost = new(StringComparer.Ordinal)
    {
        ["youtube.com"] = ["si", "feature", "pp", "ab_channel"], ["music.youtube.com"] = ["si", "feature"], ["youtu.be"] = ["si", "feature"],
        ["open.spotify.com"] = ["si"], ["x.com"] = ["s", "t"], ["twitter.com"] = ["s", "t"],
        ["tiktok.com"] = ["_t", "_r", "is_from_webapp", "sender_device", "is_copy_url"],
        ["coupang.com"] = ["traceid", "wpcid", "wref", "wtime"],
    };

    // Atomic groups: the same matches as the reference, without its backtracking on long texts.
    [GeneratedRegex(@"\Ahttp[s\u017f]?://((?>[^/?#" + Space + @"]+))(?>[^?#" + Space + @"]*)\?((?>[^#" + Space + @"]*))(#(?>[^" + Space + @"]*))?\z", NoCase, TimeLimit)]
    private static partial Regex LinkWithQuery();

    /// <summary>The link without tracking parameters, or null when the text is not one http(s) link or has nothing to
    /// remove.</summary>
    public static string? CleanLink(string text)
    {
        var url = text.Trim(LineSpace);
        Match m;
        try { m = LinkWithQuery().Match(url); }
        catch (RegexMatchTimeoutException) { return null; }
        if (!m.Success) return null;
        var host = m.Groups[1].Value;
        host = Lower(host[(host.LastIndexOf('@') + 1)..].Split(':')[0]);
        foreach (var prefix in new[] { "www.", "m." })
            if (host.StartsWith(prefix, StringComparison.Ordinal)) host = host[prefix.Length..];
        var own = TrackingByHost.GetValueOrDefault(host) ?? [];
        var pieces = m.Groups[2].Value.Split('&');
        var kept = pieces.Where(piece =>
        {
            var name = Lower(piece.Split('=', 2)[0]);
            return !Tracking.Contains(name) && !TrackingPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)) && !own.Contains(name);
        }).ToArray();
        if (kept.Length == pieces.Length) return null;
        return url[..(m.Groups[2].Index - 1)] + (kept.Any(k => k.Length > 0) ? "?" + string.Join('&', kept) : "") + m.Groups[3].Value;
    }

    // ---- colors ----

    [GeneratedRegex(@"\A(?:[0-9]{1,3}(?:\.[0-9]{1,4})?|\.[0-9]{1,4})\z", RegexOptions.CultureInvariant, TimeLimit)]
    private static partial Regex ColorNumber();

    static int Round(double x) => (int)Math.Floor(x + 0.5);

    static double? Number(string s) => ColorNumber().IsMatch(s) ? double.Parse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) : null;

    static int? Alpha(string? s)
    {
        if (s is null) return 255;
        var percent = s.EndsWith('%');
        if (Number(percent ? s[..^1] : s) is not { } v) return null;
        if (percent) v /= 100;
        return v <= 1 ? Round(v * 255) : null;
    }

    static (int R, int G, int B, int A)? ParseColor(string text)
    {
        var t = text.Trim(LineSpace);
        if (t.StartsWith('#'))
        {
            if (t.Length is < 4 or > 9 || !t.AsSpan(1).ContainsOnlyHex()) return null;
            var h = t[1..];
            if (h.Length is 3 or 4) h = string.Concat(h.Select(c => new string(c, 2)));
            if (h.Length == 6) h += "ff";
            if (h.Length != 8) return null;
            var v = uint.Parse(h, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            return ((int)(v >> 24), (int)(v >> 16 & 255), (int)(v >> 8 & 255), (int)(v & 255));
        }
        if (t.Length < 5 || t[^1] != ')' || (t[0] | 0x20) is not ('r' or 'h')) return null;
        t = Lower(t);
        var rgb = t.StartsWith("rgb", StringComparison.Ordinal);
        if (!rgb && !t.StartsWith("hsl", StringComparison.Ordinal)) return null;
        var open = t[3] == 'a' ? 4 : 3;
        if (t[open] != '(') return null;
        var body = Strip(t[(open + 1)..^1]);
        if (body.AsSpan().ContainsAny('(', ')')) return null;
        List<string> parts;
        if (body.Contains(',')) parts = body.Split(',').Select(Strip).ToList();
        else
        {
            var slash = body.IndexOf('/');
            parts = Words(slash < 0 ? body : body[..slash]);
            if (slash >= 0 && Strip(body[(slash + 1)..]) is { Length: > 0 } alpha) parts.Add(alpha);
        }
        if (parts.Count is not (3 or 4) || Alpha(parts.Count == 4 ? parts[3] : null) is not { } a) return null;
        if (rgb)
        {
            var channels = new int[3];
            for (var i = 0; i < 3; i++)
            {
                var percent = parts[i].EndsWith('%');
                if (Number(percent ? parts[i][..^1] : parts[i]) is not { } v || v > (percent ? 100 : 255)) return null;
                channels[i] = percent ? Round(v * 255 / 100) : Round(v);
            }
            return (channels[0], channels[1], channels[2], a);
        }
        if (Number(parts[0].EndsWith("deg", StringComparison.Ordinal) ? parts[0][..^3] : parts[0]) is not { } hue || hue > 360 ||
            !parts[1].EndsWith('%') || !parts[2].EndsWith('%') ||
            Number(parts[1][..^1]) is not { } s || Number(parts[2][..^1]) is not { } l || s > 100 || l > 100) return null;
        s /= 100;
        l /= 100;
        hue %= 360;
        double Channel(int n)
        {
            var k = (n + hue / 30) % 12;
            return l - s * Math.Min(l, 1 - l) * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1));
        }
        return (Round(Channel(0) * 255), Round(Channel(8) * 255), Round(Channel(4) * 255), a);
    }

    static List<string> Words(string s)
    {
        var words = new List<string>();
        for (var i = 0; i < s.Length;)
        {
            if (IsSpace(s[i])) { i++; continue; }
            var start = i;
            while (i < s.Length && !IsSpace(s[i])) i++;
            words.Add(s[start..i]);
        }
        return words;
    }

    static bool ContainsOnlyHex(this ReadOnlySpan<char> s)
    {
        foreach (var c in s) if (!char.IsAsciiHexDigit(c)) return false;
        return true;
    }

    /// <summary>The color a text consists of (<c>#RGB</c> … <c>#RRGGBBAA</c>, <c>rgb()</c>, <c>hsl()</c>), or null.</summary>
    public static TextColor? Color(string text)
    {
        if (ParseColor(text) is not var (r, g, b, a)) return null;
        int hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b));
        var l = (hi + lo) / 510.0;
        var d = (hi - lo) / 255.0;
        var s = hi == lo ? 0 : d / (1 - Math.Abs(2 * l - 1));
        double h;
        if (hi == lo) h = 0;
        else if (hi == r)
        {
            var sixth = (g - b) / (double)(hi - lo) % 6;
            h = 60 * (sixth < 0 ? sixth + 6 : sixth);
        }
        else if (hi == g) h = 60 * ((b - r) / (double)(hi - lo) + 2);
        else h = 60 * ((r - g) / (double)(hi - lo) + 4);
        var alpha = (Round(a / 255.0 * 100) / 100.0).ToString("0.##", CultureInfo.InvariantCulture);
        var hsl = FormattableString.Invariant($"{Round(h) % 360}, {Round(s * 100)}%, {Round(l * 100)}%");
        var hex = FormattableString.Invariant($"#{r:X2}{g:X2}{b:X2}");
        var rgb = FormattableString.Invariant($"{r}, {g}, {b}");
        return a == 255
            ? new TextColor(hex, $"rgb({rgb})", $"hsl({hsl})", (byte)r, (byte)g, (byte)b, (byte)a)
            : new TextColor(hex + a.ToString("X2", CultureInfo.InvariantCulture), $"rgba({rgb}, {alpha})", $"hsla({hsl}, {alpha})", (byte)r, (byte)g, (byte)b, (byte)a);
    }

    // ---- placeholders in snippets ----

    [GeneratedRegex(@"\{\{(date|time|weekday|clipboard)\}\}|\{(date|time|weekday|clipboard)\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    /// <summary>Whether <see cref="Fill"/> changes the text.</summary>
    public static bool HasPlaceholder(string text) => Placeholder().IsMatch(text);

    /// <summary>The placeholders <see cref="Fill"/> replaces with a value, where they are in the text.</summary>
    public static IEnumerable<(int Start, int Length)> Placeholders(string text)
    {
        for (var m = Placeholder().Match(text); m.Success; m = m.NextMatch())
            if (m.Groups[2].Success) yield return (m.Index, m.Length);
    }

    /// <summary>Replaces <c>{date}</c>, <c>{time}</c>, <c>{weekday}</c> and <c>{clipboard}</c>. Doubled braces keep the
    /// word: <c>{{date}}</c> becomes <c>{date}</c>.</summary>
    public static string Fill(string text, IReadOnlyDictionary<string, string> values) => Placeholder().Replace(text, m =>
        m.Groups[1].Success ? "{" + m.Groups[1].Value + "}" : values.GetValueOrDefault(m.Groups[2].Value) ?? "");

    /// <summary>What the placeholders stand for at this moment, in the user's regional settings.</summary>
    /// <param name="clipboard"><see cref="NearclipNode.NewestText"/>.</param>
    public static IReadOnlyDictionary<string, string> PlaceholderValues(DateTime now, CultureInfo culture, string? clipboard) => new Dictionary<string, string>
    {
        ["date"] = MediumDate(now, culture),
        ["time"] = ShortTime(now, culture),
        ["weekday"] = culture.DateTimeFormat.GetDayName(now.DayOfWeek),
        ["clipboard"] = clipboard ?? "",
    };

    static readonly char[] WeekdaySeparators = [' ', ',', '،', '、'];

    /// <summary>.NET has no medium date: this is the long one without its weekday and with a short month
    /// ("Dec 31, 2026", "31. Dez 2026", "2026년 12월 31일").</summary>
    public static string MediumDate(DateTime date, CultureInfo culture)
    {
        var pattern = culture.DateTimeFormat.LongDatePattern;
        var weekday = pattern.IndexOf("ddd", StringComparison.Ordinal);
        if (weekday >= 0)
        {
            var before = pattern[..weekday].TrimEnd(WeekdaySeparators);
            var after = pattern[weekday..].TrimStart('d').TrimStart(WeekdaySeparators);
            pattern = before + (before.Length > 0 && after.Length > 0 ? pattern[before.Length..weekday] : "") + after;
        }
        // Spanish and Portuguese write "de" between the parts only when the month is written out.
        pattern = pattern.Replace("MMMM", "MMM", StringComparison.Ordinal).Replace("' de '", " ", StringComparison.Ordinal).Replace("'de' ", "", StringComparison.Ordinal);
        return date.ToString(pattern.Contains('d') && pattern.Contains('M') && pattern.Contains('y') ? pattern : "d", culture);
    }

    /// <summary>With an ordinary space before AM and PM, which some versions of Windows write as a narrow one.</summary>
    public static string ShortTime(DateTime time, CultureInfo culture) => time.ToString("t", culture).Replace('\u202f', ' ');

    // ---- things to act on ----

    const int MaxActionText = 10_000;
    const int MaxActions = 5;

    [GeneratedRegex(@"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9-]{1,63}(?:\.[A-Za-z0-9-]{1,63})*\.[A-Za-z]{2,24}(?![A-Za-z0-9-])", RegexOptions.CultureInvariant, TimeLimit)]
    private static partial Regex Email();

    [GeneratedRegex(@"http[s\u017f]?://(?>[^<>""'`" + Space + OrPair + "{4,2000}", NoCase, TimeLimit)]
    private static partial Regex Url();

    [GeneratedRegex(@"(?<![0-9A-Za-z+])\+[1-9](?:[ .()-]{0,3}[0-9]){7,14}(?![0-9A-Za-z])" +
        @"|(?<![0-9A-Za-z+.-])\(?0[0-9]{1,2}\)?[ .-]?[0-9]{3,4}[ .-]?[0-9]{4}(?![0-9A-Za-z-])" +
        @"|(?<![0-9A-Za-z+.-])1[568][0-9]{2}-[0-9]{4}(?![0-9A-Za-z-])" +
        @"|(?<![0-9A-Za-z+.-])\(?[2-9][0-9]{2}\)?[ .-][2-9][0-9]{2}[ .-][0-9]{4}(?![0-9A-Za-z-])", RegexOptions.CultureInvariant, TimeLimit)]
    internal static partial Regex Phone();

    [GeneratedRegex(@"(?<![가-힣])(?:[가-힣]{2,7}(?:특별자치시|특별자치도|특별시|광역시|도|시)[ ]+)?(?:[가-힣]{1,6}[시군구][ ]+){1,2}" +
        @"(?:[가-힣]{1,6}[읍면][ ]+)?[가-힣0-9·.]{1,20}(?:로|길)(?:[ ]?[0-9]{1,4}번?길)?[ ]?[0-9]{1,5}(?:-[0-9]{1,5})?(?![0-9])", RegexOptions.CultureInvariant, TimeLimit)]
    private static partial Regex Address();

    const string Day = "(3[01]|[12][0-9]|0?[1-9])";
    const string MonthNumber = "(1[0-2]|0?[1-9])";
    const string MonthName = @"(Jan(?:uary)?|Feb(?:ruary)?|Mar(?:ch)?|Apr(?:il)?|May|June?|July?|Aug(?:ust)?|Sep(?:t(?:ember)?)?|Oct(?:ober)?" +
        @"|Nov(?:ember)?|Dec(?:ember)?)\.?";
    /// <summary>The reference reads English dates as ASCII, where no other letter counts as one.</summary>
    const string AsciiLetter = "(?-i:[A-Za-z])";
    const string Ordinal = "(?:st|nd|rd|th)?";
    const string YearAfter = "(?:,?[ ](20[0-9]{2})(?![0-9]))?";

    [GeneratedRegex(@"(?<![0-9])(20[0-9]{2})[ ]?[./-][ ]?" + MonthNumber + @"[ ]?[./-][ ]?" + Day + @"(?![0-9])\.?", RegexOptions.CultureInvariant, TimeLimit)]
    private static partial Regex DateDigits();

    [GeneratedRegex(@"(?<![0-9])(?:(20[0-9]{2})[ ]?[년年][ ]?)?" + MonthNumber + "[ ]?[월月][ ]?" + Day + "[ ]?[일日号號]", RegexOptions.CultureInvariant, TimeLimit)]
    private static partial Regex DateEastAsian();

    [GeneratedRegex("(?<!" + AsciiLetter + ")" + MonthName + "[ ]" + Day + Ordinal + "(?![0-9])" + YearAfter, NoCase, TimeLimit)]
    private static partial Regex DateMonthFirst();

    [GeneratedRegex("(?<![0-9])" + Day + Ordinal + "[ ]" + MonthName + "(?!" + AsciiLetter + ")" + YearAfter, NoCase, TimeLimit)]
    private static partial Regex DateDayFirst();

    /// <summary>A time right behind a date.</summary>
    [GeneratedRegex(@"\G(?:[ ]?\((?>[^()" + OrPair + @"{1,4}\))?[ ,T]{0,3}(?:at[ ])?(?:(오전|오후|午前|午後|上午|下午)[ ]?)?([01]?[0-9]|2[0-3])" +
        "(?::([0-5][0-9])|[ ]?[시時时点點](?:[ ]?([0-5]?[0-9])[ ]?[분分])?)(?:[ ]?(AM|PM)(?!" + Letter + "))?", NoCase, TimeLimit)]
    private static partial Regex TimeAfter();

    static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    /// <summary>The ways to write a date, with the groups that have its year, its month and its day.</summary>
    internal static readonly (Regex Pattern, int Year, int Month, int Day)[] Dates = [(DateDigits(), 1, 2, 3), (DateEastAsian(), 1, 2, 3), (DateMonthFirst(), 3, 1, 2), (DateDayFirst(), 3, 2, 1)];

    internal static int MonthNumberOf(string month) =>
        char.IsAsciiDigit(month[0]) ? int.Parse(month, CultureInfo.InvariantCulture) : Array.IndexOf(Months, Lower(month[..3])) + 1;

    static string TrimUrl(string u)
    {
        while (u.Length > 0 && (".,;:!?'\"`»”’…]}".Contains(u[^1]) || (u[^1] == ')' && u.Count(c => c == '(') < u.Count(c => c == ')')))) u = u[..^1];
        return u;
    }

    /// <summary>The date of a match, with the time behind it if there is one, and where it ends. Without a year: the next
    /// such day from <paramref name="today"/> on.</summary>
    static (string Value, int End)? ReadDate(string year, string month, string day, string text, int end, DateOnly today)
    {
        var m = MonthNumberOf(month);
        var d = int.Parse(day, CultureInfo.InvariantCulture);
        var y = year.Length > 0 ? int.Parse(year, CultureInfo.InvariantCulture) : today.Year;
        if (m == 0 || d > DateTime.DaysInMonth(y, m)) return null;
        if (year.Length == 0 && new DateOnly(y, m, d) < today) y++;
        if (d > DateTime.DaysInMonth(y, m)) return null;
        var date = new DateOnly(y, m, d).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var t = TimeAfter().Match(text, end);
        if (!t.Success) return (date, end);
        var hour = int.Parse(t.Groups[2].Value, CultureInfo.InvariantCulture);
        var minutes = t.Groups[3].Success ? t.Groups[3].Value : t.Groups[4].Success ? t.Groups[4].Value : "0";
        var half = Lower(t.Groups[1].Success ? t.Groups[1].Value : t.Groups[5].Value);
        if (half is "오후" or "午後" or "下午" or "pm" && hour < 12) hour += 12;
        if (half is "오전" or "午前" or "上午" or "am" && hour == 12) hour = 0;
        return (FormattableString.Invariant($"{date}T{hour:00}:{int.Parse(minutes, CultureInfo.InvariantCulture):00}"), t.Index + t.Length);
    }

    /// <summary>What a text offers to do, in reading order, at most 5. Earlier kinds win where two overlap.</summary>
    public static IReadOnlyList<TextAction> Actions(string text, DateOnly today)
    {
        if (text.Length > MaxActionText || Encoding.UTF8.GetByteCount(text) > MaxActionText) return [];
        var found = new List<(int Start, int End, TextAction Action)>();
        void Add(int start, int end, string kind, string value)
        {
            if (found.All(f => end <= f.Start || start >= f.End)) found.Add((start, end, new TextAction(kind, value)));
        }
        try
        {
            for (var m = Url().Match(text); m.Success; m = m.NextMatch())
                if (TrimUrl(m.Value) is var u && u.EnumerateRunes().Count() > 10) Add(m.Index, m.Index + u.Length, "url", u);
            for (var m = Email().Match(text); m.Success; m = m.NextMatch()) Add(m.Index, m.Index + m.Length, "email", m.Value);
            for (var m = Phone().Match(text); m.Success; m = m.NextMatch())
                Add(m.Index, m.Index + m.Length, "phone", (m.Value[0] == '+' ? "+" : "") + string.Concat(m.Value.Where(char.IsAsciiDigit)));
            for (var m = Address().Match(text); m.Success; m = m.NextMatch()) Add(m.Index, m.Index + m.Length, "address", m.Value);
            foreach (var (pattern, year, month, day) in Dates)
                for (var m = pattern.Match(text); m.Success; m = m.NextMatch())
                    if (ReadDate(m.Groups[year].Value, m.Groups[month].Value, m.Groups[day].Value, text, m.Index + m.Length, today) is { } date)
                        Add(m.Index, date.End, "date", date.Value);
        }
        catch (RegexMatchTimeoutException) { return []; }
        return found.OrderBy(f => f.Start).Select(f => f.Action).Distinct().Take(MaxActions).ToList();
    }
}
