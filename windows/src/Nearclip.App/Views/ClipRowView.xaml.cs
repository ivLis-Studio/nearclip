using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>One history row (DESIGN.md §4.4): leading glyph / thumbnail / swatch, two-line title, source · app · time caption,
/// pin indicator, Ctrl+N hint or hover actions. Sensitive text is masked until shown and counts down to its deletion;
/// snippets carry a tag (DESIGN.md §7.1). An image found by its text shows the line that matches (§8.6), a link the title and the picture of its
/// page (§9.7, §10.3), and while items are being selected every row shows the number of its turn (§8.2). Its keywords follow the pin (§10.1).
/// It is also what a card of one line has in it (§10.4).</summary>
public sealed partial class ClipRowView : UserControl, IClipView
{
    public static readonly DependencyProperty ItemProperty =
        DependencyProperty.Register(nameof(Item), typeof(ClipItem), typeof(ClipRowView), new PropertyMetadata(null, (d, _) => ((ClipRowView)d).Bind()));

    readonly CountdownText _countdown;
    bool _isCard, _picking;
    /// <summary>The keywords that are not filled.</summary>
    IEnumerable<TextBlock> _accents = [];

    public ClipRowView()
    {
        InitializeComponent();
        SnippetTagText.Text = Loc.S("Snippet_Tag");
        (Caption.Main, Caption.App, Caption.Dot, Caption.Folder, Caption.Keywords) = (CaptionDevice, CaptionApp, CaptionDot, FolderText, Keywords);
        _countdown = new CountdownText(this, Countdown);
    }

    public ClipItem? Item { get => (ClipItem?)GetValue(ItemProperty); set => SetValue(ItemProperty, value); }

    /// <summary>It is a card of its own, with a line about what it is and one about where it is from. Set before the item.</summary>
    public bool IsCard
    {
        get => _isCard;
        set
        {
            _isCard = value;
            Root.ClearValue(Panel.BackgroundProperty);
            Root.Style = Controls.Themed.Style("ClipCard");
            Root.Padding = new Thickness(10, 0, 10, 0);
            CopiedMark.Margin = GlowMark.Margin = new Thickness(-10, 0, -10, 0);
            Width = 252 * WindowHelper.Growth;
            HighContrastAdjustment = ElementHighContrastAdjustment.None;
        }
    }

    /// <summary>Beside the tag and the keywords there would be no room for the name of the device: they get a line of their own.</summary>
    void MakeSecondLine()
    {
        Caption.Keywords = null;
        foreach (var part in new FrameworkElement[] { SnippetTag, Keywords })
        {
            Caption.Children.Remove(part);
            SecondLine.Children.Add(part);
        }
        Grid.SetColumn(Keywords, 1);
    }

    /// <summary>For the picture of it that hangs on the pointer while it is being dragged.</summary>
    internal void HideShortcut() => Shortcut.Visibility = Visibility.Collapsed;

    static AppModel Model => AppHost.Current.Model;

    void Bind()
    {
        if (Item is not { } item) return;
        // The window does not grow with the text any more.
        if (!_isCard && SecondLine.Children.Count == 0 && WindowHelper.TextScale > WindowHelper.Growth) MakeSecondLine();
        var sc = item.Clip;
        var c = sc.Clip;
        GlyphTile.Visibility = Visibility.Visible;
        ThumbTile.Visibility = Visibility.Collapsed;
        Swatch.Visibility = Visibility.Collapsed;
        GlowMark.Visibility = Visibility.Collapsed;
        ShowTile(isWide: false, isWhole: false);
        Title.FontFamily = (FontFamily)Application.Current.Resources["ContentControlThemeFontFamily"];
        Title.FontSize = 13;
        TitleMain.FontWeight = FontWeights.Normal;
        TitleMain.Text = "";
        TitleExtra.Text = "";
        while (Title.Inlines.Count > 2) Title.Inlines.RemoveAt(2);
        GlyphTile.Style = Controls.Themed.Style("TileSubtle");
        Glyph.Style = Controls.Themed.Style("IconSecondary");
        AddressText.Visibility = Visibility.Collapsed;
        var masked = Model.IsMasked(item);
        switch (masked ? (ClipKind?)null : item.Kind)
        {
            case null:
            {
                // Sensitive text shows what it is, not what it says, until the user shows it.
                Glyph.Glyph = "\uE72E";
                TitleMain.Text = Format.SensitiveTitle(c);
                Title.MaxLines = 1;
                break;
            }
            case ClipKind.Image:
            {
                Glyph.Glyph = "\uE91B";
                _ = LoadThumbnail(item, 80);
                if (item.Found is { } found)
                {
                    TitleMain.Text = Loc.F("FoundInImage", Loc.KeepAllWords(found));
                    Title.MaxLines = 2;
                    break;
                }
                // Not every device says how large its pictures are.
                var size = (c.W ?? 0) > 0 && (c.H ?? 0) > 0 ? (c.W!.Value, c.H!.Value) : Thumbnails.SizeOf(sc.Id);
                var dims = size is { } s ? $" · {s.W}×{s.H}" : "";
                TitleMain.Text = Loc.S("Kind_Image");
                TitleExtra.Text = dims + " · " + Format.Bytes(c.Size ?? 0);
                Title.MaxLines = 1;
                break;
            }
            case ClipKind.Link:
            {
                Glyph.Glyph = "\uE71B";
                GlyphTile.Style = Controls.Themed.Style("TileIris");
                Glyph.Style = Controls.Themed.Style("IconIris");
                if (Thumbnails.OfLink(sc) is { } picture)
                {
                    ShowTile(picture.IsWide, isWhole: !picture.IsWide);
                    _ = LoadThumbnail(item, 110);
                }
                var u = item.Link!;
                TitleMain.FontWeight = Loc.Strong;
                Title.MaxLines = 1;
                var address = ClipWords.Address(u);
                if (item.Title is { } title)
                {
                    TitleMain.Text = Loc.KeepAllWords(title);
                    AddressText.Text = address;
                    AddressText.Visibility = _isCard ? Visibility.Collapsed : Visibility.Visible;
                    break;
                }
                TitleMain.Text = u.Host;
                SetText(TitleExtra, address[u.Host.Length..], item.IsSnippet);
                break;
            }
            case ClipKind.Color:
            {
                GlyphTile.Visibility = Visibility.Collapsed;
                Swatch.Visibility = Visibility.Visible;
                var color = item.Color!;
                Swatch.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B));
                TitleMain.Text = Format.ColorTitle(item);
                Title.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                Title.MaxLines = 1;
                break;
            }
            default:
            {
                Glyph.Glyph = "\uE8E4";
                var preview = Format.Preview(item.Text);
                SetText(TitleMain, preview.Length == 0 ? " " : Loc.KeepAllWords(preview), item.IsSnippet);
                Title.MaxLines = 2;
                if (item.LooksLikeCode)
                {
                    Title.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                    Title.FontSize = 12;
                }
                break;
            }
        }
        if (_isCard) Title.MaxLines = 1;
        _countdown.Show(item.IsSensitive && !_isCard ? sc.ExpiresAt : null);
        SnippetTag.Visibility = item.IsSnippet ? Visibility.Visible : Visibility.Collapsed;
        ShowPlace(item);
        HoverActions.Show(item);
        ShowDevices();
    }

    /// <param name="isWide">For a picture of a page, which is mostly twice as wide as high (DESIGN.md §10.3).</param>
    /// <param name="isWhole">A logo, on white, for which most are drawn.</param>
    void ShowTile(bool isWide, bool isWhole)
    {
        Tile.Width = isWide ? 58 : 36;
        Thumb.Stretch = isWhole ? Stretch.Uniform : Stretch.UniformToFill;
        Thumb.Margin = new Thickness(isWhole ? 3 : 0);
        ThumbTile.Background = isWhole ? new SolidColorBrush(Microsoft.UI.Colors.White) : null;
    }

    /// <summary>On the cards, among the results of a search and where the item stands at its time, as its folder is closed (DESIGN.md §11.4), nothing else says which folder it is
    /// in.</summary>
    bool NamesFolder => _isCard || Item?.Search is not null || AppHost.Current.History is { IsAround: true } || Item is { Folder.Length: > 0 } item && !Model.IsFolderOpen(item.Folder);

    /// <summary>The pin or the folder, and the keywords.</summary>
    void ShowPlace(ClipItem item)
    {
        var folder = NamesFolder ? item.Folder : "";
        PinGlyph.Visibility = item.Pinned ? Visibility.Visible : Visibility.Collapsed;
        PinGlyph.Glyph = folder.Length > 0 ? "\uE8D5" : "\uE840";
        FolderText.Text = folder;
        FolderText.Visibility = folder.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _accents = Keywords.Show(item.Keywords, item.Search);
        SecondLine.Visibility = SecondLine.Children.Any(part => part.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The device and the app it comes from, how long ago, and what became of it on other devices. Also when a device comes, goes or
    /// gets another name.</summary>
    public void ShowDevices()
    {
        if (Item is not { } item) return;
        var sc = item.Clip;
        SourceGlyph.Glyph = Model.SourceGlyph(sc);
        CaptionDevice.Text = Model.SourceName(sc);
        CaptionApp.Text = sc.Clip.App is { Length: > 0 } app ? " · " + app : "";
        CaptionTime.Text = sc.LocalOnly ? Loc.S("TooLarge") : Format.Relative(sc.OrderingTs);
        CaptionTime.Style = Controls.Themed.Style(sc.LocalOnly ? "TextWarning" : "TextSecondary");
        ReceiptLabels.Children.Clear();
        foreach (var (status, isRefused) in _isCard ? [] : ClipWords.Receipts(item))
        {
            ReceiptLabels.Children.Add(new TextBlock
            {
                Text = status, FontSize = 11.5, MaxLines = 2, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                Style = Controls.Themed.Style(isRefused ? "TextWarning" : "TextSecondary"),
            });
        }
        if (!_isCard)
            Controls.Themed.FollowRow(Root, [GlyphTile, Glyph, AddressText, Countdown, SourceGlyph, CaptionDevice, CaptionApp, CaptionDot, CaptionTime, SnippetTagText, PinGlyph,
                FolderText, Shortcut, .. Title.Inlines, .. ReceiptLabels.Children, .. _accents]);
        ShowPick();
    }

    /// <summary>Fills a run of the title. The placeholders of a snippet show in the accent color (DESIGN.md §8.5): they and what
    /// follows them become runs of their own.</summary>
    void SetText(Run run, string text, bool snippet)
    {
        var isFirst = true;
        foreach (var (piece, isPlaceholder) in snippet ? ClipWords.Pieces(text) : [(text, false)])
        {
            if (isFirst && !isPlaceholder) run.Text = piece;
            else
            {
                var next = new Run { Text = piece };
                if (isPlaceholder) next.Foreground = SnippetTagText.Foreground;
                else if (ReferenceEquals(run, TitleExtra)) next.Foreground = TitleExtra.Foreground;
                Title.Inlines.Add(next);
            }
            isFirst = false;
        }
    }

    public void ShowPick()
    {
        if (Item is not { } item) return;
        var history = AppHost.Current.History;
        _picking = history is { Picking: true };
        var turn = history?.PickNumber(item) ?? 0;
        PickMark.Visibility = _picking && Model.CanSelect(item) ? Visibility.Visible : Visibility.Collapsed;
        PickMark.Show(turn);
        Shortcut.Text = ClipWords.Keys(item);
        if (_picking) HoverActions.Visibility = Visibility.Collapsed;
        Shortcut.Visibility = _picking || HoverActions.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(this, (turn > 0 ? $"✓ {turn}, " : "") + ClipWords.Name(item, NamesFolder));
    }

    public void ShowCopied(bool on) => CopiedMark.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    public void Glow() => Controls.Motion.Flash(GlowMark);

    async Task LoadThumbnail(ClipItem item, int width)
    {
        var img = await Thumbnails.GetAsync(item.Clip.Id, width);
        if (Item != item || img is null) return;
        Thumb.Source = img;
        ThumbTile.Visibility = Visibility.Visible;
        GlyphTile.Visibility = Visibility.Collapsed;
    }

    void Root_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_picking) return;
        HoverActions.Visibility = Visibility.Visible;
        Shortcut.Visibility = Visibility.Collapsed;
    }

    void Root_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        HoverActions.Visibility = Visibility.Collapsed;
        Shortcut.Visibility = _picking ? Visibility.Collapsed : Visibility.Visible;
    }
}
