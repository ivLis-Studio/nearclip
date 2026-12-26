using Nearclip.Core;

namespace Nearclip.App.Model;

internal enum HistoryDays { Any, Today, Yesterday, Week, Day }

/// <summary>A device that something in the history was copied on, also one that is not in the group any more.</summary>
internal sealed record HistoryDevice(string Id, string Name);

/// <summary>The filters by kind, device and date (DESIGN.md §9.4, §11.5). They come on top of the filter in the window and the search.</summary>
/// <param name="Kind">What a text has to be or contain; null: anything.</param>
/// <param name="Device">Null: all.</param>
/// <param name="Day">The day of <see cref="HistoryDays.Day"/>.</param>
internal sealed record HistoryScope(ItemKind? Kind = null, HistoryDevice? Device = null, HistoryDays Days = HistoryDays.Any, DateOnly Day = default)
{
    public static readonly HistoryScope All = new();

    /// <summary>The copies that fit. Null: all of them.</summary>
    public Func<StoredClip, bool>? Copies()
    {
        if (Device is null && Days == HistoryDays.Any) return null;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var (from, to) = Days switch
        {
            HistoryDays.Today => (LocalDays.Begin(today), long.MaxValue),
            HistoryDays.Yesterday => (LocalDays.Begin(today.AddDays(-1)), LocalDays.Begin(today)),
            HistoryDays.Week => (LocalDays.Begin(today.AddDays(-6)), long.MaxValue),
            HistoryDays.Day => (LocalDays.Begin(Day), LocalDays.Begin(Day.AddDays(1))),
            _ => (long.MinValue, long.MaxValue),
        };
        return sc => (Device is null || sc.Clip.Src == Device.Id) && sc.OrderingTs is var time && from <= time && time < to;
    }
}

/// <summary>The days that things were copied on, by the clock of this PC. Those of one day mostly come one after another, so a date is looked up once for all of them: for each of
/// thousands that would take longer than everything else.</summary>
internal sealed class LocalDays
{
    DateOnly _day;
    long _to;

    /// <summary>When the last day that was asked for begins.</summary>
    public long From { get; private set; } = long.MaxValue;

    public DateOnly Of(long ms)
    {
        if (ms >= From && ms < _to) return _day;
        _day = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime);
        (From, _to) = (Begin(_day), Begin(_day.AddDays(1)));
        return _day;
    }

    public static long Begin(DateOnly day) => new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)).ToUnixTimeMilliseconds();
}

/// <summary>What an item can be (PROTOCOL.md §16.5), for the filters and the rules of folders.</summary>
internal static class KindWords
{
    /// <summary>What a text can be besides a text, in the order of the menus (DESIGN.md §11.5).</summary>
    public static readonly IReadOnlyList<ItemKind> Special = [ItemKind.Phone, ItemKind.Email, ItemKind.Address, ItemKind.Account, ItemKind.Date, ItemKind.Color];

    public static readonly IReadOnlyList<ItemKind> All = [ItemKind.Text, ItemKind.Link, ItemKind.Image, .. Special];

    public static string Name(ItemKind kind) => Loc.S(kind switch
    {
        ItemKind.Text => "Filter_Text",
        ItemKind.Link => "Filter_Links",
        ItemKind.Image => "Filter_Images",
        _ => "Kind" + kind,
    });

    public static string Glyph(ItemKind kind) => kind switch
    {
        ItemKind.Link => "\uE71B",
        ItemKind.Image => "\uE91B",
        ItemKind.Phone => "\uE717",
        ItemKind.Email => "\uE715",
        ItemKind.Address => "\uE707",
        ItemKind.Account => "\uE825",
        ItemKind.Date => "\uE787",
        ItemKind.Color => "\uE790",
        _ => "\uE8E4",
    };
}
