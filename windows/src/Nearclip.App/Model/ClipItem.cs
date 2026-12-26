using System.Collections.ObjectModel;
using Nearclip.Core;

namespace Nearclip.App.Model;

public enum HistoryFilter { All, Text, Links, Images, Pinned }

public enum ClipKind { Text, Link, Color, Image }

/// <summary>A history row: everything with the same content, which shows as its newest copy (deleting the row deletes all of them). It never changes. When something about it
/// does, there is a new one in its place, so that a list sees which of its rows are other ones now (DESIGN.md §11.2).</summary>
public sealed class ClipItem
{
    static readonly IReadOnlyDictionary<string, StoredClip> None = new Dictionary<string, StoredClip>();

    /// <param name="key">What all the copies hold (<see cref="ContentKey"/>).</param>
    /// <param name="copies">Newest first, at least one.</param>
    /// <param name="folder">The folder of a pinned item (DESIGN.md §9.5); empty: none.</param>
    /// <param name="receipts">By device, the newest copy that was sent to it alone.</param>
    internal ClipItem(string key, IReadOnlyList<StoredClip> copies, string folder, IReadOnlyDictionary<string, StoredClip>? receipts)
    {
        (Key, Copies, Clip, Folder, Receipts) = (key, copies, copies[0], folder, receipts ?? None);
        Ids = copies.Select(c => c.Id).ToArray();
        Pinned = copies.Any(c => c.Pinned);
        Keywords = copies.MaxBy(c => c.KeywordsTs)!.Keywords;
    }

    public string Key { get; }
    public IReadOnlyList<StoredClip> Copies { get; }
    /// <summary>The copy that shows: the newest one, or the newest that fits the filters.</summary>
    public StoredClip Clip { get; private set; }
    public IReadOnlyList<string> Ids { get; }
    public IReadOnlyDictionary<string, StoredClip> Receipts { get; }
    public bool Pinned { get; }
    public string Folder { get; }
    /// <summary>The words that the search finds it by, those of the copy where they were changed last (DESIGN.md §10.1).</summary>
    public string[] Keywords { get; }
    /// <summary>The title of the page behind a link (DESIGN.md §9.7).</summary>
    public string? Title => Clip.Title is { } title && Kind == ClipKind.Link ? title : null;
    /// <summary>The search that it is a result of; null: it shows in its usual place.</summary>
    public SearchQuery? Search { get; private set; }
    /// <summary>The line of an image's text that was found (DESIGN.md §8.6).</summary>
    public string? Found { get; private set; }
    public string Id => Clip.Id;
    public long Time => Clip.OrderingTs;

    /// <summary>What it was the last time as a result, so that the same results are the same rows.</summary>
    ClipItem? _result;

    /// <summary>This item as a result of the filters or of a search.</summary>
    internal ClipItem As(StoredClip copy, SearchQuery? search = null, string? found = null)
    {
        if (search is null && ReferenceEquals(copy, Clip)) return this;
        if (_result is { } known && ReferenceEquals(known.Clip, copy) && known.Search == search && known.Found == found) return known;
        var result = (ClipItem)MemberwiseClone();
        (result.Clip, result.Search, result.Found, result._result) = (copy, search, found, null);
        return _result = result;
    }

    /// <summary>What a look at the text tells.</summary>
    /// <param name="Address">A link with letters in place of their codes, when that is another text.</param>
    sealed record Facts(ClipKind Kind, Uri? Link = null, TextColor? Color = null, string? Address = null);

    Facts? _facts;

    /// <summary>Worked out once, by whoever asks first. Any thread.</summary>
    Facts Look => _facts ??= LookAt(Clip.Clip);

    static Facts LookAt(Clip clip)
    {
        if (clip.IsImage) return new(ClipKind.Image);
        var text = clip.Text ?? "";
        if (text.Length > MaxLink) return new(ClipKind.Text);
        var t = text.Trim();
        if (TextTools.Color(t) is { } color) return new(ClipKind.Color, Color: color);
        if (Format.Link(t) is not { } link) return new(ClipKind.Text);
        return new(ClipKind.Link, link, Address: LinkTitles.Legible(text) is var address && address != text ? address : null);
    }

    public ClipKind Kind => Look.Kind;
    public Uri? Link => Look.Link;
    public TextColor? Color => Look.Color;
    internal string? LegibleAddress => Look.Address;

    /// <summary>A longer text is neither a link nor a color, whatever is around it.</summary>
    const int MaxLink = 10_000;

    public string Text => Clip.Clip.Text ?? "";

    /// <summary>Sensitive text (PROTOCOL.md §12.6): masked until revealed, deleted after 10 minutes, never pinned.</summary>
    public bool IsSensitive => Clip.Clip.IsSensitive;
    /// <summary>Text the user saved in the app (PROTOCOL.md §12.4).</summary>
    public bool IsSnippet => Clip.Clip.IsSnippet;
    public bool CanPin => Clip.Clip.IsPinnable;

    public bool Matches(HistoryFilter filter) => filter switch
    {
        HistoryFilter.Text => Kind is ClipKind.Text or ClipKind.Color,
        HistoryFilter.Links => Kind == ClipKind.Link,
        HistoryFilter.Images => Kind == ClipKind.Image,
        HistoryFilter.Pinned => Pinned,
        _ => true,
    };

    /// <summary>Judged by the beginning, which is enough for a text of any length.</summary>
    public bool LooksLikeCode
    {
        get
        {
            var lines = Text[..Math.Min(Text.Length, 4000)].Split('\n');
            if (lines.Length < 2) return false;
            return lines.Take(6).Count(l => l.StartsWith("  ") || l.StartsWith('\t') || l.TrimEnd().EndsWith('{') ||
                                            l.TrimEnd().EndsWith(';') || l.TrimEnd().EndsWith(')')) >= 2;
        }
    }
}

/// <summary>The row of a folder among the pinned items (DESIGN.md §9.5). It is a row like the others, so that the arrow keys reach it.</summary>
/// <param name="Count">The items in it that match the search and the filters.</param>
public sealed record FolderRow(string Name, int Count, bool IsOpen);

/// <summary>A day group of the history list, which tells of every change of its rows. The pinned items also have rows for their folders.</summary>
/// <param name="day">When the day begins, or that it is the group of the pinned items.</param>
public sealed partial class ClipGroup(string title, long day = 0) : ObservableCollection<object>
{
    internal const long Pinned = long.MaxValue;

    public string Title { get; } = title;
    internal long Day { get; } = day;
    /// <summary>The Pinned section offers "New snippet".</summary>
    public Microsoft.UI.Xaml.Visibility SnippetButton => Day == Pinned ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public override string ToString() => Title;
}
