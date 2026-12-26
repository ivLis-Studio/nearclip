using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>What a list of the history is asked for.</summary>
/// <param name="Folder">Only what is pinned in this one; null: everything.</param>
internal sealed record HistoryQuestion(HistoryFilter Filter, string Query, HistoryScope Scope, string? Folder = null)
{
    public bool Searches => Query.Trim().Length > 0;

    /// <summary>The answer is there without a look at every item.</summary>
    public bool IsQuick => !Searches && Filter is HistoryFilter.All or HistoryFilter.Pinned && Scope == HistoryScope.All;
}

/// <summary>What there is to know for a search besides the items, in the words of the app.</summary>
/// <param name="Devices">The names of the devices by id.</param>
/// <param name="Masked">What a sensitive text shows instead of itself, by the key of the item. It is found by that, so that a search cannot reveal it.</param>
/// <param name="Shown">Sensitive texts that the user has shown.</param>
internal sealed record HistoryWords(string Image, string OtherDevice, IReadOnlyDictionary<string, string> Devices, IReadOnlyDictionary<string, string> Masked, IReadOnlySet<string> Shown,
    bool ReadsImages);

/// <summary>Finds the items of the filters and of the search in the background (PROTOCOL.md §15.4, §16.7), because it has to go through all of them. The list shows what it did
/// before until then. UI thread.</summary>
internal sealed class HistoryFinder
{
    readonly HistorySearch _search = new();
    /// <summary>One question after another, as the search is for one thread.</summary>
    readonly TaskFactory _turns = new(new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler);
    bool _remembers;

    /// <param name="all">Newest first.</param>
    /// <returns>Null: the next search has begun meanwhile.</returns>
    public Task<IHistoryItems?> FindAsync(HistoryQuestion question, IReadOnlyList<ClipItem> all, HistoryWords words)
    {
        _remembers = true;
        return _turns.StartNew(() => AnswerAsync(question, all, words)).Unwrap();
    }

    /// <summary>Nobody searches any more. The texts that were gone through need no memory.</summary>
    public void Forget()
    {
        if (!_remembers) return;
        _remembers = false;
        _ = _turns.StartNew(() => _search.FindAsync("", [], default, 1));
    }

    async Task<IHistoryItems?> AnswerAsync(HistoryQuestion question, IReadOnlyList<ClipItem> all, HistoryWords words)
    {
        bool IsMasked(ClipItem item) => item.IsSensitive && !words.Shown.Contains(item.Id);
        var (kind, fits, days) = (question.Scope.Kind, question.Scope.Copies(), new LocalDays());
        // What a text is has to be worked out the first time.
        var items = all.AsParallel().AsOrdered().Where(i => (question.Folder is null || (i.Pinned && i.Folder == question.Folder)) && i.Matches(question.Filter) &&
            (kind is not { } wanted || (!IsMasked(i) && ItemKinds.Of(i.Clip.Clip).Contains(wanted)))).ToList();
        // The newest copy that fits stands for the item, so that the row says what was asked for.
        if (fits is not null) items = items.Select(i => i.Copies.FirstOrDefault(fits) is { } copy ? i.As(copy) : null).OfType<ClipItem>().OrderByDescending(i => i.Time).ToList();
        if (!question.Searches)
        {
            // Whatever is still being looked for is not wanted any more.
            await _search.FindAsync("", [], default, 1);
            return new FoundItems(items);
        }
        // The day that a week begins with is one of the settings of Windows, which can change.
        var (today, first) = (DateOnly.FromDateTime(DateTime.Now), RuleSummary.Week(Format.Regional)[0]);
        if (await _search.FindAsync(question.Query, items.Select(Text).ToList(), today, first) is not { } results) return null;
        return new FoundItems(items.Zip(results).Where(i => i.Second.Rank is not null).OrderBy(i => i.Second.Rank).Select(i => i.First.As(i.First.Clip, _search.Query, i.Second.Line)).ToList());

        HistorySearch.Item Text(ClipItem item)
        {
            var (sc, isMasked) = (item.Clip, IsMasked(item));
            string?[] fields = [item.Title, sc.Clip.App, item.Folder, words.Devices.GetValueOrDefault(sc.Clip.Src) ?? sc.SrcName ?? words.OtherDevice, sc.Clip.IsImage ? words.Image : null,
                isMasked ? null : item.LegibleAddress, isMasked ? words.Masked.GetValueOrDefault(item.Key) : sc.Clip.Text];
            return new(item.Id, item.Keywords, fields.OfType<string>().ToList(), words.ReadsImages ? sc.ImageText : null, isMasked ? null : sc.Clip, days.Of(sc.OrderingTs));
        }
    }
}
