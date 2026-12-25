using System.Globalization;
using Xunit;

namespace Nearclip.Core.Tests;

/// <summary>The line under a device that has a rule (DESIGN.md §9.12).</summary>
public sealed class RuleSummaryTests
{
    static readonly Dictionary<string, string> English = new()
    {
        ["RulesText"] = "Text", ["RulesLinks"] = "Links", ["RulesImages"] = "Images", ["RulesFiles"] = "Copied files", ["RulesCodes"] = "Verification codes",
        ["RulesNothing"] = "Nothing", ["RulesEveryDay"] = "Every day", ["RulesWeekdays"] = "Weekdays", ["RulesWeekend"] = "Weekends",
    };

    static string? Of(DeviceRule? rule, bool computer = true, string regional = "de-DE") =>
        RuleSummary.Of(rule, computer, key => English[key], CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo(regional));

    static RuleTimes At(int from, int to, params int[] days) => new(days, from, to);

    [Fact]
    public void ARule_FitsInOneLine()
    {
        Assert.Equal("Links · Weekdays 09:00–18:00", Of(new DeviceRule([RuleKind.Link], At(540, 1080, 1, 2, 3, 4, 5))));
        Assert.Equal("Text, Images, Copied files", Of(new DeviceRule([RuleKind.Image, RuleKind.File, RuleKind.Text])));
        Assert.Equal("Weekends 22:30–06:00", Of(new DeviceRule(null, At(1350, 360, 7, 6))));
        Assert.Equal("Every day 9:00 AM–6:00 PM", Of(new DeviceRule(null, At(540, 1080, 1, 2, 3, 4, 5, 6, 7)), regional: "en-US"));
        // The same time twice is the whole day.
        Assert.Equal("Mon, Wed, Sun", Of(new DeviceRule(null, At(0, 0, 7, 3, 1))));
        Assert.Equal("Sun, Mon, Wed", Of(new DeviceRule(null, At(0, 0, 7, 3, 1)), regional: "en-US"));
        // Hours for nothing say nothing.
        Assert.Equal("Nothing", Of(new DeviceRule([], At(540, 1080, 1))));
        Assert.Null(Of(null));
        Assert.Null(Of(new DeviceRule()));
    }

    [Fact]
    public void APhone_HasNoCopiedFiles()
    {
        Assert.Null(Of(new DeviceRule([RuleKind.Text, RuleKind.Link, RuleKind.Image, RuleKind.Code]), computer: false));
        Assert.Equal("Text, Links, Images, Verification codes", Of(new DeviceRule([RuleKind.Text, RuleKind.Link, RuleKind.Image, RuleKind.Code])));
        Assert.Equal("Nothing", Of(new DeviceRule([RuleKind.File]), computer: false));
        Assert.Equal(["RulesText", "RulesLinks", "RulesImages", "RulesCodes"], RuleSummary.Kinds(computer: false).Select(RuleSummary.Label));
    }

    [Theory]
    [InlineData("de-DE", 1, 2, 3, 4, 5, 6, 7)]
    [InlineData("en-US", 7, 1, 2, 3, 4, 5, 6)]
    [InlineData("ar-EG", 6, 7, 1, 2, 3, 4, 5)]
    public void TheWeek_StartsLikeTheCalendar(string culture, params int[] days) => Assert.Equal(days, RuleSummary.Week(CultureInfo.GetCultureInfo(culture)));
}
