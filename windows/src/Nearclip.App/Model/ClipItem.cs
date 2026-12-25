using Nearclip.Core;

namespace Nearclip.App.Model;

public enum HistoryFilter { All, Text, Links, Images, Pinned }

public enum ClipKind { Text, Link, Color, Image }

/// <summary>A history row: newest clip of a set with identical content (deleting the row deletes all of them).</summary>
public sealed class ClipItem
{
    public StoredClip Clip { get; set; } = null!;
    public List<string> Ids { get; } = [];
    public Dictionary<string, StoredClip> Receipts { get; } = [];
    public bool Pinned { get; set; }
    /// <summary>The folder of a pinned item (DESIGN.md §9.5); empty: none.</summary>
    public string Folder { get; set; } = "";
    /// <summary>The title of the page behind a link (DESIGN.md §9.7).</summary>
    public string? Title => Kind == ClipKind.Link ? Clip.Title : null;
    /// <summary>Position in the visible list (0-based) for the Ctrl+1…9 hints; -1 when not shown.</summary>
    public int Index { get; set; } = -1;
    /// <summary>The line of an image's text that matches the search (DESIGN.md §8.6).</summary>
    public string? Found { get; set; }
    public string Id => Clip.Id;

    ClipKind? _kind;
    Uri? _link;
    TextColor? _color;

    public ClipKind Kind
    {
        get
        {
            if (_kind is { } k) return k;
            if (Clip.Clip.IsImage) _kind = ClipKind.Image;
            else
            {
                var t = (Clip.Clip.Text ?? "").Trim();
                if ((_color = TextTools.Color(t)) is not null) _kind = ClipKind.Color;
                else if ((_link = Format.Link(t)) is not null) _kind = ClipKind.Link;
                else _kind = ClipKind.Text;
            }
            return _kind.Value;
        }
    }

    public Uri? Link => Kind == ClipKind.Link ? _link : null;
    public TextColor? Color => Kind == ClipKind.Color ? _color : null;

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

    public bool LooksLikeCode
    {
        get
        {
            var lines = Text.Split('\n');
            if (lines.Length < 2) return false;
            return lines.Take(6).Count(l => l.StartsWith("  ") || l.StartsWith('\t') || l.TrimEnd().EndsWith('{') ||
                                            l.TrimEnd().EndsWith(';') || l.TrimEnd().EndsWith(')')) >= 2;
        }
    }
}

/// <summary>The row of a folder among the pinned items (DESIGN.md §9.5). It is a row like the others, so that the arrow keys reach it.</summary>
public sealed class FolderRow(string name, int count, bool isOpen)
{
    public string Name { get; } = name;
    /// <summary>The items in it that match the search and the filters.</summary>
    public int Count { get; } = count;
    public bool IsOpen { get; } = isOpen;
}

/// <summary>A day group of the history list. The pinned items also have rows for their folders.</summary>
public sealed class ClipGroup : List<object>
{
    public ClipGroup(string title, IEnumerable<object> rows, bool pinned = false) : base(rows)
    {
        Title = title;
        IsPinned = pinned;
    }

    public string Title { get; }
    /// <summary>The Pinned section, which offers "New snippet".</summary>
    public bool IsPinned { get; }
    public Microsoft.UI.Xaml.Visibility SnippetButton => IsPinned ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public override string ToString() => Title;
}
