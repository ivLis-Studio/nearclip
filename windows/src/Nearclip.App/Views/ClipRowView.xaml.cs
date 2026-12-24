using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Model;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>One history row (DESIGN.md §4.4): leading glyph / thumbnail / swatch, two-line title, source · time caption,
/// pin indicator, Ctrl+N hint or hover actions. Sensitive text is masked until shown and counts down to its deletion;
/// snippets carry a tag (DESIGN.md §7.1). An image found by its text shows the line that matches (§8.6), and while items are
/// being selected every row has a check mark (§8.2).</summary>
public sealed partial class ClipRowView : UserControl
{
    public static readonly DependencyProperty ItemProperty =
        DependencyProperty.Register(nameof(Item), typeof(ClipItem), typeof(ClipRowView), new PropertyMetadata(null, (d, _) => ((ClipRowView)d).Bind()));

    /// <summary>Pixel sizes read from blob headers for clips received without w/h.</summary>
    static readonly Dictionary<string, (int W, int H)?> s_sizes = new();

    Microsoft.UI.Dispatching.DispatcherQueueTimer? _countdown;
    ClipItem? _countdownItem;
    long _countdownExpires;
    bool _picking;
    string _name = "";

    public ClipRowView()
    {
        InitializeComponent();
        ToolTipService.SetToolTip(DeleteButton, Loc.S("DeleteEverywhere"));
        AutomationProperties.SetName(DeleteButton, Loc.S("DeleteEverywhere"));
        SnippetTagText.Text = Loc.S("Snippet_Tag");
        Unloaded += (_, _) => _countdown?.Stop();
    }

    public ClipItem? Item { get => (ClipItem?)GetValue(ItemProperty); set => SetValue(ItemProperty, value); }

    static AppModel Model => AppHost.Current.Model;

    void Bind()
    {
        if (Item is not { } item) return;
        var sc = item.Clip;
        var c = sc.Clip;
        GlyphTile.Visibility = Visibility.Visible;
        ThumbTile.Visibility = Visibility.Collapsed;
        Swatch.Visibility = Visibility.Collapsed;
        Title.FontFamily = (FontFamily)Application.Current.Resources["ContentControlThemeFontFamily"];
        Title.FontSize = 13;
        TitleMain.FontWeight = FontWeights.Normal;
        TitleMain.Text = "";
        TitleExtra.Text = "";
        while (Title.Inlines.Count > 2) Title.Inlines.RemoveAt(2);
        GlyphTile.Style = Controls.Themed.Style("TileSubtle");
        Glyph.Style = Controls.Themed.Style("IconSecondary");
        Countdown.Visibility = Visibility.Collapsed;
        _countdown?.Stop();
        var masked = Model.IsMasked(item);
        string accessible;
        switch (masked ? (ClipKind?)null : item.Kind)
        {
            case null:
            {
                // Sensitive text shows what it is, not what it says, until the user shows it.
                Glyph.Glyph = "\uE72E";
                TitleMain.Text = Format.SensitiveTitle(c);
                Title.MaxLines = 1;
                accessible = TitleMain.Text;
                break;
            }
            case ClipKind.Image:
            {
                Glyph.Glyph = "\uE91B";
                _ = LoadThumbnail(item);
                if (item.Found is { } found)
                {
                    TitleMain.Text = accessible = Loc.F("FoundInImage", Loc.KeepAllWords(found));
                    Title.MaxLines = 2;
                    break;
                }
                var size = (c.W ?? 0) > 0 && (c.H ?? 0) > 0 ? (c.W!.Value, c.H!.Value) : PixelSize(sc.Id);
                var dims = size is { } s ? $" · {s.W}×{s.H}" : "";
                TitleMain.Text = Loc.S("Kind_Image");
                TitleExtra.Text = dims + " · " + Format.Bytes(c.Size ?? 0);
                Title.MaxLines = 1;
                accessible = Loc.S("Kind_Image");
                break;
            }
            case ClipKind.Link:
            {
                Glyph.Glyph = "\uE71B";
                GlyphTile.Style = Controls.Themed.Style("TileIris");
                Glyph.Style = Controls.Themed.Style("IconIris");
                var u = item.Link!;
                TitleMain.Text = u.Host;
                TitleMain.FontWeight = FontWeights.SemiBold;
                var path = u.PathAndQuery.Length > 1 ? Uri.UnescapeDataString(u.PathAndQuery) : "";
                SetText(TitleExtra, path, item.IsSnippet);
                Title.MaxLines = 1;
                accessible = u.Host + path;
                break;
            }
            case ClipKind.Color:
            {
                GlyphTile.Visibility = Visibility.Collapsed;
                Swatch.Visibility = Visibility.Visible;
                var color = item.Color!;
                Swatch.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B));
                accessible = item.Text.Trim();
                TitleMain.Text = accessible.StartsWith('#') ? accessible.ToUpperInvariant() : accessible;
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
                accessible = preview;
                break;
            }
        }
        if (item.IsSensitive && sc.ExpiresAt is { } expires)
        {
            Countdown.Text = Format.DeletedIn(expires);
            Countdown.Visibility = Visibility.Visible;
            StartCountdown(item, expires);
        }
        SourceGlyph.Glyph = Model.SourceGlyph(sc);
        var source = Model.SourceName(sc);
        var when = Format.Relative(sc.OrderingTs);
        Caption.Text = sc.LocalOnly ? source + " · " + Loc.S("TooLarge") : source + " · " + when;
        Caption.Style = Controls.Themed.Style(sc.LocalOnly ? "TextWarning" : "TextSecondary");
        PinGlyph.Visibility = item.Pinned ? Visibility.Visible : Visibility.Collapsed;
        SnippetTag.Visibility = item.IsSnippet ? Visibility.Visible : Visibility.Collapsed;
        Shortcut.Text = item.Index is >= 0 and < 9 ? "Ctrl+" + (item.Index + 1) : "";
        PinButtonGlyph.Glyph = item.Pinned ? "\uE77A" : "\uE718";
        var pinLabel = Loc.S(item.Pinned ? "Unpin" : "Pin");
        ToolTipService.SetToolTip(PinButton, pinLabel);
        AutomationProperties.SetName(PinButton, pinLabel);
        // No pin action for codes and sensitive text (PROTOCOL.md §12.4); sensitive items get Show / Hide instead.
        PinButton.Visibility = item.CanPin || item.Pinned ? Visibility.Visible : Visibility.Collapsed;
        RevealButton.Visibility = item.IsSensitive ? Visibility.Visible : Visibility.Collapsed;
        RevealGlyph.Glyph = masked ? "\uE890" : "\uED1A";
        var revealLabel = Loc.S(masked ? "Show" : "Hide");
        ToolTipService.SetToolTip(RevealButton, revealLabel);
        AutomationProperties.SetName(RevealButton, revealLabel);
        _name = Loc.F("Row_Accessible", accessible, source, when);
        ReceiptLabels.Children.Clear();
        var statuses = new List<string>();
        foreach (var (peer, sent) in item.Receipts)
        {
            var status = Model.ReceiptStatus(sent, peer);
            statuses.Add(status);
            ReceiptLabels.Children.Add(new TextBlock
            {
                Text = status, FontSize = 11.5, MaxLines = 2, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                // A refusal (PROTOCOL.md §12.3) stands out.
                Style = Controls.Themed.Style(sent.Refused is not null && sent.Delivered != true ? "TextWarning" : "TextSecondary"),
            });
        }
        if (statuses.Count > 0) _name += " · " + string.Join(" · ", statuses);
        ContextFlyout = ClipMenu.For(item);
        ShowPick();
    }

    /// <summary>Fills a run of the title. The placeholders of a snippet show in the accent color (DESIGN.md §8.5): they and what
    /// follows them become runs of their own.</summary>
    void SetText(Run run, string text, bool snippet)
    {
        var end = 0;
        void AddRest(string rest)
        {
            var next = new Run { Text = rest };
            if (ReferenceEquals(run, TitleExtra)) next.Foreground = TitleExtra.Foreground;
            Title.Inlines.Add(next);
        }
        foreach (var (start, length) in snippet ? TextTools.Placeholders(text) : [])
        {
            if (end == 0) run.Text = text[..start];
            else if (start > end) AddRest(text[end..start]);
            Title.Inlines.Add(new Run { Text = text.Substring(start, length), Foreground = SnippetTagText.Foreground });
            end = start + length;
        }
        if (end == 0) run.Text = text;
        else if (end < text.Length) AddRest(text[end..]);
    }

    /// <summary>While items are being selected, a check mark takes the place of the shortcut number and the buttons.</summary>
    public void ShowPick()
    {
        if (Item is not { } item) return;
        var flyout = AppHost.Current.Flyout;
        _picking = flyout is { Picking: true };
        var picked = _picking && flyout!.IsPicked(item);
        PickMark.Visibility = _picking && Model.CanSelect(item) ? Visibility.Visible : Visibility.Collapsed;
        PickGlyph.Visibility = picked ? Visibility.Visible : Visibility.Collapsed;
        if (_picking) HoverActions.Visibility = Visibility.Collapsed;
        Shortcut.Visibility = _picking || HoverActions.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(this, picked ? "✓ " + _name : _name);
    }

    void StartCountdown(ClipItem item, long expires)
    {
        _countdownItem = item;
        _countdownExpires = expires;
        if (_countdown is null)
        {
            _countdown = DispatcherQueue.CreateTimer();
            _countdown.Interval = TimeSpan.FromSeconds(5);
            _countdown.Tick += (timer, _) =>
            {
                if (Item is { } current && current == _countdownItem) Countdown.Text = Format.DeletedIn(_countdownExpires);
                else timer.Stop();
            };
        }
        _countdown.Start();
    }

    static (int W, int H)? PixelSize(string id)
    {
        if (s_sizes.TryGetValue(id, out var known)) return known;
        var size = Platform.ImageCodec.SizeOfFile(Model.Node.BlobPath(id));
        if (size is null) return null; // blob not here yet: try again on the next bind
        if (s_sizes.Count > 1000) s_sizes.Clear();
        s_sizes[id] = size;
        return size;
    }

    async Task LoadThumbnail(ClipItem item)
    {
        var img = await Thumbnails.GetAsync(item.Clip.Id, Model.Node.BlobPath(item.Clip.Id));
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

    void PinButton_Click(object sender, RoutedEventArgs e)
    {
        if (Item is { } item) Model.TogglePin(item);
    }

    void RevealButton_Click(object sender, RoutedEventArgs e)
    {
        if (Item is { } item) Model.ToggleReveal(item);
    }

    void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (Item is { } item) Model.Delete(item);
    }
}
