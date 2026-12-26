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
using Windows.Foundation;

namespace Nearclip.App.Views;

/// <summary>An item in the row along the bottom of the screen (DESIGN.md §10.4): where it is from, what it is, and at the bottom its folder, its keywords and its
/// number. It is as wide as its height asks for. A card of one line is a <see cref="ClipRowView"/>.</summary>
public sealed partial class ClipCardView : UserControl, IClipView
{
    public static readonly DependencyProperty ItemProperty =
        DependencyProperty.Register(nameof(Item), typeof(ClipItem), typeof(ClipCardView), new PropertyMetadata(null, (d, _) => ((ClipCardView)d).Bind()));

    /// <summary>More of a text than this would not be seen.</summary>
    const int MostWords = 900, MostCode = 1500;

    readonly CountdownText _countdown;
    readonly double _growth = WindowHelper.Growth;
    /// <summary>How high the row is, as it told its cards last.</summary>
    static double s_height = 240;
    /// <summary>The width of the picture of a page by its height. Null: there is none, or a logo.</summary>
    double? _ratio;
    bool _picking;

    public ClipCardView()
    {
        InitializeComponent();
        SnippetTagText.Text = Loc.S("Snippet_Tag");
        (Marks.Folder, Marks.KeywordPill, Marks.Keywords) = (FolderPill, KeywordPill, Keywords);
        (Caption.App, Caption.Main) = (AppPart, TimeText);
        _countdown = new CountdownText(this, Countdown);
        HistoryWindow.LetDrag(this);
    }

    public ClipItem? Item { get => (ClipItem?)GetValue(ItemProperty); set => SetValue(ItemProperty, value); }

    static AppModel Model => AppHost.Current.Model;

    /// <param name="growth">How much larger it is because of the size of text in Windows.</param>
    internal static double WidthFor(double height, double growth) => Math.Clamp(height * 0.94, 214 * growth, 330 * growth);

    /// <summary>As high as the row. To scroll to a card that is not there yet, a list makes it and asks how large it is when there is room without an end. An answer without an end
    /// makes the layout fail, and the app is gone.</summary>
    internal static double HeightIn(double room) => double.IsFinite(room) ? s_height = Math.Max(0, room) : s_height;

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = HeightIn(availableSize.Height);
        var size = new Size(WidthFor(height, _growth), height);
        base.MeasureOverride(size);
        return size;
    }

    static void Show(UIElement element, bool shows) => element.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;

    void Bind()
    {
        if (Item is not { } item) return;
        var masked = Model.IsMasked(item);
        UIElement shown = item.Kind switch
        {
            _ when masked => MaskedPane,
            ClipKind.Image => PicturePane,
            ClipKind.Link => LinkPane,
            ClipKind.Color => ColorPane,
            _ => item.LooksLikeCode ? CodePane : WordsPane,
        };
        foreach (var pane in new UIElement[] { MaskedPane, PicturePane, LinkPane, ColorPane, CodePane, WordsPane }) Show(pane, pane == shown);
        if (masked) MaskedText.Text = Format.SensitiveTitle(item.Clip.Clip);
        else if (item.Kind == ClipKind.Image) ShowPicture(item);
        else if (item.Kind == ClipKind.Link) ShowLink(item);
        else if (item.Kind == ClipKind.Color) ShowColor(item);
        else if (item.LooksLikeCode) Code.Text = Beginning(item.Text, MostCode);
        else ShowWords(item);
        Show(GlowMark, false);
        _countdown.Show(item.IsSensitive ? item.Clip.ExpiresAt : null);
        ShowMarks(item, isOnPicture: !masked && item.Kind is ClipKind.Image or ClipKind.Color);
        HoverActions.Show(item);
        _ = ShowAppIconAsync(item);
        ShowDevices();
    }

    static string Beginning(string text, int most) => text.Length <= most ? text : text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)];

    /// <summary>The shorter a text, the larger it is: a number can be read at a glance.</summary>
    void ShowWords(ClipItem item)
    {
        var start = item.Text.AsSpan().IndexOfAnyExcept(" \t\r\n");
        var text = Beginning(start > 0 ? item.Text[start..Math.Min(item.Text.Length, start + MostWords + 1)] : item.Text, MostWords);
        var isShort = text.Length <= 16 && !text.AsSpan().ContainsAny('\r', '\n');
        (Words.FontSize, Words.FontWeight) = item.Clip.Clip.IsCode ? (28, FontWeights.SemiBold) : isShort ? (22, FontWeights.Medium) :
            (text.Length <= 60 ? 15.5 : 13.5, FontWeights.Normal);
        Words.Inlines.Clear();
        foreach (var (piece, isPlaceholder) in item.IsSnippet ? ClipWords.Pieces(text) : [(Loc.KeepAllWords(text), false)])
        {
            var run = new Run { Text = piece };
            if (isPlaceholder) run.Foreground = SnippetTagText.Foreground;
            Words.Inlines.Add(run);
        }
    }

    /// <summary>The picture of the page and its title, with the address below (DESIGN.md §10.3).</summary>
    void ShowLink(ClipItem item)
    {
        var picture = Thumbnails.OfLink(item.Clip);
        var address = ClipWords.Address(item.Link!);
        LinkTitle.Text = Loc.KeepAllWords(item.Title ?? address);
        // The folder and the keywords stand in place of the address.
        LinkAddress.Text = item.Title is null || item.Pinned ? " " : address;
        _ratio = picture is { IsWide: true } wide ? Math.Clamp((double)wide.W / wide.H, 1.7, 2.2) : null;
        FitLinkPicture();
        Show(LinkSign, true);
        Show(LinkTile, false);
        if (picture is null) return;
        // A logo stays whole, on white, for which most are drawn.
        LinkTile.Background = _ratio is null ? new SolidColorBrush(Microsoft.UI.Colors.White) : null;
        LinkPicture.Stretch = _ratio is null ? Stretch.Uniform : Stretch.UniformToFill;
        LinkPicture.MaxWidth = LinkPicture.MaxHeight = _ratio is null ? 72 : double.PositiveInfinity;
        LinkPicture.Margin = new Thickness(_ratio is null ? 10 : 0);
        _ = LoadAsync();

        async Task LoadAsync()
        {
            if (await Thumbnails.GetAsync(item.Id, 400) is not { } bitmap || Item != item) return;
            LinkPicture.Source = bitmap;
            Show(LinkTile, true);
            Show(LinkSign, false);
        }
    }

    /// <summary>As high as it takes to show all of the picture.</summary>
    void FitLinkPicture() => PictureRow.MaxHeight = _ratio is { } ratio && Root.ActualWidth > 0 ? Root.ActualWidth / ratio : double.PositiveInfinity;

    void Root_SizeChanged(object sender, SizeChangedEventArgs e) => FitLinkPicture();

    void ShowPicture(ClipItem item)
    {
        Picture.Source = null;
        Show(FoundBar, item.Found is not null);
        if (item.Found is { } found) FoundText.Text = Loc.F("FoundInImage", Loc.KeepAllWords(found));
        _ = LoadAsync();

        async Task LoadAsync()
        {
            // It fills the card, so one that is much wider than high shows larger than its width.
            var width = SizeOf(item) is var (w, h) ? (int)Math.Min(w, Math.Clamp(400.0 * w / h, 360, 1200)) : 360;
            if (await Thumbnails.GetAsync(item.Id, width) is { } bitmap && Item == item) Picture.Source = bitmap;
        }
    }

    /// <summary>Not every device says how large its pictures are.</summary>
    static (int W, int H)? SizeOf(ClipItem item) => item.Clip.Clip is { W: > 0 and var w, H: > 0 and var h } ? (w, h) : Thumbnails.SizeOf(item.Id);

    void ShowColor(ClipItem item)
    {
        var color = item.Color!;
        ColorPane.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B));
        // What can be read on it, also when the card shows through.
        var card = ActualTheme == ElementTheme.Dark ? 0x2C : 0xFF;
        var light = (299 * color.R + 587 * color.G + 114 * color.B) / 1000 * color.A / 255 + card * (255 - color.A) / 255;
        ColorTitle.Foreground = ColorValues.Foreground = new SolidColorBrush(light < 150 ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black);
        ColorTitle.Text = Format.ColorTitle(item);
        ColorValues.Text = ColorTitle.Text.StartsWith('#') ? color.Rgb : color.Hex;
    }

    /// <summary>The folder or a pin, the keywords, or the size of a picture.</summary>
    void ShowMarks(ClipItem item, bool isOnPicture)
    {
        foreach (var pill in new[] { FolderPill, SnippetTag, KeywordPill, SizePill, ShortcutPill }) pill.Style = Themed.Style(isOnPicture ? "PillOnPicture" : "Pill");
        bool hasFolder = item.Folder.Length > 0, hasKeywords = item.Keywords.Length > 0;
        Show(FolderPill, hasFolder || (item.Pinned && !hasKeywords));
        FolderGlyph.Glyph = hasFolder ? "\uE8D5" : "\uE840";
        FolderText.Text = item.Folder;
        Show(FolderText, hasFolder);
        Show(SnippetTag, item.IsSnippet && !hasKeywords);
        Keywords.Show(item.Keywords, item.Search);
        Show(KeywordPill, hasKeywords);
        Show(SizePill, item.Kind == ClipKind.Image && !item.Pinned && !hasKeywords);
        SizeText.Text = (SizeOf(item) is var (w, h) && item.Kind == ClipKind.Image ? $"{w}×{h} · " : "") + Format.Bytes(item.Clip.Clip.Size ?? 0);
    }

    async Task ShowAppIconAsync(ClipItem item)
    {
        AppIcon.Source = null;
        if (item.Clip.Clip.App is { Length: > 0 } app && await AppIcons.OfAsync(app) is { } icon && Item == item) AppIcon.Source = icon;
    }

    public void ShowDevices()
    {
        if (Item is not { } item) return;
        var sc = item.Clip;
        SourceGlyph.Glyph = Model.SourceGlyph(sc);
        SourceText.Text = Model.SourceName(sc);
        AppText.Text = sc.Clip.App ?? "";
        Show(AppPart, AppText.Text.Length > 0);
        TimeText.Text = sc.LocalOnly ? Loc.S("TooLarge") : Format.Relative(sc.OrderingTs);
        TimeText.Style = Themed.Style(sc.LocalOnly ? "TextWarning" : "TextSecondary");
        ReceiptLabels.Children.Clear();
        foreach (var (status, isRefused) in ClipWords.Receipts(item))
        {
            ReceiptLabels.Children.Add(new TextBlock
            {
                Text = status, FontSize = 11, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, Style = Themed.Style(isRefused ? "TextWarning" : "TextSecondary"),
            });
        }
        ShowPick();
    }

    public void ShowPick()
    {
        if (Item is not { } item) return;
        var history = AppHost.Current.History;
        _picking = history is { Picking: true };
        var turn = history?.PickNumber(item) ?? 0;
        Show(PickMark, _picking && Model.CanSelect(item));
        PickMark.Show(turn);
        if (_picking) ShowActions(false);
        Shortcut.Text = ClipWords.Keys(item);
        Show(ShortcutPill, !_picking && Shortcut.Text.Length > 0);
        AutomationProperties.SetName(this, (turn > 0 ? $"✓ {turn}, " : "") + ClipWords.Name(item, withFolder: true));
    }

    public void ShowCopied(bool on) => Show(CopiedMark, on);

    public void Glow() => Motion.Flash(GlowMark);

    /// <summary>The buttons, in place of the icon of the app.</summary>
    void ShowActions(bool on)
    {
        Show(HoverActions, on);
        Show(AppIcon, !on);
    }

    void Root_PointerEntered(object sender, PointerRoutedEventArgs e) => ShowActions(!_picking);

    void Root_PointerExited(object sender, PointerRoutedEventArgs e) => ShowActions(false);
}
