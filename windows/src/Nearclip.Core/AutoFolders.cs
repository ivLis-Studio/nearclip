using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nearclip.Core;

/// <summary>A rule that puts what is copied into a folder (PROTOCOL.md §16.4). Everything it names has to fit, of each list one thing. Null: it says nothing about that. Without
/// a folder it was deleted.</summary>
/// <param name="At">When it was made.</param>
/// <param name="Sources">Devices that something was copied on.</param>
/// <param name="Ts">When it was changed last.</param>
[JsonConverter(typeof(StoredFolderRule))]
public sealed record FolderRule(string Id, string Folder, IReadOnlyList<ItemKind>? Kinds = null, IReadOnlyList<string>? Words = null, IReadOnlyList<string>? Apps = null,
    IReadOnlyList<string>? Sources = null, long At = 0, long Ts = 0)
{
    public bool IsDeleted => Folder.Length == 0;
    /// <summary>How much it names.</summary>
    internal int Conditions => (Kinds is null ? 0 : 1) + (Words is null ? 0 : 1) + (Apps is null ? 0 : 1) + (Sources is null ? 0 : 1);
}

/// <summary>In state.json a rule is as it is sent. A kind that only a later version knows is left out there, too.</summary>
sealed class StoredFolderRule : JsonConverter<FolderRule>
{
    public override FolderRule? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var stored = JsonDocument.ParseValue(ref reader);
        return AutoFolders.Read(stored.RootElement);
    }

    public override void Write(Utf8JsonWriter w, FolderRule rule, JsonSerializerOptions options) => WireJson.WriteFolderRule(w, rule);
}

/// <summary>What a rule of a folder looks at.</summary>
/// <param name="texts">What can be read in it: the text, the title of a link, the text in an image.</param>
internal sealed class SortedItem(IReadOnlyList<ItemKind> kinds, IEnumerable<string> texts, string? app, string? source)
{
    readonly Lazy<string[]> _texts = new(() => texts.Select(Search.Fold).ToArray());

    public SortedItem(StoredClip sc) : this(ItemKinds.Of(sc.Clip), new[] { sc.Clip.IsText ? sc.Clip.Text : null, sc.Title, sc.ImageText }.OfType<string>(), sc.Clip.App, sc.Clip.Src) { }

    public IReadOnlyList<ItemKind> Kinds { get; } = kinds;
    /// <summary>As the search compares them.</summary>
    public string[] Texts => _texts.Value;
    public string App { get; } = Search.Fold(app ?? "");
    public string? Source { get; } = source;
}

/// <summary>Folders that fill themselves (PROTOCOL.md §16.4; reference: spec/kinds.py, vectors: spec/kinds.json).</summary>
public static class AutoFolders
{
    /// <summary>Rules a device keeps, and things in one list.</summary>
    public const int MostRules = 200, MostInList = 10;
    const int WordLength = 60;
    static readonly ItemKind[] AllKinds = Enum.GetValues<ItemKind>();

    /// <summary>A rule in the form every device keeps it, or null when it is none: no id, or a folder without anything that has to fit. A list that is there but has nothing
    /// left in it stays, and no item fits it.</summary>
    public static FolderRule? Clean(FolderRule rule)
    {
        if (Ids.Read(rule.Id) is not { } id) return null;
        var folder = GroupRules.FolderName(rule.Folder);
        if (folder.Length == 0) return new FolderRule(id, "", Ts: rule.Ts);
        static string[]? Kept(IReadOnlyList<string>? list, Func<string, string?> clean) =>
            list?.Select(clean).OfType<string>().Where(s => s.Length > 0).DistinctBy(Search.Fold).Take(MostInList).ToArray();
        var clean = new FolderRule(id, folder, rule.Kinds is { } kinds ? AllKinds.Where(kinds.Contains).ToArray() : null, Kept(rule.Words, s => GroupRules.OneLine(s, WordLength)),
            Kept(rule.Apps, GroupRules.AppName), Kept(rule.Sources, Ids.Read), Wire.IsTime(rule.At) ? rule.At : 0, rule.Ts);
        return clean.Conditions > 0 ? clean : null;
    }

    /// <summary>A rule from another device or from the disk.</summary>
    internal static FolderRule? Read(JsonElement item)
    {
        var rule = new FolderRule(WireJson.Str(item, "id") ?? "", WireJson.Str(item, "folder") ?? "", Ts: WireJson.ChangeTime(item, "ts") ?? 0);
        if (GroupRules.FolderName(rule.Folder).Length == 0) return Clean(rule);
        IReadOnlyList<ItemKind>? kinds = null;
        if (WireJson.Prop(item, "kinds") is { } listed)
        {
            if (listed.ValueKind != JsonValueKind.Array) return null;
            var names = listed.EnumerateArray().Select(WireJson.Text).ToHashSet();
            kinds = AllKinds.Where(k => names.Contains(ItemKinds.Name(k))).ToArray();
        }
        if (!Texts("words", out var words) || !Texts("apps", out var apps) || !Texts("src", out var sources)) return null;
        var at = WireJson.Prop(item, "at") is { ValueKind: JsonValueKind.Number } n && n.TryGetInt64(out var made) ? made : 0;
        return Clean(rule with { Kinds = kinds, Words = words, Apps = apps, Sources = sources, At = at });

        // False: there is a list with something else in it than texts.
        bool Texts(string key, out string[]? texts)
        {
            texts = null;
            if (WireJson.Prop(item, key) is not { } list) return true;
            var all = list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(WireJson.Text).ToArray() : [null];
            if (all.Contains(null)) return false;
            texts = all!;
            return true;
        }
    }

    /// <summary>Decides between two changes of the same moment: the greater one in UTF-8 wins.</summary>
    internal static string Key(FolderRule rule)
    {
        string?[] parts = [rule.Folder, List("kinds", rule.Kinds?.Select(ItemKinds.Name)), List("words", rule.Words), List("apps", rule.Apps), List("src", rule.Sources)];
        return string.Join('\n', parts.OfType<string>());

        static string? List(string name, IEnumerable<string>? things) => things is null ? null : name + "=" + string.Join('\t', things);
    }

    /// <summary>Whether a change of a rule takes the place of what is known of it.</summary>
    internal static bool Wins(FolderRule rule, FolderRule? known) => known is null || NearclipNode.FolderWins(Key(rule), rule.Ts, Key(known), known.Ts);

    internal static bool Fits(FolderRule rule, SortedItem item) => !rule.IsDeleted &&
        (rule.Kinds is null || rule.Kinds.Any(item.Kinds.Contains)) &&
        (rule.Sources is null || rule.Sources.Contains(item.Source)) &&
        (rule.Apps is null || rule.Apps.Any(a => Search.Fold(a) == item.App)) &&
        (rule.Words is null || rule.Words.Select(Search.Fold).Any(w => item.Texts.Any(t => t.Contains(w, StringComparison.Ordinal))));

    /// <summary>The rule that an item follows: of those that fit the one that names more, then the one that was made first. Null for none.</summary>
    internal static FolderRule? Choose(IEnumerable<FolderRule> rules, SortedItem item) =>
        rules.Where(r => Fits(r, item)).OrderByDescending(r => r.Conditions).ThenBy(r => r.At).ThenBy(r => r.Id, StringComparer.Ordinal).FirstOrDefault();
}
