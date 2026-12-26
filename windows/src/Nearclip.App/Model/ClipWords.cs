using Nearclip.Core;

namespace Nearclip.App.Model;

/// <summary>What the history says about an item in words, whatever it looks like there.</summary>
internal static class ClipWords
{
    static AppModel Model => AppHost.Current.Model;

    /// <summary>What it is. A sensitive text only tells its sort until the user shows it.</summary>
    static string Title(ClipItem item) => item.Kind switch
    {
        _ when Model.IsMasked(item) => Format.SensitiveTitle(item.Clip.Clip),
        ClipKind.Image => item.Found is { } found ? Loc.F("FoundInImage", Loc.KeepAllWords(found)) : Loc.S("Kind_Image"),
        ClipKind.Link => (item.Title is { } title ? title + ", " : "") + Address(item.Link!),
        ClipKind.Color => item.Text.Trim(),
        _ => Format.Preview(item.Text),
    };

    /// <summary>"ko.wikipedia.org/wiki/대한민국", with its letters as in a browser (DESIGN.md §10.3).</summary>
    public static string Address(Uri link) => link.Host + (link.PathAndQuery.Length > 1 ? LinkTitles.Legible(link.PathAndQuery) : "");

    /// <summary>What became of it on other devices, and whether one of them refused it (PROTOCOL.md §12.3).</summary>
    public static List<(string Text, bool IsRefused)> Receipts(ClipItem item) =>
        item.Receipts.Select(r => (Model.ReceiptStatus(r.Value, r.Key), r.Value.Refused is not null && r.Value.Delivered != true)).ToList();

    /// <summary>The keys that choose it: its own (DESIGN.md §9.2), which work everywhere, or its number. Empty: there are none.</summary>
    public static string Keys(ClipItem item) => AppHost.Current.Shortcuts.For(item)?.Short ?? (AppHost.Current.History?.NumberOf(item) is > 0 and var number ? "Ctrl+" + number : "");

    /// <summary>The text of a snippet, with its placeholders apart (DESIGN.md §8.5).</summary>
    public static IEnumerable<(string Text, bool IsPlaceholder)> Pieces(string text)
    {
        var end = 0;
        foreach (var (start, length) in TextTools.Placeholders(text))
        {
            if (start > end) yield return (text[end..start], false);
            yield return (text.Substring(start, length), true);
            end = start + length;
        }
        if (end < text.Length) yield return (text[end..], false);
    }

    /// <summary>All of it, for screen readers.</summary>
    /// <param name="withFolder">Nothing around the item says which folder it is in.</param>
    public static string Name(ClipItem item, bool withFolder)
    {
        var app = item.Clip.Clip.App is { Length: > 0 } name ? " · " + name : "";
        return Loc.F("Row_Accessible", Title(item), Model.SourceName(item.Clip) + app, Format.Relative(item.Clip.OrderingTs)) +
            (withFolder && item.Folder.Length > 0 ? ", " + item.Folder : "") + string.Concat(item.Keywords.Select(k => ", #" + k)) +
            string.Concat(Receipts(item).Select(r => " · " + r.Text));
    }
}
