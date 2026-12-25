using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Nearclip.Core;

/// <summary>What a rule tells apart (PROTOCOL.md §14.5): a link is a text that is one web address, a file one that was copied.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RuleKind>))]
public enum RuleKind { Text, Link, Image, File, Code }

/// <summary>When something has to be copied for a device to get it: on <see cref="Days"/> (1 = Monday) from the minute of the day
/// <see cref="From"/> to <see cref="To"/>, not included. An end before the start is on the next day, equal values mean 24 hours.</summary>
public sealed record RuleTimes(IReadOnlyList<int> Days, int From, int To)
{
    public bool Equals(RuleTimes? other) => other is not null && From == other.From && To == other.To && Days.SequenceEqual(other.Days);
    public override int GetHashCode() => HashCode.Combine(From, To, Days.Count);
}

/// <summary>What one device of the group gets (PROTOCOL.md §14.5). Without <see cref="Kinds"/> every kind, without
/// <see cref="When"/> at any time.</summary>
public sealed record DeviceRule([property: JsonConverter(typeof(StoredKinds))] IReadOnlyList<RuleKind>? Kinds = null, RuleTimes? When = null)
{
    /// <summary>The device gets everything: there is nothing to keep to.</summary>
    [JsonIgnore] public bool IsEmpty => Kinds is null && When is null;

    public bool Takes(RuleKind kind) => Kinds is null || Kinds.Contains(kind);

    public bool Equals(DeviceRule? other) => other is not null && Equals(When, other.When) &&
        (Kinds is null ? other.Kinds is null : other.Kinds is not null && Kinds.SequenceEqual(other.Kinds));
    public override int GetHashCode() => HashCode.Combine(When, Kinds?.Count);
}

/// <summary>The kinds of a rule in state.json. One that a later version knows is left out: a name .NET cannot read makes the whole state
/// unreadable, and with it the group.</summary>
sealed class StoredKinds : JsonConverter<IReadOnlyList<RuleKind>>
{
    public override IReadOnlyList<RuleKind>? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize<string[]>(ref reader)?.Where(name => Enum.TryParse<RuleKind>(name, out var kind) && Enum.IsDefined(kind)).Select(Enum.Parse<RuleKind>).ToArray();

    public override void Write(Utf8JsonWriter w, IReadOnlyList<RuleKind> kinds, JsonSerializerOptions options)
    {
        w.WriteStartArray();
        foreach (var kind in kinds) w.WriteStringValue(kind.ToString());
        w.WriteEndArray();
    }
}

/// <summary>The rule of a device as it is kept and sent. <see cref="Ts"/> is the time of its last change. An empty rule stays as well,
/// so that an older one does not come back.</summary>
public sealed record RuleItem(string Device, long Ts, DeviceRule Rule);

/// <summary>What to do with an offered file (PROTOCOL.md §14.6).</summary>
public enum FileReception
{
    Accept,
    /// <summary>Wait for a connection that is not metered.</summary>
    Wifi,
    Ask,
}

/// <summary>What the devices of a group agree on (PROTOCOL.md §14.2, §14.5 and §14.6; reference: spec/group_rules.py, vectors:
/// spec/group-rules.json).</summary>
public static partial class GroupRules
{
    const int Day = 1440, Week = 7 * Day;
    static readonly RuleKind[] AllKinds = Enum.GetValues<RuleKind>();

    // ---- names ----

    /// <summary>Marks that hide or reorder text.</summary>
    internal static bool IsHidden(int c) => c is 0x200B or 0x200E or 0x200F or 0xFEFF or >= 0x202A and <= 0x202E or >= 0x2060 and <= 0x2064 or >= 0x2066 and <= 0x2069;

    static bool IsShown(Rune rune) => !Rune.IsWhiteSpace(rune) && !Rune.IsControl(rune) && !IsHidden(rune.Value);

    /// <summary>A text as one clean line of at most <paramref name="limit"/> characters: NFC, every run of white space as one space,
    /// no control characters and no marks that hide or reorder text.</summary>
    public static string OneLine(string text, int limit)
    {
        var line = new StringBuilder();
        var length = 0;
        foreach (var rune in Utf8.Compose(Beginning(text, limit)).EnumerateRunes())
        {
            if (length == limit) break;
            if (Rune.IsWhiteSpace(rune))
            {
                if (length == 0 || line[^1] == ' ') continue;
                line.Append(' ');
            }
            else if (IsShown(rune)) line.Append(rune);
            else continue;
            length++;
        }
        return line.ToString().TrimEnd(' ');
    }

    /// <summary>As much of a text as <paramref name="limit"/> composed characters can need. Composing takes long for endless runs of accents,
    /// and names come from any page and any device.</summary>
    static string Beginning(string text, int limit)
    {
        var (left, end) = (limit * 8, 0);
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsShown(rune) && --left < 0) return text[..end];
            end += rune.Utf16SequenceLength;
        }
        return text;
    }

    /// <summary>The name of a folder as it is stored, compared and sent. Empty: no folder.</summary>
    public static string FolderName(string text) => OneLine(text, 40);

    /// <summary>The name of the app something was copied from. Null when there is none.</summary>
    public static string? AppName(string? text) => text is not null && OneLine(text, 60) is { Length: > 0 } name ? name : null;

    // ---- what a device gets ----

    /// <summary>A text that is one http(s) address, apart from spaces around it.</summary>
    public static bool IsLink(string text)
    {
        var link = text.AsSpan().Trim(TextTools.LineSpace);
        if (link.Length > Wire.MaxLink) return false;
        var start = link.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8 : link.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? 7 : 0;
        if (start == 0 || !Ascii.IsValid(link[..start]) || link.Length == start || link[start] is '/' or '?' or '#') return false;
        foreach (var c in link[start..])
            if (TextTools.IsSpace(c)) return false;
        return Encoding.UTF8.GetByteCount(link) <= Wire.MaxLink;
    }

    /// <summary>What a rule takes a clip for.</summary>
    public static RuleKind KindOf(Clip clip) =>
        clip.IsImage ? RuleKind.Image : clip.IsCode ? RuleKind.Code : clip.Text is { } text && IsLink(text) ? RuleKind.Link : RuleKind.Text;

    public static string KindName(RuleKind kind) => kind switch
    {
        RuleKind.Text => "text",
        RuleKind.Link => "link",
        RuleKind.Image => "image",
        RuleKind.File => "file",
        _ => "code",
    };

    /// <summary>A received rule without what this version does not know, or null when it is malformed.</summary>
    public static DeviceRule? CleanRule(JsonElement item)
    {
        IReadOnlyList<RuleKind>? kinds = null;
        if (WireJson.Prop(item, "kinds") is { } listed)
        {
            if (listed.ValueKind != JsonValueKind.Array) return null;
            var names = listed.EnumerateArray().Select(WireJson.Text).ToHashSet();
            kinds = AllKinds.Where(k => names.Contains(KindName(k))).ToArray();
        }
        if (WireJson.Prop(item, "when") is not { } when) return CleanRule(new DeviceRule(kinds));
        if (WireJson.Prop(when, "days") is not { ValueKind: JsonValueKind.Array } listedDays || Whole(WireJson.Prop(when, "from")) is not { } from ||
            Whole(WireJson.Prop(when, "to")) is not { } to) return null;
        var days = listedDays.EnumerateArray().Select(x => Whole(x)).ToList();
        return days.Contains(null) ? null : CleanRule(new DeviceRule(kinds, new RuleTimes(days.Select(d => d!.Value).ToArray(), from, to)));

        static int? Whole(JsonElement? value) => value is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var whole) ? whole : null;
    }

    /// <summary>A rule in the form every device keeps it: kinds and days in their order and only once, and no list of kinds when all
    /// are in it. Null when the days or times are not possible.</summary>
    public static DeviceRule? CleanRule(DeviceRule rule)
    {
        if (rule.When is { } t && (t.Days.Count == 0 || t.Days.Any(d => d is < 1 or > 7) || t.From is < 0 or >= Day || t.To is < 0 or >= Day)) return null;
        var kinds = rule.Kinds is { } some ? AllKinds.Where(some.Contains).ToArray() : AllKinds;
        return new DeviceRule(kinds.Length == AllKinds.Length ? null : kinds, rule.When is { } when ? when with { Days = when.Days.Distinct().Order().ToArray() } : null);
    }

    /// <summary>Whether a rule takes the place of the one a device has (PROTOCOL.md §14.5): the newer change wins. Of two at the same moment it is
    /// the one with the greater key, so that every device keeps the same.</summary>
    public static bool Wins(RuleItem item, RuleItem? known) =>
        known is null || item.Ts > known.Ts || (item.Ts == known.Ts && string.CompareOrdinal(Key(item.Rule), Key(known.Rule)) > 0);

    /// <summary><c>rule_key</c> of the reference, such as "link,image|1,5 540-1080". "*" stands for every kind.</summary>
    internal static string Key(DeviceRule rule) => (rule.Kinds is { } kinds ? string.Join(',', kinds.Select(KindName)) : "*") + "|" +
        (rule.When is { } when ? string.Create(CultureInfo.InvariantCulture, $"{string.Join(',', when.Days)} {when.From}-{when.To}") : "");

    /// <summary>Whether a device with this rule gets something that was copied on <paramref name="weekday"/> (1 = Monday) at
    /// <paramref name="minute"/> of the day, both in local time.</summary>
    /// <param name="slack">Widens the hours by that many minutes at both ends.</param>
    public static bool Allows(DeviceRule rule, RuleKind kind, int weekday, int minute, int slack = 0)
    {
        if (!rule.Takes(kind)) return false;
        if (rule.When is not { } when) return true;
        var length = when.To > when.From ? when.To - when.From : when.To - when.From + Day;
        var now = (weekday - 1) * Day + minute;
        return when.Days.Any(day => ((now - (day - 1) * Day - when.From + slack) % Week + Week) % Week < length + 2 * slack);
    }

    // ---- files that arrive by themselves ----

    /// <summary>What to do with an offered file when <paramref name="size"/> bytes of it are missing.</summary>
    /// <param name="wifi">The largest size taken without asking, and <paramref name="mobile"/> over a metered connection. Null: any
    /// size, 0: none.</param>
    public static FileReception Reception(long size, bool metered, long? wifi, long? mobile)
    {
        bool Fits(long? limit) => limit is null || (limit > 0 && size <= limit);
        if (!Fits(wifi)) return FileReception.Ask;
        return !metered || Fits(mobile) ? FileReception.Accept : FileReception.Wifi;
    }

    [GeneratedRegex(@"\A([0-9]{1,6})\.([0-9]{1,6})(?:\.([0-9]{1,6}))?", RegexOptions.CultureInvariant)]
    private static partial Regex AppVersion();

    /// <summary>Whether an app version such as "1.6.0" is older than <paramref name="than"/>. An unknown one is.</summary>
    public static bool IsOlder(string? app, string than)
    {
        return Read(than) is { } limit && (Read(app) is not { } version || version.CompareTo(limit) < 0);

        static (int, int, int)? Read(string? text)
        {
            if (AppVersion().Match(text ?? "") is not { Success: true } m) return null;
            int Part(int group) => m.Groups[group].Success ? int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture) : 0;
            return (Part(1), Part(2), Part(3));
        }
    }
}
