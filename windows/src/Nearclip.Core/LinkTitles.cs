using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Nearclip.Core;

/// <summary>Which links a device opens to read the title of the page, and the title and the picture in what it got (PROTOCOL.md §14.4, §15.3;
/// reference: spec/link_titles.py, vectors: spec/link-titles.json). The app makes the requests.</summary>
public static partial class LinkTitles
{
    /// <summary>This much of a page is read.</summary>
    public const int MaxBody = 2_097_152;
    const int MaxAddress = 2048;
    const int MaxPictureAddress = 4096;
    const int MaxTitle = 200;
    const RegexOptions NoCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // ---- which links ----

    /// <summary>Names that only exist inside a network. Asking for them would tell the network about the link.</summary>
    static readonly HashSet<string> Private = new("local localhost localdomain internal intranet lan home corp private test invalid onion arpa".Split(' '));
    /// <summary>Words of links that do something when they are opened, or that open only once.</summary>
    static readonly HashSet<string> Once = new((
        "accept activate activation approve auth callback cancel checkout confirm confirmation decline delete download invite " +
        "invitation login logout magic magiclink oauth optout otp passcode passwd password pay payment recover recovery reject remove reset " +
        "rsvp saml secret session sessions signature signin signout sso subscribe ticket token tokens unsubscribe verification verify").Split(' '));
    /// <summary>Names of query values that carry a secret, when the value looks like one: 8 or more characters with a letter and a
    /// digit.</summary>
    static readonly HashSet<string> Secret = new("apikey code credential hash hmac jwt key pwd sid sig state".Split(' '));

    [GeneratedRegex(@"\A([A-Za-z]{5})://([^/?#" + TextTools.Space + @"]+)([^?#" + TextTools.Space + @"]*)(?:\?([^#" + TextTools.Space + @"]*))?(?:#[^" + TextTools.Space + @"]*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    [GeneratedRegex("[^a-z]+", RegexOptions.CultureInvariant)]
    private static partial Regex BetweenWords();

    [GeneratedRegex("[^A-Za-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex BetweenPieces();

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", NoCase)]
    private static partial Regex Uuid();

    /// <summary>The address a device opens for a copied link: the link without tracking, or null when it is left alone.</summary>
    public static string? AddressToRead(string text)
    {
        if (!GroupRules.IsLink(text)) return null;
        var url = TextTools.CleanLink(text) ?? text.Trim(TextTools.LineSpace);
        return IsReadable(url) ? url : null;
    }

    /// <summary>Whether a device may open this address by itself, also when a page redirects to it: https on a public name, and nothing
    /// in it looks as if it worked only once.</summary>
    public static bool IsReadable(string url)
    {
        if (Encoding.UTF8.GetByteCount(url) > MaxAddress || Address().Match(url) is not { Success: true } m || TextTools.Lower(m.Groups[1].Value) != "https") return false;
        // .NET asks for the host in ASCII, and what that is can be an address in this network: a full-width digit becomes a digit, an
        // ideographic full stop a dot, and a soft hyphen nothing.
        if (!IsPublic(m.Groups[2].Value) || !IsPublic(AskedHost(url))) return false;
        var query = m.Groups[4].Value;
        var rest = m.Groups[3].Value + "?" + query;
        if (BetweenWords().Split(TextTools.Lower(rest)).Any(Once.Contains)) return false;
        foreach (var pair in query.Split('&'))
            if (pair.Split('=', 2) is [var name, var value] && Secret.Contains(TextTools.Lower(name)) && value.Length >= 8 && HasLetterAndDigit(value)) return false;
        // A long run of letters and digits is a key rather than a name. Words of a title are separated.
        return !BetweenPieces().Split(rest).Any(piece => piece.Length >= 20 && HasLetterAndDigit(piece)) && !Uuid().IsMatch(rest);
    }

    /// <summary>Whether a host has the form of a public name, with the usual port at most.</summary>
    static bool IsPublic(string host)
    {
        host = TextTools.Lower(host);
        if (host.EndsWith(":443", StringComparison.Ordinal)) host = host[..^4];
        if (host.EndsWith('.')) host = host[..^1];
        if (host.Any(c => c <= ' ' || "@:[]%\\".Contains(c))) return false;
        var labels = host.Split('.');
        var last = labels[^1];
        return labels.Length >= 2 && labels.All(l => l.Length > 0) && !Private.Contains(last) && (labels[^2], last) is not ("ts", "net") &&
            !last.All(char.IsAsciiDigit) && !last.StartsWith("0x", StringComparison.Ordinal);
    }

    /// <summary>The name that is looked up for an address. Empty when there is none.</summary>
    static string AskedHost(string url)
    {
        try { return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.IdnHost : ""; }
        catch (UriFormatException) { return ""; }
    }

    static bool HasLetterAndDigit(string s) => s.Any(char.IsAsciiLetter) && s.Any(char.IsAsciiDigit);

    /// <summary>A title that was read for a link, as it is stored and sent. Empty when it says no more than the link or its host, with or without
    /// the scheme, "www." and a slash at the end.</summary>
    public static string Clean(string title, string link)
    {
        var line = CleanTitle(title);
        var (said, address) = (Bare(line), Bare(link));
        return said.Length == 0 || said == address || said == address.Split('/', '?', '#', ':')[0] ? "" : line;

        static string Bare(string text)
        {
            text = text.Trim().ToLowerInvariant();
            foreach (var start in new[] { "https://", "http://", "www." })
                if (text.StartsWith(start, StringComparison.Ordinal)) text = text[start.Length..];
            return text.EndsWith('/') ? text[..^1] : text;
        }
    }

    internal static string CleanTitle(string title) => GroupRules.OneLine(title, MaxTitle);

    // ---- how an address shows (§15.4) ----

    [GeneratedRegex("(?:%[89A-Fa-f][0-9A-Fa-f])+", RegexOptions.CultureInvariant)]
    private static partial Regex Codes();

    /// <summary>An address with its letters of other languages in place of their codes: "/wiki/%EB%8C%80…" is "/wiki/대…". What is no UTF-8, or has
    /// something in it that cannot be seen, stays as it is, and so does everything that means something in an address.</summary>
    public static string Legible(string address) => Codes().Replace(address, run =>
    {
        var bytes = Convert.FromHexString(run.Value.Replace("%", ""));
        if (!System.Text.Unicode.Utf8.IsValid(bytes)) return run.Value;
        var letters = Encoding.UTF8.GetString(bytes);
        return letters.EnumerateRunes().Any(IsUnseen) ? run.Value : letters;
    });

    static bool IsUnseen(Rune rune) => Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.PrivateUse or
        UnicodeCategory.OtherNotAssigned or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    // ---- the picture of a page (§15.3) ----

    [GeneratedRegex(@"\A([A-Za-z][A-Za-z0-9+.\-]*):", RegexOptions.CultureInvariant)]
    private static partial Regex Scheme();

    /// <summary>The address a device asks for the picture that a page names, also when it is redirected there, or null. It has to be https on a
    /// public name like the page, but may look like a key: every visitor gets it. http becomes https, and what is missing comes from the address
    /// of the page.</summary>
    /// <param name="page">The https address the page came from.</param>
    public static string? PictureAddress(string value, string page)
    {
        value = value.Trim(' ', '\t', '\r', '\n', '\f').Split('#')[0];
        if (value.Length == 0 || value[0] == '?' || value.Any(c => c is <= ' ' or '\x7f' or '\\')) return null;
        if (Scheme().Match(value) is { Success: true } scheme)
        {
            if (TextTools.Lower(scheme.Groups[1].Value) is not ("http" or "https")) return null;
            value = value[scheme.Length..];
        }
        else if (!value.StartsWith("//", StringComparison.Ordinal))
        {
            var place = page["https://".Length..].Split('?', '#')[0];
            var path = place.IndexOf('/') is >= 0 and var slash ? slash : place.Length;
            var folder = value[0] == '/' ? "" : path < place.Length ? place[path..(place.LastIndexOf('/') + 1)] : "/";
            value = "//" + place[..path] + folder + value;
        }
        var address = "https:" + value;
        return value.StartsWith("//", StringComparison.Ordinal) && Encoding.UTF8.GetByteCount(address) <= MaxPictureAddress &&
            IsPublic(value[2..].Split('/', '?')[0]) && IsPublic(AskedHost(address)) ? address : null;
    }

    // ---- the title of a page ----

    static readonly Dictionary<string, int> Charsets = new (int CodePage, string Names)[]
    {
        (65001, "utf-8 utf8 unicode-1-1-utf-8"), (1200, "utf-16 utf-16le"), (1201, "utf-16be"),
        (949, "euc-kr euckr ks_c_5601-1987 ks_c_5601-1989 ksc5601 ksc_5601 korean cp949 ms949 windows-949"),
        (932, "shift_jis shift-jis sjis x-sjis windows-31j ms932 cp932"), (51932, "euc-jp x-euc-jp"),
        (54936, "gb2312 gb_2312-80 gbk x-gbk gb18030 chinese"), (950, "big5 big5-hkscs x-x-big5 cn-big5"),
        (1252, "iso-8859-1 iso8859-1 latin1 l1 us-ascii ascii windows-1252 cp1252"), (28605, "iso-8859-15 latin-9"),
        (1251, "windows-1251 cp1251"), (20866, "koi8-r koi8"),
    }.SelectMany(c => c.Names.Split(' ').Select(name => (name, c.CodePage))).ToDictionary(c => c.name, c => c.CodePage);

    static readonly Dictionary<string, int> Entities = new()
    {
        ["amp"] = 0x26, ["lt"] = 0x3C, ["gt"] = 0x3E, ["quot"] = 0x22, ["apos"] = 0x27, ["nbsp"] = 0xA0, ["iexcl"] = 0xA1, ["cent"] = 0xA2,
        ["pound"] = 0xA3, ["yen"] = 0xA5, ["sect"] = 0xA7, ["copy"] = 0xA9, ["laquo"] = 0xAB, ["reg"] = 0xAE, ["deg"] = 0xB0,
        ["middot"] = 0xB7, ["raquo"] = 0xBB, ["iquest"] = 0xBF, ["times"] = 0xD7, ["agrave"] = 0xE0, ["aacute"] = 0xE1, ["auml"] = 0xE4,
        ["ccedil"] = 0xE7, ["egrave"] = 0xE8, ["eacute"] = 0xE9, ["iacute"] = 0xED, ["ntilde"] = 0xF1, ["oacute"] = 0xF3, ["ouml"] = 0xF6,
        ["uacute"] = 0xFA, ["uuml"] = 0xFC, ["szlig"] = 0xDF, ["ndash"] = 0x2013, ["mdash"] = 0x2014, ["lsquo"] = 0x2018, ["rsquo"] = 0x2019,
        ["ldquo"] = 0x201C, ["rdquo"] = 0x201D, ["bull"] = 0x2022, ["hellip"] = 0x2026, ["euro"] = 0x20AC, ["trade"] = 0x2122,
    };

    [GeneratedRegex(@"charset[" + TextTools.Space + @"]*=[" + TextTools.Space + @"]*[""']?([^" + TextTools.Space + @"""';,]+)", NoCase)]
    private static partial Regex HeaderCharset();

    [GeneratedRegex(@"<meta[^>]{0,400}?charset[" + TextTools.Space + @"]*=[" + TextTools.Space + @"]*[""']?[" + TextTools.Space + @"]*([^" + TextTools.Space + @"""'/>;]+)", NoCase)]
    private static partial Regex MetaCharset();

    [GeneratedRegex("&(#[0-9]{1,7}|#[xX][0-9a-fA-F]{1,6}|[a-z]{2,6});", RegexOptions.CultureInvariant)]
    private static partial Regex Entity();

    static int? CodePage(Match m) =>
        m.Success && Charsets.TryGetValue(TextTools.Lower(m.Groups[1].Value.Trim(' ', '\t', '"', '\'')), out var page) ? page : null;

    /// <summary>A page says within so many bytes how it is written.</summary>
    const int CharsetWithin = 4096;

    /// <summary>The text of a page: byte order mark, then the charset of the Content-Type, then the one in the first 4 KB, else UTF-8.
    /// Bytes that do not fit become U+FFFD.</summary>
    static string Decode(ReadOnlySpan<byte> data, string contentType)
    {
        if (data.StartsWith<byte>([0xEF, 0xBB, 0xBF])) return Encoding.UTF8.GetString(data[3..]);
        if (data.StartsWith<byte>([0xFF, 0xFE])) return Encoding.Unicode.GetString(data[2..]);
        if (data.StartsWith<byte>([0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(data[2..]);
        var page = CodePage(HeaderCharset().Match(contentType));
        if (page is null)
        {
            page = CodePage(MetaCharset().Match(Encoding.Latin1.GetString(data[..Math.Min(CharsetWithin, data.Length)])));
            if (page is 1200 or 1201) page = null; // the declaration could be read, so it is not
        }
        return page switch
        {
            1200 => Encoding.Unicode.GetString(data),
            1201 => Encoding.BigEndianUnicode.GetString(data),
            { } other and not 65001 when CodePagesEncodingProvider.Instance.GetEncoding(other, EncoderFallback.ReplacementFallback,
                new CutCharacter()) is { } encoding => encoding.GetString(data),
            _ => Encoding.UTF8.GetString(data),
        };
    }

    /// <summary>What stands for bytes that fit nowhere: U+FFFD, and the ASCII characters among them. The first half of a character that was cut off
    /// takes what comes after it with it, and that is the "&lt;" of the tag that ends the title.</summary>
    sealed class CutCharacter : DecoderFallback
    {
        public override int MaxCharCount => 4;
        public override DecoderFallbackBuffer CreateFallbackBuffer() => new Buffer();

        sealed class Buffer : DecoderFallbackBuffer
        {
            string _text = "";
            int _at;

            public override int Remaining => _text.Length - _at;

            public override bool Fallback(byte[] bytes, int index)
            {
                _text = "\ufffd" + string.Concat(bytes.Skip(1).Where(b => b < 0x80).Select(b => (char)b));
                _at = 0;
                return true;
            }

            public override char GetNextChar() => _at < _text.Length ? _text[_at++] : '\0';
            public override bool MovePrevious() => _at > 0 && _at-- > 0;
            public override void Reset() => (_text, _at) = ("", 0);
        }
    }

    static string Unescape(string text) => Entity().Replace(text, m =>
    {
        var name = m.Groups[1].Value;
        if (name[0] != '#') return Entities.TryGetValue(name, out var known) ? ((char)known).ToString() : m.Value;
        var value = name[1] is 'x' or 'X' ? int.Parse(name.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)
            : int.Parse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture);
        return value > 0 && Rune.IsValid(value) ? new Rune(value).ToString() : "\ufffd";
    });

    /// <summary>What is in these elements is no title of the page.</summary>
    static readonly HashSet<string> Skipped = ["script", "style", "svg", "noscript", "template", "textarea", "iframe"];

    static bool IsBlank(char c) => c is ' ' or '\t' or '\r' or '\n' or '\f';

    /// <summary>Reads the tag that starts at <paramref name="i"/>: its name, its attributes and the position after it. Null when this
    /// is no opening tag.</summary>
    static (string Name, Dictionary<string, string> Attributes, int End)? ReadTag(string t, int i)
    {
        var j = i + 1;
        while (j < t.Length && char.IsAsciiLetterOrDigit(t[j])) j++;
        if (j == i + 1 || !char.IsAsciiLetter(t[i + 1])) return null;
        var name = TextTools.Lower(t[(i + 1)..j]);
        var attributes = new Dictionary<string, string>();
        while (j < t.Length && t[j] != '>')
        {
            if (IsBlank(t[j]) || t[j] == '/') { j++; continue; }
            var start = j;
            while (j < t.Length && !IsBlank(t[j]) && t[j] is not ('=' or '/' or '>')) j++;
            var key = TextTools.Lower(t[start..j]);
            while (j < t.Length && IsBlank(t[j])) j++;
            var value = "";
            if (j < t.Length && t[j] == '=')
            {
                j++;
                while (j < t.Length && IsBlank(t[j])) j++;
                if (j < t.Length && t[j] is '"' or '\'')
                {
                    var end = t.IndexOf(t[j], j + 1);
                    if (end < 0) end = t.Length;
                    value = t[(j + 1)..end];
                    j = Math.Min(end + 1, t.Length);
                }
                else
                {
                    start = j;
                    while (j < t.Length && !IsBlank(t[j]) && t[j] != '>') j++;
                    value = t[start..j];
                }
            }
            attributes.TryAdd(key, value);
        }
        return (name, attributes, Math.Min(j + 1, t.Length));
    }

    /// <summary>What a page calls its title and its picture for previews. The first one that says something counts.</summary>
    static readonly string[] TitleNames = ["og:title", "twitter:title", "title"];
    static readonly string[] PictureNames = ["og:image:secure_url", "og:image", "og:image:url", "twitter:image", "twitter:image:src"];

    /// <summary>The title of an HTML page: <c>og:title</c>, else <c>twitter:title</c>, else <c>&lt;title&gt;</c>. Empty when it has
    /// none.</summary>
    public static string PageTitle(ReadOnlySpan<byte> body, string? contentType) => TitleIn(Said(body, contentType, more: false).Found);

    /// <summary>The address of the picture an HTML page offers for previews: <c>og:image</c>, else <c>twitter:image</c>. Null when it has none that
    /// can be asked for.</summary>
    /// <param name="page">The address the page came from.</param>
    public static string? PagePicture(ReadOnlySpan<byte> body, string? contentType, string page) => PictureIn(Said(body, contentType, more: false).Found, page);

    /// <summary>The title and the picture of a page at once.</summary>
    /// <param name="more">This is only the beginning of the page. Null as long as the rest can say something that counts. It can be a megabyte, and
    /// nobody needs it once <c>og:title</c> and a picture are known.</param>
    public static (string Title, string? Picture)? ReadPage(ReadOnlySpan<byte> body, string? contentType, string page, bool more)
    {
        if (more && body.Length < CharsetWithin) return null;
        var (found, isAll) = Said(body, contentType, more);
        var picture = PictureIn(found, page);
        return !more || isAll || (picture is not null && found.ContainsKey("og:title")) ? (TitleIn(found), picture) : null;
    }

    static string TitleIn(Dictionary<string, string> found) =>
        TitleNames.Select(name => CleanTitle(Unescape(found.GetValueOrDefault(name, "")))).FirstOrDefault(title => title.Length > 0) ?? "";

    static string? PictureIn(Dictionary<string, string> found, string page) =>
        PictureNames.Select(name => PictureAddress(Unescape(found.GetValueOrDefault(name, "")), page)).FirstOrDefault(address => address is not null);

    /// <summary>What an HTML page says about itself: the first value of each of these names, as it is written there.</summary>
    /// <param name="more">The page goes on. What is cut off at the end does not count then.</param>
    /// <returns><c>IsAll</c>: the text of the page has begun, and nothing in it counts any more.</returns>
    static (Dictionary<string, string> Found, bool IsAll) Said(ReadOnlySpan<byte> body, string? contentType, bool more)
    {
        var t = Decode(body[..Math.Min(MaxBody, body.Length)], contentType ?? "");
        var lower = TextTools.Lower(t);
        var found = new Dictionary<string, string>();
        var titlesEnd = true;
        for (var i = t.IndexOf('<'); i >= 0; i = t.IndexOf('<', i))
        {
            if (string.CompareOrdinal(t, i, "<!--", 0, 4) == 0)
            {
                var end = t.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0) break;
                i = end + 3;
                continue;
            }
            if (ReadTag(t, i) is not var (name, attributes, after)) { i++; continue; }
            if (more && after == t.Length) break;
            if (name == "body" && TitleNames.Any(found.ContainsKey)) return (found, true);
            i = after;
            if (name == "title")
            {
                // Once one is not closed, none behind it is: a page full of them must not be searched for every single one.
                var end = titlesEnd ? lower.IndexOf("</title", i, StringComparison.Ordinal) : -1;
                titlesEnd = end >= 0;
                if (more && !titlesEnd) break;
                found.TryAdd("title", titlesEnd ? t[i..end] : "");
                if (titlesEnd) i = end;
            }
            else if (Skipped.Contains(name))
            {
                i = lower.IndexOf("</" + name, i, StringComparison.Ordinal);
                if (i < 0) break;
            }
            else if (name == "meta" && attributes.GetValueOrDefault("content") is { Length: > 0 } content)
            {
                var key = attributes.GetValueOrDefault("property") is { Length: > 0 } property ? property : attributes.GetValueOrDefault("name") ?? "";
                key = TextTools.Lower(key.Trim(' ', '\t', '\r', '\n', '\f'));
                if (key != "title" && (TitleNames.Contains(key) || PictureNames.Contains(key))) found.TryAdd(key, content);
            }
        }
        return (found, false);
    }
}
