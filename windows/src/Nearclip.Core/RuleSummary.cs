using System.Globalization;

namespace Nearclip.Core;

/// <summary>The rule of a device in one line: "Links · Weekdays 09:00–18:00" (DESIGN.md §9.12).</summary>
public static class RuleSummary
{
    /// <summary>The kinds a rule is about, in the order they are listed. Copied files only go to computers (PROTOCOL.md §12.7).</summary>
    public static IReadOnlyList<RuleKind> Kinds(bool computer) => computer
        ? [RuleKind.Text, RuleKind.Link, RuleKind.Image, RuleKind.File, RuleKind.Code]
        : [RuleKind.Text, RuleKind.Link, RuleKind.Image, RuleKind.Code];

    /// <summary>The name of the text for a kind.</summary>
    public static string Label(RuleKind kind) => kind switch
    {
        RuleKind.Text => "RulesText",
        RuleKind.Link => "RulesLinks",
        RuleKind.Image => "RulesImages",
        RuleKind.File => "RulesFiles",
        _ => "RulesCodes",
    };

    /// <summary>The days (1 = Monday) in the order of a calendar.</summary>
    public static IReadOnlyList<int> Week(CultureInfo regional) =>
        Enumerable.Range(0, 7).Select(i => ((int)regional.DateTimeFormat.FirstDayOfWeek + 6 + i) % 7 + 1).ToArray();

    /// <param name="text">The texts of the app by their names.</param>
    /// <param name="language">For the names of the days.</param>
    /// <param name="regional">For their order and the times.</param>
    /// <returns>Null when the device gets everything.</returns>
    public static string? Of(DeviceRule? rule, bool computer, Func<string, string> text, CultureInfo language, CultureInfo regional)
    {
        if (rule is null) return null;
        var (all, kinds) = (Kinds(computer), Kinds(computer).Where(rule.Takes).ToList());
        if (kinds.Count == 0) return text("RulesNothing");
        var parts = new List<string>();
        if (kinds.Count < all.Count) parts.Add(string.Join(", ", kinds.Select(k => text(Label(k)))));
        if (rule.When is { } when) parts.Add(Times(when, text, language, regional));
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    static string Times(RuleTimes when, Func<string, string> text, CultureInfo language, CultureInfo regional)
    {
        var days = when.Days.Order().ToArray() switch
        {
            [1, 2, 3, 4, 5, 6, 7] => text("RulesEveryDay"),
            [1, 2, 3, 4, 5] => text("RulesWeekdays"),
            [6, 7] => text("RulesWeekend"),
            var some => string.Join(", ", Week(regional).Where(some.Contains).Select(d => language.DateTimeFormat.AbbreviatedDayNames[d % 7])),
        };
        // The same time twice means the whole day.
        return when.From == when.To ? days : $"{days} {Time(when.From)}–{Time(when.To)}";

        string Time(int minute) => TextTools.ShortTime(DateTime.Today.AddMinutes(minute), regional);
    }
}
