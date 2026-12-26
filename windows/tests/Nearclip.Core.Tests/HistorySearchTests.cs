using System.Collections.Concurrent;
using System.Text;
using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>The search in the history of the app, as the user types and as the history changes (PROTOCOL.md §15.4).</summary>
public sealed class HistorySearchTests
{
    /// <summary>The one thread of the window. Every await comes back to it.</summary>
    sealed class OneThread : SynchronizationContext
    {
        readonly BlockingCollection<Action> _work = [];

        public override void Post(SendOrPostCallback d, object? state) => _work.Add(() => d(state));

        public static void Run(Func<Task> test)
        {
            var (thread, before) = (new OneThread(), Current);
            SetSynchronizationContext(thread);
            try
            {
                var task = test();
                task.ContinueWith(_ => thread._work.CompleteAdding(), TaskScheduler.Default);
                foreach (var work in thread._work.GetConsumingEnumerable()) work();
                task.GetAwaiter().GetResult();
            }
            finally { SetSynchronizationContext(before); }
        }
    }

    static HistorySearch.Item Item(string id, string text, string[]? keywords = null, string? image = null) => new(id, keywords ?? [], ["Pixel 9", text], image);

    /// <summary>A Saturday.</summary>
    static readonly DateOnly Today = new(2026, 12, 26);

    static Task<IReadOnlyList<HistorySearch.Result>?> Find(HistorySearch search, string text, IReadOnlyList<HistorySearch.Item> items) => search.FindAsync(text, items, Today, 1);

    static string Text(IReadOnlyList<HistorySearch.Result>? results) =>
        string.Join(' ', results!.Select(r => (r.Rank?.ToString() ?? "-") + (r.Line is null ? "" : "[" + r.Line + "]")));

    [Fact]
    public void Results_StayUntilSomethingChanges() => OneThread.Run(async () =>
    {
        var search = new HistorySearch();
        List<HistorySearch.Item> items = [Item("a", "은행 계좌 110-482".Normalize(NormalizationForm.FormD)), Item("b", "Dinner", ["계좌"]), Item("c", "Image", image: "Boarding pass\nSeoul to Berlin")];
        Assert.Equal("2 0 -", Text(await Find(search, "계좌", items)));
        Assert.Equal("2 1 -", Text(await Find(search, "계ㅈ", items)));
        Assert.Equal("- - 2[Seoul to Berlin]", Text(await Find(search, "berlin pixel", items)));

        // The same, and one less.
        Assert.True(Find(search, "berlin pixel", items).IsCompleted);
        items.RemoveAt(1);
        Assert.True(Find(search, "berlin pixel", items).IsCompleted);
        items[0] = Item("a", "To Berlin");
        items.Add(Item("d", "From Berlin"));
        var changed = Find(search, "berlin pixel", items);
        Assert.False(changed.IsCompleted);
        Assert.Equal("2 2[Seoul to Berlin] 2", Text(await changed));
        items[1] = items[1] with { Keywords = ["berlin pixel"] };
        Assert.Equal("2 0[Seoul to Berlin] 2", Text(await Find(search, "berlin pixel", items)));
        items[1] = items[1] with { ImageText = null };
        Assert.Equal("2 0 2", Text(await Find(search, "berlin pixel", items)));

        // Nothing is looked for any more.
        var end = Find(search, "", []);
        Assert.True(end.IsCompleted);
        Assert.Empty((await end)!);
        Assert.True(search.Query.IsEmpty);
    });

    [Fact]
    public void OnlyTheLastSearch_HasAResult() => OneThread.Run(async () =>
    {
        var search = new HistorySearch();
        var items = Enumerable.Range(0, 200).Select(i => Item("item" + i, string.Concat(Enumerable.Repeat("some words ", 2000)) + i)).ToList();
        var typed = Enumerable.Range(1, 8).Select(length => Find(search, "words 19"[..length], items)).ToList();
        var results = await Task.WhenAll(typed);
        Assert.All(results[..^1], Assert.Null);
        Assert.Equal(200, results[^1]!.Count(r => r.Rank == 2 || r.Rank is null));
        Assert.Equal(Enumerable.Range(0, 200).Count(i => i.ToString().Contains("19")), results[^1]!.Count(r => r.Rank == 2));

        // The same is looked for while the history changes: the first one gives way, and what it had found is not lost.
        var first = Find(search, "words 1", items);
        List<HistorySearch.Item> more = [Item("new", "words 1"), .. items];
        var second = Find(search, "words 1", more);
        Assert.Null(await first);
        Assert.Equal(201, (await second)!.Count);
        Assert.True(Find(search, "words 1", items).IsCompleted);
    });

    /// <summary>Words can stand for a kind or a day (PROTOCOL.md §16.7). What is masked does not say what it is.</summary>
    [Fact]
    public void WordsThatMeanSomething_FindWhatFits() => OneThread.Run(async () =>
    {
        var search = new HistorySearch();
        HistorySearch.Item Clip(string text, int daysAgo, bool masked = false) =>
            Item(text, masked ? "Card number" : text) with { Clip = masked ? null : new Clip("", 0, "", "text", Text: text), Day = Today.AddDays(-daysAgo) };
        List<HistorySearch.Item> items = [Clip("010-1234-5678", 0), Clip("010-9876-5432", 1), Clip("phone number of Kim", 1), Clip("02-123-4567", 0, masked: true)];
        Assert.Equal("3 3 2 -", Text(await Find(search, "phone number", items)));
        Assert.Equal("- 3 3 -", Text(await Find(search, "yesterday phone", items)));
        Assert.Equal("- 3 3 -", Text(await Find(search, "yesterday", items)));
        Assert.Equal("3 - - 3", Text(await Find(search, "today", items)));
        Assert.Equal("3 3 3 3", Text(await Find(search, "this week", items)));
        // At midnight, and in a country where the week begins on Saturday.
        Assert.Equal("3 - - 3", Text(await search.FindAsync("yesterday", items, Today.AddDays(1), 1)));
        Assert.Equal("3 - - 3", Text(await search.FindAsync("this week", items, Today, 6)));
    });
}
