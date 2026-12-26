using System.Collections.ObjectModel;

namespace Nearclip.App.Model;

/// <summary>What a list of the history shows, from above and as far as there is room: making thousands of rows takes a moment, and nobody looks at all of them
/// (DESIGN.md §11.2).</summary>
internal sealed class HistoryList
{
    /// <summary>So many rows are made at first, and so many more when the end is only this far away, so that nobody sees it.</summary>
    public const int FirstRoom = 150, MoreRoom = 300, NearEnd = 40;

    int _left;

    HistoryList(int room) => _left = room;

    public List<ClipGroup> Groups { get; } = [];
    /// <summary>There are more items than there is room for.</summary>
    public bool HasMore { get; private set; }

    public IEnumerable<ClipItem> Items => Groups.SelectMany(g => g).OfType<ClipItem>();

    // ------------------------------------------------------------------ the orders

    /// <summary>As they are, without titles: the results of a search, the best ones first, and a row of cards.</summary>
    public static HistoryList Plain(IEnumerable<ClipItem> items, int room)
    {
        var list = new HistoryList(room);
        list.Groups.Add(new ClipGroup(""));
        list.Add(list.Groups[0], items);
        return list;
    }

    /// <summary>The pinned items by folder, and then the days. What is in a closed folder stands at its time as well, so that nothing vanishes in one (§11.4).</summary>
    /// <param name="onlyPinned">There are no days.</param>
    public static HistoryList ByFolder(IHistoryItems items, Func<string, bool> isOpen, bool onlyPinned, int room)
    {
        var list = new HistoryList(room);
        var loose = items.In("");
        if (loose.Count + items.Folders.Count > 0)
        {
            var pinned = new ClipGroup(Loc.S("Section_Pinned"), ClipGroup.Pinned);
            list.Groups.Add(pinned);
            list.Add(pinned, loose);
            foreach (var folder in items.Folders)
            {
                var (inside, open) = (items.In(folder), isOpen(folder));
                list.Add(pinned, [new FolderRow(folder, inside.Count, open)]);
                if (open) list.Add(pinned, inside);
            }
        }
        if (!onlyPinned) list.AddDays(items.All.Where(i => !i.Pinned || (i.Folder.Length > 0 && !isOpen(i.Folder))));
        return list;
    }

    /// <summary>Only the days. Pinned items stand at their time, too.</summary>
    public static HistoryList ByDay(IHistoryItems items, int room)
    {
        var list = new HistoryList(room);
        list.AddDays(items.All);
        return list;
    }

    void Add(ClipGroup group, IEnumerable<object> rows)
    {
        foreach (var row in rows)
        {
            if (HasMore |= _left == 0) return;
            group.Add(row);
            _left--;
        }
    }

    void AddDays(IEnumerable<ClipItem> items)
    {
        var days = new LocalDays();
        foreach (var item in items)
        {
            if (HasMore |= _left == 0) return;
            if (item.Time < days.From)
            {
                days.Of(item.Time);
                Groups.Add(new ClipGroup(Format.DaySection(item.Time), days.From));
            }
            Groups[^1].Add(item);
            _left--;
        }
    }

    // ------------------------------------------------------------------ the rows of a list that shows already

    /// <summary>Makes them into these, one change after another and only where something is different. The rows in view stay as they are that way, and so do the selection and the
    /// place of the list.</summary>
    public static void Exchange(ObservableCollection<ClipGroup> groups, IReadOnlyList<ClipGroup> wanted)
    {
        var titles = wanted.Select(TitleOf).ToHashSet();
        for (var i = groups.Count - 1; i >= 0; i--)
            if (!titles.Contains(TitleOf(groups[i]))) groups.RemoveAt(i);
        for (var i = 0; i < wanted.Count; i++)
            if (i < groups.Count && TitleOf(groups[i]) == TitleOf(wanted[i])) Exchange(groups[i], wanted[i]);
            else groups.Insert(i, wanted[i]);

        static (long, string) TitleOf(ClipGroup group) => (group.Day, group.Title);
    }

    static void Exchange(ClipGroup rows, ClipGroup wanted)
    {
        // Mostly it is about one of them, and all the others are the same.
        int first = 0, same = 0, most = Math.Min(rows.Count, wanted.Count);
        while (first < most && Equals(rows[first], wanted[first])) first++;
        while (same < most - first && Equals(rows[^(same + 1)], wanted[^(same + 1)])) same++;
        var stay = wanted.Skip(first).Take(wanted.Count - same - first).Select(KeyOf).ToHashSet();
        for (var i = rows.Count - same - 1; i >= first; i--)
            if (!stay.Contains(KeyOf(rows[i]))) rows.RemoveAt(i);
        var there = rows.Skip(first).Take(rows.Count - same - first).Select(KeyOf).ToHashSet();
        for (var i = first; i < wanted.Count - same; i++)
        {
            var key = KeyOf(wanted[i]);
            if (!there.Contains(key))
            {
                rows.Insert(i, wanted[i]);
                continue;
            }
            var at = i;
            while (KeyOf(rows[at]) != key) at++;
            if (at > i)
            {
                rows.RemoveAt(at);
                rows.Insert(i, wanted[i]);
            }
            else if (!Equals(rows[i], wanted[i])) rows[i] = wanted[i];
        }

        static string KeyOf(object row) => row is FolderRow folder ? "folder/" + folder.Name : ((ClipItem)row).Key;
    }
}
