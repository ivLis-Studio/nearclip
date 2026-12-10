using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>One history row (DESIGN.md §4.4): leading glyph / thumbnail / swatch, two-line title, source · time caption,
/// pin indicator, Ctrl+N hint or hover actions. Sensitive text is masked until shown and counts down to its deletion;
/// snippets carry a tag (DESIGN.md §7.1).</summary>
public sealed partial class ClipRowView : UserControl
{
    public static readonly DependencyProperty ItemProperty =
        DependencyProperty.Register(nameof(Item), typeof(ClipItem), typeof(ClipRowView), new PropertyMetadata(null, (d, _) => ((ClipRowView)d).Bind()));

    /// <summary>Pixel sizes read from blob headers for clips received without w/h.</summary>
    static readonly Dictionary<string, (int W, int H)?> s_sizes = new();

    Microsoft.UI.Dispatching.DispatcherQueueTimer? _countdown;
    ClipItem? _countdownItem;
    long _countdownExpires;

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
        GlyphTile.Style = Controls.Themed.Style("TileSubtle");
        Glyph.Style = Controls.Themed.Style("IconSecondary");
        Countdown.Visibility = Visibility.Collapsed;
        _countdown?.Stop();
        var masked = item.IsSensitive && !Model.IsRevealed(item);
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
                var size = (c.W ?? 0) > 0 && (c.H ?? 0) > 0 ? (c.W!.Value, c.H!.Value) : PixelSize(sc.Id);
                var dims = size is { } s ? $" · {s.W}×{s.H}" : "";
                TitleMain.Text = Loc.S("Kind_Image");
                TitleExtra.Text = dims + " · " + Format.Bytes(c.Size ?? 0);
                accessible = Loc.S("Kind_Image");
                _ = LoadThumbnail(item);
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
                TitleExtra.Text = path;
                Title.MaxLines = 1;
                accessible = u.Host + path;
                break;
            }
            case ClipKind.Color:
            {
                GlyphTile.Visibility = Visibility.Collapsed;
                Swatch.Visibility = Visibility.Visible;
                Swatch.Background = Format.ColorFromHex(item.Text) is { } col ? new SolidColorBrush(col) : null;
                TitleMain.Text = item.Text.Trim().ToUpperInvariant();
                Title.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                accessible = item.Text.Trim();
                break;
            }
            default:
            {
                Glyph.Glyph = "\uE8E4";
                var preview = Format.Preview(item.Text);
                TitleMain.Text = preview.Length == 0 ? " " : Loc.KeepAllWords(preview);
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
        if (masked || (item.Kind != ClipKind.Link && item.Kind != ClipKind.Text)) Title.MaxLines = 1;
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
        AutomationProperties.SetName(this, Loc.F("Row_Accessible", accessible, source, when));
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
        if (statuses.Count > 0) AutomationProperties.SetName(this, AutomationProperties.GetName(this) + " · " + string.Join(" · ", statuses));
        ContextFlyout = BuildMenu(item);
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

    MenuFlyout BuildMenu(ClipItem item)
    {
        var menu = new MenuFlyout();
        var copy = new MenuFlyoutItem { Text = Loc.S("Copy"), Icon = new FontIcon { Glyph = "\uE8C8" } };
        copy.Click += (_, _) => AppHost.Current.Flyout?.CopyItem(item);
        menu.Items.Add(copy);
        if (item.IsSensitive)
        {
            var revealed = Model.IsRevealed(item);
            var reveal = new MenuFlyoutItem { Text = Loc.S(revealed ? "Hide" : "Show"), Icon = new FontIcon { Glyph = revealed ? "\uED1A" : "\uE890" } };
            reveal.Click += (_, _) => Model.ToggleReveal(item);
            menu.Items.Add(reveal);
        }
        if (item.Kind == ClipKind.Image && !item.Clip.LocalOnly)
        {
            // Recognizes the text on this PC and copies it here only (DESIGN.md §7.1).
            var copyText = new MenuFlyoutItem { Text = Loc.S("CopyText"), Icon = new FontIcon { Glyph = "\uE8D2" } };
            copyText.Click += async (_, _) => await Model.CopyTextAsync(item);
            menu.Items.Add(copyText);
        }
        if (item.IsSnippet)
        {
            var edit = new MenuFlyoutItem { Text = Loc.S("Edit"), Icon = new FontIcon { Glyph = "\uE70F" } };
            edit.Click += (_, _) => AppHost.Current.Flyout?.EditSnippet(item);
            menu.Items.Add(edit);
        }
        if (!item.Clip.Clip.IsCode && !item.Clip.LocalOnly && !Model.Settings.Paused && Model.OtherMembers.Any())
        {
            var send = new MenuFlyoutSubItem { Text = Loc.S("Files_SendToDevice"), Icon = new FontIcon { Glyph = "\uE724" } };
            foreach (var peer in Model.OtherMembers)
            {
                var target = new MenuFlyoutItem { Text = peer.Name };
                target.Click += (_, _) => Model.SendTo(item, peer.Id);
                send.Items.Add(target);
            }
            menu.Items.Add(send);
        }
        foreach (var (peer, sent) in item.Receipts)
        {
            if (!Model.CanRetryClip(sent, peer)) continue;
            var retry = new MenuFlyoutItem { Text = Loc.F("Clip_RetryTo", Model.DeviceNameOf(peer)) };
            retry.Click += (_, _) => Model.RetryClip(sent);
            menu.Items.Add(retry);
        }
        if (item.Link is { } link)
        {
            var open = new MenuFlyoutItem { Text = Loc.S("OpenLink"), Icon = new FontIcon { Glyph = "\uE8A7" } };
            open.Click += (_, _) => AppHost.Current.OpenUrl(link);
            menu.Items.Add(open);
        }
        if (item.CanPin || item.Pinned)
        {
            var pin = new MenuFlyoutItem { Text = Loc.S(item.Pinned ? "Unpin" : "Pin"), Icon = new FontIcon { Glyph = item.Pinned ? "\uE77A" : "\uE718" } };
            pin.KeyboardAcceleratorTextOverride = "Ctrl+P";
            pin.Click += (_, _) => Model.TogglePin(item);
            menu.Items.Add(pin);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        var delete = new MenuFlyoutItem { Text = Loc.S("DeleteEverywhere"), Icon = new FontIcon { Glyph = "\uE74D" } };
        delete.KeyboardAcceleratorTextOverride = "Delete";
        delete.Click += (_, _) => Model.Delete(item);
        menu.Items.Add(delete);
        return menu;
    }

    void Root_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        HoverActions.Visibility = Visibility.Visible;
        Shortcut.Visibility = Visibility.Collapsed;
    }

    void Root_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        HoverActions.Visibility = Visibility.Collapsed;
        Shortcut.Visibility = Visibility.Visible;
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
