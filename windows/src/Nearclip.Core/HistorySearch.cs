using System.Runtime.CompilerServices;

namespace Nearclip.Core;

/// <summary>Finds items of the history while the user types (PROTOCOL.md §15.4, §16.7). One of them can have megabytes of text, so they are gone through in the
/// background, and what came out for an item counts for as long as nothing about it changes. For one thread, to which every await comes back.</summary>
public sealed class HistorySearch
{
    /// <summary>What there is to go through of an item.</summary>
    /// <param name="Fields">The one that can be long comes last.</param>
    /// <param name="ImageText">Another field, of which the line that was found shows (DESIGN.md §8.6).</param>
    /// <param name="Clip">Tells what it is. Null: that stays hidden.</param>
    /// <param name="Day">When it was copied.</param>
    public sealed record Item(string Id, IReadOnlyList<string> Keywords, IReadOnlyList<string> Fields, string? ImageText = null, Clip? Clip = null, DateOnly Day = default)
    {
        internal bool IsSame(Item other) => ImageText == other.ImageText && Day == other.Day && Clip?.Text == other.Clip?.Text && Keywords.SequenceEqual(other.Keywords) &&
            Fields.SequenceEqual(other.Fields);
    }

    /// <param name="Rank">How well an item fits; null: it does not.</param>
    /// <param name="Line">What was found in an image.</param>
    public readonly record struct Result(int? Rank, string? Line);

    /// <summary>Long texts as the search takes them, for as long as they are in the history.</summary>
    static readonly ConditionalWeakTable<string, string> Composed = [];

    (string Text, DateOnly Today, int First) _asked = ("", default, 1);
    Dictionary<string, (Item Item, Result Result)> _known = [];
    CancellationTokenSource _looking = new();

    /// <summary>What is looked for.</summary>
    public SearchQuery Query { get; private set; } = new("");

    /// <summary>A result for each of the items: at once when all of them are known, else when the background is through with the others. Null: the next
    /// search has begun meanwhile.</summary>
    /// <param name="first">The day a week begins with, from 1 for Monday to 7.</param>
    public async Task<IReadOnlyList<Result>?> FindAsync(string text, IReadOnlyList<Item> items, DateOnly today, int first)
    {
        _looking.Cancel();
        var over = (_looking = new()).Token;
        if ((text, today, first) != _asked) (_asked, Query, _known) = ((text, today, first), new SearchQuery(text, today, first), []);
        var query = Query;
        var open = items.Where(i => !_known.TryGetValue(i.Id, out var known) || !known.Item.IsSame(i)).ToList();
        if (open.Count > 0)
        {
            var results = await Task.Run(() => open.TakeWhile(_ => !over.IsCancellationRequested).Select(i => Look(query, i)).ToList());
            if (query != Query) return null;
            // Also when it was interrupted, as the history can change again and again.
            foreach (var (item, result) in open.Zip(results)) _known[item.Id] = (item, result);
            if (over.IsCancellationRequested) return null;
        }
        return items.Select(i => _known[i.Id].Result).ToList();
    }

    static Result Look(SearchQuery query, Item item)
    {
        var fields = item.Fields.Append(item.ImageText ?? "").Select(Compose).ToList();
        var rank = query.Rank(item.Keywords.Select(Search.Compose).ToList(), fields, item.Clip is { } clip ? () => ItemKinds.Of(clip) : null, item.Day);
        return new(rank, rank is null || item.ImageText is null ? null : RecognizedText.Find(item.ImageText, query));
    }

    static string Compose(string text) => text.Length < 1000 ? Search.Compose(text) : Composed.GetValue(text, Search.Compose);
}
