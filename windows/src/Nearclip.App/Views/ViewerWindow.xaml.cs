using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;

namespace Nearclip.App.Views;

/// <summary>One item of the history, large (DESIGN.md §9.3): text that can be selected, links with their title, pictures to zoom into. The
/// history stays open beside it. Space or Esc closes it, the arrow keys go through the items, Enter copies.</summary>
public sealed partial class ViewerWindow : Window
{
    const double LogicalWidth = 720, LogicalHeight = 560;
    /// <summary>A text box needs too long for more. The number of characters below tells that there is more, and Copy takes all of it.</summary>
    const int LongestText = 200_000;
    /// <summary>1 is a pixel of the picture on a pixel of the screen.</summary>
    const double LargestZoom = 8, ZoomStep = 1.25;

    static AppHost Host => AppHost.Current;
    static AppModel Model => AppHost.Current.Model;

    /// <summary>The items around it, by the ids of their clips.</summary>
    IReadOnlyList<string> _ids = [];
    ClipItem? _item;
    string? _code;
    bool _masked, _active, _closing, _copying;

    public ViewerWindow()
    {
        InitializeComponent();
        Title = Loc.Raw("ViewLarge") + " — Nearclip";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        WindowHelper.SetIcon(this);
        AutomationProperties.SetName(Bar, Loc.Raw("ViewLarge"));
        QrCopyButton.SetWrappingText(Loc.S("QrCopy"));
        ImagePane.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(ImagePane_PointerPressed), handledEventsToo: true);
        ImagePane.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(ImagePane_PointerMoved), handledEventsToo: true);
        ImagePane.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => _grab = null), handledEventsToo: true);
        ImagePane.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => _grab = null), handledEventsToo: true);
        Model.Changed += OnModelChanged;
        Activated += (_, e) => OnActivated(e.WindowActivationState != WindowActivationState.Deactivated);
        Closed += (_, _) =>
        {
            _closing = true;
            Model.Changed -= OnModelChanged;
            Model.HistoryHidden(this);
            Host.Flyout?.ViewedItem(_item?.Id ?? "", closed: true);
        };
    }

    // ------------------------------------------------------------------ the window

    internal void Show(ClipItem item, IReadOnlyList<string> ids)
    {
        _ids = ids;
        var opens = !AppWindow.IsVisible;
        if (opens) Place();
        Show(item);
        HistoryMoved();
        WindowHelper.BringToFront(this);
    }

    /// <summary>Beside the history if there is room, else over it.</summary>
    void Place()
    {
        var beside = Host.Flyout is { IsOpen: true } flyout ? flyout : null;
        var area = beside is null ? WindowHelper.WorkAreaAtCursor() : WindowHelper.WorkAreaFor(beside);
        WindowHelper.MoveToScreen(this, area);
        var scale = WindowHelper.Scale(this);
        int w = Math.Min((int)(LogicalWidth * WindowHelper.Growth * scale), area.Width * 9 / 10);
        int h = Math.Min((int)(LogicalHeight * WindowHelper.Growth * scale), area.Height * 9 / 10);
        int x = area.Left + (area.Width - w) / 2, y = area.Top + (area.Height - h) / 2;
        if (beside?.AppWindow is { } history)
        {
            var gap = (int)(12 * scale);
            var right = history.Position.X + history.Size.Width + gap;
            var left = history.Position.X - gap - w;
            if (left >= area.Left) x = left;
            else if (right + w <= area.Right) x = right;
            y = Math.Clamp(history.Position.Y + (history.Size.Height - h) / 2, area.Top, area.Bottom - h);
        }
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
    }

    /// <summary>The history is always on top. As long as it is open this window has to be as well.</summary>
    internal void HistoryMoved()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = Host.Flyout is { IsOpen: true };
    }

    /// <summary>For App lock it counts as the history while the user is looking at it.</summary>
    void OnActivated(bool active)
    {
        if (_closing || active == _active) return;
        _active = active;
        if (active && Model.IsLocked) Dismiss();
        else if (active) Model.HistoryShown(this);
        else
        {
            Model.HistoryHidden(this);
            // To another app: the history closes like always.
            DispatcherQueue.TryEnqueue(() => { if (Host.Flyout is { IsOpen: true } history) history.HideUnlessViewing(); });
        }
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        DispatcherQueue.TryEnqueue(Close);
    }

    void OnModelChanged(ModelChange change)
    {
        if (_closing || _item is null) return;
        if (Model.IsLocked)
        {
            Dismiss();
            return;
        }
        if (change.HasFlag(ModelChange.History))
        {
            // It may be gone, or have a title now.
            if (Model.Items.Find(i => i.Ids.Contains(_item.Id)) is { } item) Show(item);
            else if (!Go(1) && !Go(-1)) Dismiss();
        }
        else if (change.HasFlag(ModelChange.ImageText)) ShowActions();
    }

    /// <summary>To the next item that is still there. False: there is none.</summary>
    bool Go(int step)
    {
        for (var i = _ids.ToList().FindIndex(_item!.Ids.Contains) + step; i >= 0 && i < _ids.Count; i += step)
            if (Model.Items.Find(item => item.Ids.Contains(_ids[i])) is { } next)
            {
                Show(next);
                Host.Flyout?.ViewedItem(next.Id, closed: false);
                Narration.Say(InfoText, CaptionText.Text);
                return true;
            }
        return false;
    }

    // ------------------------------------------------------------------ content

    /// <summary>Whether this is still the item to show. A change of the history makes a new object of it.</summary>
    bool Shows(ClipItem item) => !_closing && _item?.Ids.Contains(item.Id) == true;

    void Show(ClipItem item)
    {
        var clip = item.Clip.Clip;
        var masked = Model.IsMasked(item);
        var image = item.Kind == ClipKind.Image;
        // Something else in the history changed: the selection, the zoom and the focus stay as they are.
        var same = _item is not null && item.Ids.Contains(_item.Id) && masked == _masked;
        (_item, _masked) = (item, masked);
        SourceGlyph.Glyph = Model.SourceGlyph(item.Clip);
        CaptionText.Text = Model.SourceName(item.Clip) + (clip.App is { Length: > 0 } app ? " · " + app : "") + " · " + Format.FullTime(item.Clip.OrderingTs);
        Show(MaskedPane, masked);
        Show(ImagePane, image);
        Show(TextPane, !image && !masked);
        if (masked) MaskedText.Text = Format.SensitiveTitle(clip);
        Show(PageTitle, item.Title is not null);
        PageTitle.Text = item.Title ?? "";
        Show(Swatch, item.Color is not null);
        if (item.Color is { } color) Swatch.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(color.A, color.R, color.G, color.B));
        ShowActions();
        if (same) return;
        var text = image || masked ? "" : item.Text;
        TextView.Text = text.Length <= LongestText ? text : text[..(char.IsHighSurrogate(text[LongestText - 1]) ? LongestText - 1 : LongestText)] + "…";
        TextView.FontFamily = new FontFamily(item.LooksLikeCode || item.Color is not null ? "Cascadia Mono, Consolas" : "Segoe UI Variable Text, Segoe UI");
        InfoText.Text = "";
        DropPicture();
        if (image) _ = LoadPictureAsync(item);
        else if (!masked) _ = CountAsync(item, text);
        FocusContent();

        static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    void FocusContent()
    {
        Control focus = MaskedPane.Visibility == Visibility.Visible ? ShowButton : ImagePane.Visibility == Visibility.Visible ? ImagePane : TextView;
        // The keys work wherever the focus is, so the picture has no frame around it until Tab comes by.
        focus.Focus(focus == ImagePane ? FocusState.Pointer : FocusState.Programmatic);
    }

    /// <summary>The buttons for this item: a picture can be zoomed, and it can hold text and a QR code (DESIGN.md §9.8).</summary>
    void ShowActions()
    {
        if (_item is not { } item) return;
        var image = item.Kind == ClipKind.Image;
        _code = image ? Model.QrCodes.ContentOf(item.Clip) : null;
        var page = _code is not null && GroupRules.IsLink(_code) ? Format.Link(_code) : null;
        foreach (var control in new FrameworkElement[] { ZoomOutButton, ZoomFitButton, ZoomInButton, ZoomSeparator, CopyTextButton })
            control.Visibility = image ? Visibility.Visible : Visibility.Collapsed;
        CodeBar.Visibility = _code is null ? Visibility.Collapsed : Visibility.Visible;
        QrOpenButton.Visibility = page is null ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumnSpan(QrCopyButton, page is null ? 2 : 1);
        if (page is not null) QrOpenButton.SetWrappingText(Loc.F("QrOpen", page.Host));
    }

    /// <summary>"Characters: 120 · Lines: 3", with characters as people count them.</summary>
    async Task CountAsync(ClipItem item, string text)
    {
        var (characters, lines) = await Task.Run(() =>
        {
            var body = text.Replace("\r\n", "\n").Replace('\r', '\n');
            return (new StringInfo(body).LengthInTextElements, body.TrimEnd('\n').Count(c => c == '\n') + 1);
        });
        if (Shows(item)) InfoText.Text = Loc.F("ViewTextInfo", characters.ToString("N0", CultureInfo.CurrentUICulture), lines.ToString("N0", CultureInfo.CurrentUICulture));
    }

    // ------------------------------------------------------------------ pictures

    /// <summary>The picture of the item, its size in pixels, and how it fits: 1 when it is shown in its own size.</summary>
    (byte[] Data, int W, int H)? _picture;
    double _fit = 1;
    /// <summary>The width in pixels the shown bitmap was made for.</summary>
    int _drawn;
    SoftwareBitmapSource? _bitmap;
    Windows.Foundation.Point? _grab;
    Windows.Foundation.Point _grabbedAt;

    double Pixel => 1 / (Root.XamlRoot?.RasterizationScale ?? WindowHelper.Scale(this));

    void DropPicture()
    {
        _picture = null;
        Picture.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
    }

    async Task LoadPictureAsync(ClipItem item)
    {
        try
        {
            var data = await Task.Run(() => Model.Node.ReadBlob(item.Clip.Id));
            if (data is null || !Shows(item)) return;
            var (w, h) = await ImageCodec.SizeAsync(data);
            if (!Shows(item)) return;
            _picture = (data, w, h);
            _drawn = 0;
            AutomationProperties.SetName(ImagePane, Loc.F("Toast_ImageSize", w, h));
            Fit();
        }
        catch (Exception e)
        {
            Log.Write("large view: " + e.Message);
            if (Shows(item)) InfoText.Text = Format.Bytes(item.Clip.Clip.Size ?? 0);
        }
    }

    /// <summary>The whole picture, but never larger than it is.</summary>
    void Fit()
    {
        if (_picture is not { } picture || ImagePane.ActualWidth <= 0) return;
        double w = picture.W * Pixel, h = picture.H * Pixel;
        _fit = Math.Min(1, Math.Min(ImagePane.ActualWidth / w, ImagePane.ActualHeight / h));
        (Picture.Width, Picture.Height) = (w * _fit, h * _fit);
        ImagePane.MinZoomFactor = 1;
        ImagePane.MaxZoomFactor = (float)(LargestZoom / _fit);
        ImagePane.ChangeView(0, 0, 1, disableAnimation: true);
        ShowZoom();
        _ = DrawAsync();
    }

    /// <summary>Drawn in the size it is shown in, and once more in its full size when the user zooms in.</summary>
    async Task DrawAsync()
    {
        if (_picture is not { } picture) return;
        var full = ImagePane.ZoomFactor > 1.01;
        var width = full ? picture.W : (int)Math.Ceiling(picture.W * _fit);
        if (width <= _drawn) return;
        _drawn = width;
        try
        {
            var drawn = await ImageCodec.DrawAsync(picture.Data, width);
            if (_picture?.Data != picture.Data || _drawn != width)
            {
                drawn.Dispose();
                return;
            }
            Picture.Source = drawn;
            _bitmap?.Dispose();
            _bitmap = drawn;
        }
        catch (Exception e) { Log.Write("large view: " + e.Message); }
    }

    void ShowZoom()
    {
        if (_picture is not { } picture || _item is not { } item) return;
        var zoom = (_fit * ImagePane.ZoomFactor).ToString("P0", CultureInfo.CurrentUICulture);
        InfoText.Text = $"{picture.W} × {picture.H} · {Format.Bytes(item.Clip.Clip.Size ?? picture.Data.Length)} · {zoom}";
        ZoomInButton.IsEnabled = ImagePane.ZoomFactor < ImagePane.MaxZoomFactor * 0.999;
        ZoomOutButton.IsEnabled = ZoomFitButton.IsEnabled = ImagePane.ZoomFactor > 1.001;
    }

    /// <param name="factor">1: it fits.</param>
    /// <param name="around">The point that stays where it is; null: the middle.</param>
    void Zoom(double factor, Windows.Foundation.Point? around = null)
    {
        if (_picture is null) return;
        factor = Math.Clamp(factor, 1, ImagePane.MaxZoomFactor);
        var at = around ?? new Windows.Foundation.Point(ImagePane.ViewportWidth / 2, ImagePane.ViewportHeight / 2);
        // Until it fills the window the picture stands in its middle.
        double left = Math.Max(0, (ImagePane.ViewportWidth - Picture.Width * ImagePane.ZoomFactor) / 2);
        double top = Math.Max(0, (ImagePane.ViewportHeight - Picture.Height * ImagePane.ZoomFactor) / 2);
        double x = (ImagePane.HorizontalOffset + at.X - left) / ImagePane.ZoomFactor, y = (ImagePane.VerticalOffset + at.Y - top) / ImagePane.ZoomFactor;
        ImagePane.ChangeView(Math.Max(0, x * factor - at.X), Math.Max(0, y * factor - at.Y), (float)factor);
    }

    void ImagePane_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        ShowZoom();
        if (!e.IsIntermediate) _ = DrawAsync();
    }

    void ImagePane_SizeChanged(object sender, SizeChangedEventArgs e) => Fit();

    /// <summary>Between the whole picture and its own size.</summary>
    void ImagePane_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e) =>
        Zoom(ImagePane.ZoomFactor > 1.01 ? 1 : 1 / _fit, e.GetPosition(ImagePane));

    /// <summary>The mouse moves the picture like a finger does.</summary>
    void ImagePane_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(ImagePane);
        // Not on a scroll bar.
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse || !point.Properties.IsLeftButtonPressed || ImagePane.ZoomFactor <= 1 ||
            point.Position.X > ImagePane.ActualWidth - 16 || point.Position.Y > ImagePane.ActualHeight - 16) return;
        ImagePane.CapturePointer(e.Pointer);
        _grab = point.Position;
        _grabbedAt = new Windows.Foundation.Point(ImagePane.HorizontalOffset, ImagePane.VerticalOffset);
    }

    void ImagePane_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_grab is not { } grab) return;
        var to = e.GetCurrentPoint(ImagePane).Position;
        ImagePane.ChangeView(_grabbedAt.X + grab.X - to.X, _grabbedAt.Y + grab.Y - to.Y, null, disableAnimation: true);
    }

    void ZoomOut_Click(object sender, RoutedEventArgs e) => Zoom(ImagePane.ZoomFactor / ZoomStep);

    void ZoomFit_Click(object sender, RoutedEventArgs e) => Zoom(1);

    void ZoomIn_Click(object sender, RoutedEventArgs e) => Zoom(ImagePane.ZoomFactor * ZoomStep);

    // ------------------------------------------------------------------ actions

    void Show_Click(object sender, RoutedEventArgs e)
    {
        if (_item is { } item && Model.IsMasked(item)) Model.ToggleReveal(item);
    }

    void Copy_Click(object sender, RoutedEventArgs e) => Copy();

    /// <summary>Like choosing the item in the history, which closes with it.</summary>
    async void Copy()
    {
        if (_item is not { } item || _copying) return;
        _copying = true;
        if (Host.Flyout is { IsOpen: true } history) history.CopyItem(item);
        else
        {
            await Model.CopyAsync(item);
            CopyButton.Label = Loc.S("Copied");
            Narration.Say(CopyButton, Loc.S("Copied"));
            await Task.Delay(400);
        }
        Dismiss();
    }

    void CopyText_Click(object sender, RoutedEventArgs e)
    {
        if (_item is { } item) _ = SayResultAsync(Model.CopyTextAsync(item));
    }

    void QrCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_code is { } code) _ = SayResultAsync(Model.CopyQrCodeAsync(code));
    }

    /// <summary>The history shows what became of it. It may be closed, so this window does as well.</summary>
    async Task SayResultAsync(Task action)
    {
        if (_item is not { } item) return;
        await action;
        if (!Shows(item) || Model.Notice is not { } notice) return;
        InfoText.Text = notice.Text;
        Narration.Say(InfoText, notice.Text);
        await Task.Delay(TimeSpan.FromSeconds(3.5));
        if (Shows(item)) ShowZoom();
    }

    void QrOpen_Click(object sender, RoutedEventArgs e)
    {
        if (_code is { } code && Format.Link(code) is { } page) Host.OpenUrl(page);
    }

    void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        static bool Down(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        var focused = FocusManager.GetFocusedElement(Root.XamlRoot);
        // An open menu has keys of its own, and a button reached with Tab is pressed.
        if (focused is MenuFlyoutItemBase or MenuFlyoutPresenter) return;
        if (e.Key is VirtualKey.Enter or VirtualKey.Space && focused is ButtonBase { FocusState: FocusState.Keyboard }) return;
        bool ctrl = Down(VirtualKey.Control), shift = Down(VirtualKey.Shift), zooms = ImagePane.Visibility == Visibility.Visible;
        switch (e.Key)
        {
            case VirtualKey.Escape or VirtualKey.Space:
                Dismiss();
                break;
            case VirtualKey.Down when !shift && !ctrl:
                Go(1);
                break;
            case VirtualKey.Up when !shift && !ctrl:
                Go(-1);
                break;
            case VirtualKey.Enter:
            case VirtualKey.C when ctrl && (zooms || TextView.SelectionLength == 0):
                Copy();
                break;
            // Plus and minus are also keys next to the letters.
            case VirtualKey.Add or (VirtualKey)0xBB when ctrl && zooms:
                Zoom(ImagePane.ZoomFactor * ZoomStep);
                break;
            case VirtualKey.Subtract or (VirtualKey)0xBD when ctrl && zooms:
                Zoom(ImagePane.ZoomFactor / ZoomStep);
                break;
            case VirtualKey.Number0 or VirtualKey.NumberPad0 when ctrl && zooms:
                Zoom(1);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
