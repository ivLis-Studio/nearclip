using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Core;

namespace Nearclip.App.Views;

/// <summary>The Win+V-style history flyout (DESIGN.md §5 Windows): 360 × 520, Mica, above the tray, closes on deactivate.
/// Items can be dragged out; text, pictures and files dropped on it are sent (DESIGN.md §7.1). With App lock on, nothing
/// of the history shows until Windows Hello unlocks it (§7.3). Several items can be selected and copied together (§8.2).</summary>
public sealed partial class FlyoutWindow : Window
{
    public const double LogicalWidth = 360, LogicalHeight = 520;

    readonly CollectionViewSource _cvs = new() { IsSourceGrouped = true };
    HistoryFilter _filter = HistoryFilter.All;
    string _query = "";
    List<ClipItem> _flat = [];
    IntPtr _previousForeground;
    bool _openedByShortcut;
    bool _busy;
    DateTime _shownAt;
    /// <summary>Windows Hello, the snippet editor or a question is up: deactivation does not close the flyout.</summary>
    bool _keepOpen;
    /// <summary>A mouse button went down outside while the flyout was open: maybe a drag towards it.</summary>
    bool _watchingDrag;
    bool _dropped;

    static AppHost Host => AppHost.Current;
    static AppModel Model => AppHost.Current.Model;

    public FlyoutWindow()
    {
        InitializeComponent();
        Title = "Nearclip";
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        WindowHelper.SetIcon(this);
        WindowHelper.SetCorner(this, Native.DWMWCP_ROUND);
        AppWindow.Closing += (_, e) => { e.Cancel = true; Hide(); };
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated || !AppWindow.IsVisible || _keepOpen ||
                DateTime.UtcNow - _shownAt <= TimeSpan.FromMilliseconds(300)) return;
            // A press outside may start dragging something onto the flyout: wait for the button to come up.
            if (MouseButtonDown()) _ = WatchForDropAsync();
            else Hide();
        };
        AutomationProperties.SetName(MoreButton, Loc.S("More"));
        ToolTipService.SetToolTip(MoreButton, Loc.S("More"));
        AutomationProperties.SetName(FooterAdd, Loc.S("AddDevice"));
        ToolTipService.SetToolTip(FooterAdd, Loc.S("AddDevice_Ellipsis"));
        AutomationProperties.SetName(PickDelete, Loc.S("DeleteEverywhere"));
        ToolTipService.SetToolTip(PickDelete, Loc.S("DeleteEverywhere"));
        AutomationProperties.SetName(PickCancel, Loc.S("Cancel"));
        ToolTipService.SetToolTip(PickCancel, Loc.S("Cancel"));
        ResumeButton.SetWrappingText(Loc.S("Resume"));
        AutomationProperties.SetAcceleratorKey(UndoButton, "Ctrl+Z");
        ToolTipService.SetToolTip(UndoButton, "Ctrl+Z");
        foreach (var choice in PauseChoices()) MenuPause.Items.Add(choice);
        foreach (var choice in PauseChoices()) _pauseMenu.Items.Add(choice);
        List.AddHandler(UIElement.TappedEvent, new TappedEventHandler(List_Tapped), handledEventsToo: true);
        List.ContextRequested += List_ContextRequested;
        ElementCompositionPreview.SetIsTranslationEnabled(Root, true);
        Model.Changed += OnModelChanged;
        Refresh();
    }

    public bool IsOpen => AppWindow.IsVisible;

    void Files_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        Host.ShowTransfers();
    }

    void OnModelChanged(ModelChange change)
    {
        if (change == ModelChange.ImageText)
        {
            // One image after the other is being read: the list is only built again when a search finds something else.
            if (_query.Trim().Length > 0 && !_flat.ToHashSet().SetEquals(Model.Filtered(_filter, _query))) Refresh();
            return;
        }
        if (change.HasFlag(ModelChange.History) || change.HasFlag(ModelChange.Members) || change.HasFlag(ModelChange.Online) || change == ModelChange.All) Refresh();
        else UpdateChrome();
        if (change.HasFlag(ModelChange.Settings)) ApplyLock();
    }

    // ------------------------------------------------------------------ show / hide

    /// <summary>Opens above the taskbar next to the tray icon (or toggles it closed).</summary>
    internal void ToggleNearTray(Native.RECT? icon)
    {
        if (AppWindow.IsVisible) { Hide(); return; }
        _openedByShortcut = false;
        _previousForeground = IntPtr.Zero;
        var scale = Native.Dpi(WindowHelper.Hwnd(this)) / 96.0;
        var growth = WindowHelper.Growth;
        int w = (int)(LogicalWidth * growth * scale), h = (int)(LogicalHeight * growth * scale), gap = (int)(12 * scale);
        Native.POINT anchor;
        if (icon is { } r) anchor = new Native.POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
        else Native.GetCursorPos(out anchor);
        var area = Native.MonitorInfoFor(anchor).rcWork;
        w = Math.Min(w, area.Width - 2 * gap);
        h = Math.Min(h, area.Height - 2 * gap);
        var abd = new Native.APPBARDATA { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.APPBARDATA>() };
        Native.SHAppBarMessage(Native.ABM_GETTASKBARPOS, ref abd);
        int x, y;
        switch (abd.uEdge)
        {
            case Native.ABE_TOP:
                x = Math.Clamp(anchor.X - w / 2, area.Left + gap, area.Right - w - gap);
                y = area.Top + gap;
                break;
            case Native.ABE_LEFT:
                x = area.Left + gap;
                y = Math.Clamp(anchor.Y - h / 2, area.Top + gap, area.Bottom - h - gap);
                break;
            case Native.ABE_RIGHT:
                x = area.Right - w - gap;
                y = Math.Clamp(anchor.Y - h / 2, area.Top + gap, area.Bottom - h - gap);
                break;
            default:
                x = Math.Clamp(anchor.X - w / 2, area.Left + gap, area.Right - w - gap);
                y = area.Bottom - h - gap;
                break;
        }
        Present(new RectInt32(x, y, w, h), fromBelow: abd.uEdge != Native.ABE_TOP);
    }

    /// <summary>Opens centered on the active screen (global shortcut), remembering the app to paste into.</summary>
    public void ShowFromShortcut()
    {
        if (AppWindow.IsVisible) { Hide(); return; }
        _openedByShortcut = true;
        _previousForeground = Native.GetForegroundWindow();
        var area = WindowHelper.WorkAreaAtCursor();
        var scale = Native.Dpi(WindowHelper.Hwnd(this)) / 96.0;
        var growth = WindowHelper.Growth;
        var gap = (int)(24 * scale);
        int w = Math.Min((int)(LogicalWidth * growth * scale), area.Width - gap), h = Math.Min((int)(LogicalHeight * growth * scale), area.Height - gap);
        Present(new RectInt32(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h), fromBelow: false);
    }

    void Present(RectInt32 rect, bool fromBelow)
    {
        Search.Text = "";
        _query = "";
        Model.HistoryShown();
        ApplyLock();
        Refresh();
        AppWindow.MoveAndResize(rect);
        _shownAt = DateTime.UtcNow;
        AppWindow.Show();
        Activate();
        Native.SetForegroundWindow(WindowHelper.Hwnd(this));
        Host.HistoryMoved();
        Animate(fromBelow);
        if (Model.IsLocked) UnlockButton.Focus(FocusState.Programmatic);
        else
        {
            Search.Focus(FocusState.Programmatic);
            SelectFirst();
        }
    }

    void Animate(bool fromBelow)
    {
        var visual = ElementCompositionPreview.GetElementVisual(Root);
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            visual.Opacity = 1;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            return;
        }
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f, ease);
        fade.Duration = TimeSpan.FromMilliseconds(180);
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3(0, fromBelow ? 14 : -10, 0));
        slide.InsertKeyFrame(1f, Vector3.Zero, ease);
        slide.Duration = TimeSpan.FromMilliseconds(220);
        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", slide);
    }

    public void Hide()
    {
        if (!AppWindow.IsVisible) return;
        AppWindow.Hide();
        Host.HistoryMoved();
        DropOverlay.Visibility = Visibility.Collapsed;
        EndPicking();
        Model.HistoryHidden();
    }

    // ------------------------------------------------------------------ app lock (DESIGN.md §7.3)

    void ApplyLock()
    {
        var locked = Model.IsLocked;
        LockPanel.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        foreach (var part in new FrameworkElement[] { Search, Filters, Banners, ListArea })
            part.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;
        if (locked) EndPicking();
    }

    async void Unlock_Click(object sender, RoutedEventArgs e) => await UnlockAsync();

    async Task UnlockAsync()
    {
        _keepOpen = true;
        try
        {
            if (!await Model.UnlockAsync(WindowHelper.Hwnd(this))) return;
        }
        finally { _keepOpen = false; }
        ApplyLock();
        Refresh();
        Activate();
        Search.Focus(FocusState.Programmatic);
        SelectFirst();
    }

    // ------------------------------------------------------------------ content

    void Refresh()
    {
        var selectedId = (List.SelectedItem as ClipItem)?.Id;
        var items = Model.Filtered(_filter, _query);
        var groups = new List<ClipGroup>();
        if (_filter != HistoryFilter.Pinned)
        {
            var pinned = items.Where(i => i.Pinned).ToList();
            if (pinned.Count > 0) groups.Add(new ClipGroup(Loc.S("Section_Pinned"), pinned, pinned: true));
            foreach (var day in items.Where(i => !i.Pinned).GroupBy(i => Format.DaySection(i.Clip.OrderingTs)))
                groups.Add(new ClipGroup(day.Key, day));
        }
        else if (items.Count > 0)
        {
            groups.Add(new ClipGroup(Loc.S("Section_Pinned"), items, pinned: true));
        }
        _flat = groups.SelectMany(g => g).ToList();
        for (var i = 0; i < _flat.Count; i++) _flat[i].Index = i;
        _cvs.Source = groups;
        List.ItemsSource = _cvs.View;
        var keep = _flat.FirstOrDefault(i => i.Id == selectedId) ?? _flat.FirstOrDefault();
        if (keep is not null) List.SelectedItem = keep;
        // A new list starts at the top, which would lose the place of someone who is selecting.
        if (keep is not null && Picking) List.ScrollIntoView(keep);

        var filtered = _query.Trim().Length > 0 || _filter != HistoryFilter.All;
        EmptyState.Visibility = _flat.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        List.Visibility = _flat.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyGlyph.Glyph = filtered ? "\uE721" : "\uE77F";
        EmptyTitle.Text = Loc.S(filtered ? "Empty_NoMatches" : "Empty_Title");
        EmptyBody.Text = Loc.S(filtered ? "Empty_TryDifferent" : "Empty_Body");
        EmptyAdd.Visibility = !filtered && !Model.OtherMembers.Any() ? Visibility.Visible : Visibility.Collapsed;
        EmptySnippet.Visibility = _filter == HistoryFilter.Pinned && _query.Trim().Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateChrome();
        UpdatePicks();
    }

    void UpdateChrome()
    {
        var offers = Model.FileTransfers.Count(t => t.Status == "offered");
        FilesMenu.Text = offers == 0 ? Loc.S("Files_Title") : Loc.F("Files_TitleCount", offers);
        var paused = Model.Settings.Paused;
        StatusText.Text = Model.StatusLine;
        StatusDot.Style = Controls.Themed.Style(paused ? "DotWarning" : Model.ConnectedCount > 0 ? "DotOnline" : "DotOffline");
        FooterPauseGlyph.Glyph = paused ? "\uE768" : "\uE769";
        var pauseLabel = Loc.S(paused ? "Resume" : "PauseSyncing");
        ToolTipService.SetToolTip(FooterPause, pauseLabel);
        AutomationProperties.SetName(FooterPause, pauseLabel);
        MenuPause.Visibility = paused ? Visibility.Collapsed : Visibility.Visible;
        MenuResume.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        PausedBar.Title = Model.PausedText;
        PausedBar.Message = Model.IsPausedForAWhile ? "" : Loc.S("Paused_Body");
        Open(PausedBar, paused);
        if (Model.Replaced is { } replaced) ReplacedText.Text = Loc.F("ClipboardReplaced", replaced.Device);
        ReplacedBar.Visibility = Model.Replaced is null ? Visibility.Collapsed : Visibility.Visible;
        if (Model.Notice is { } n)
        {
            NoticeBar.Message = n.Text;
            NoticeBar.Severity = n.Tone switch { NoticeTone.Warning => InfoBarSeverity.Warning, NoticeTone.Success => InfoBarSeverity.Success, _ => InfoBarSeverity.Informational };
        }
        NoticeCard.Visibility = Model.Notice is null ? Visibility.Collapsed : Visibility.Visible;
        NoticeBar.IsOpen = Model.Notice is not null;
        BuildDeviceStack();
    }

    /// <summary>A bar that is only closed still takes up its margin.</summary>
    static void Open(InfoBar bar, bool open)
    {
        bar.IsOpen = open;
        bar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    void BuildDeviceStack()
    {
        DeviceStack.Children.Clear();
        var others = Model.OtherMembers.OrderBy(m => Model.IsOnline(m.Id) ? 0 : 1).ThenBy(m => m.AddedAt).ToList();
        DevicesButton.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var m in others.Take(4))
        {
            var on = Model.IsOnline(m.Id) && !Model.Settings.Paused;
            var avatar = new Grid { Width = 26, Height = 26 };
            avatar.Children.Add(new Ellipse { Style = Controls.Themed.Style(on ? "AvatarIris" : "AvatarSubtle"), StrokeThickness = 1 });
            avatar.Children.Add(new FontIcon
            {
                Glyph = Format.PlatformGlyph(m.Platform, m.Model),
                FontFamily = (FontFamily)Application.Current.Resources["Icons"],
                FontSize = 11,
                Style = Controls.Themed.Style(on ? "IconIris" : "IconSecondary"),
            });
            if (on)
            {
                avatar.Children.Add(new Ellipse
                {
                    Width = 9, Height = 9, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Style = Controls.Themed.Style("DotOnlineRinged"),
                    StrokeThickness = 1.5,
                });
            }
            var battery = on && Model.Batteries.TryGetValue(m.Id, out var b) ? $" · {b.Level}%" : "";
            ToolTipService.SetToolTip(avatar, m.Name + " · " + (on ? Loc.S("Connected") : Format.LastSeen(Model.LastSeen.GetValueOrDefault(m.Id))) + battery);
            DeviceStack.Children.Add(avatar);
        }
        if (others.Count > 4)
        {
            var more = new Grid { Width = 26, Height = 26 };
            more.Children.Add(new Ellipse { Style = Controls.Themed.Style("AvatarSubtle"), StrokeThickness = 1 });
            more.Children.Add(new TextBlock { Text = "+" + (others.Count - 4), FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            DeviceStack.Children.Add(more);
        }
        AutomationProperties.SetName(DevicesButton, Model.StatusLine);
        ToolTipService.SetToolTip(DevicesButton, Model.StatusLine);
    }

    void SelectFirst()
    {
        if (_flat.Count > 0) List.SelectedItem = _flat[0];
    }

    void Move(int delta)
    {
        if (_flat.Count == 0) return;
        var i = List.SelectedItem is ClipItem cur ? _flat.IndexOf(cur) : -1;
        i = Math.Clamp(i + delta, 0, _flat.Count - 1);
        List.SelectedItem = _flat[i];
        List.ScrollIntoView(_flat[i]);
    }

    // ------------------------------------------------------------------ actions

    /// <param name="copy">Another way to copy it (DESIGN.md §8.1); null: as it is.</param>
    public async void CopyItem(ClipItem item, Func<Task>? copy = null)
    {
        if (_busy || Model.IsLocked) return;
        _busy = true;
        try
        {
            List.SelectedItem = item;
            var pill = ElementCompositionPreview.GetElementVisual(CopiedPill);
            CopiedPill.Opacity = 1;
            pill.Opacity = 1;
            await (copy?.Invoke() ?? Model.CopyAsync(item));
            await Task.Delay(new Windows.UI.ViewManagement.UISettings().AnimationsEnabled ? 420 : 150);
            CopiedPill.Opacity = 0;
            await CloseAndPasteAsync();
        }
        finally { _busy = false; }
    }

    /// <summary>Closes the flyout after something was chosen, and pastes it when the user wants that.</summary>
    async Task CloseAndPasteAsync()
    {
        var paste = PastesAfterChoosing ? _previousForeground : IntPtr.Zero;
        Hide();
        if (paste != IntPtr.Zero) await Host.PasteIntoAsync(paste);
    }

    bool PastesAfterChoosing => _openedByShortcut && Model.Settings.PasteAfterChoosing;

    void List_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not ClipItem item) return;
        if (ClickSelects) ClickToPick(item, tapped: false);
        else CopyItem(item);
    }

    static bool Down(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

    void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = Down(VirtualKey.Control);
        var focused = FocusManager.GetFocusedElement(Content.XamlRoot);
        // An open menu has keys of its own, which come by here first.
        if (focused is MenuFlyoutItemBase or MenuFlyoutPresenter) return;
        var inSearch = focused is TextBox;
        if (Model.IsLocked)
        {
            if (e.Key == VirtualKey.Escape) Hide();
            else if (e.Key != VirtualKey.Enter && e.Key != VirtualKey.Space && e.Key != VirtualKey.Tab) e.Handled = true;
            if (e.Key == VirtualKey.Escape) e.Handled = true;
            return;
        }
        // The snippet editor (a dialog in this window) handles its own keys.
        if (_keepOpen) return;
        // A button reached with Tab is pressed.
        if (e.Key is VirtualKey.Enter or VirtualKey.Space && focused is ButtonBase { FocusState: FocusState.Keyboard }) return;
        // The search follows a moment after the last letter. A key pressed before that already means what was typed.
        if (focused is TextBox search && (ctrl || e.Key is VirtualKey.Enter or VirtualKey.Down or VirtualKey.Up or VirtualKey.Delete || (Picking && e.Key == VirtualKey.Space)))
            Find(search.Text);
        var selected = List.SelectedItem as ClipItem;
        switch (e.Key)
        {
            case VirtualKey.Escape when Picking:
                EndPicking();
                Search.Focus(FocusState.Programmatic);
                break;
            case VirtualKey.Escape:
                Hide();
                break;
            case VirtualKey.Down:
                Move(1);
                break;
            case VirtualKey.Up:
                Move(-1);
                break;
            case VirtualKey.Enter when Picking:
                CopyPicked();
                break;
            case VirtualKey.Enter:
                var target = selected ?? _flat.FirstOrDefault();
                if (target is not null) CopyItem(target, Down(VirtualKey.Shift) ? () => Model.CopyPlainAsync(target) : null);
                break;
            case VirtualKey.Space when ctrl || (Picking && (!inSearch || _query.Length == 0)):
                if (selected is not null) Pick(selected);
                break;
            case VirtualKey.A when ctrl && Picking && (!inSearch || _query.Length == 0):
                PickAll();
                break;
            case VirtualKey.Z when ctrl && _query.Length == 0 && Model.Replaced is not null:
                Undo();
                break;
            case VirtualKey.F when ctrl:
                Search.Focus(FocusState.Keyboard);
                break;
            case VirtualKey.P when ctrl:
                if (selected is not null) Model.TogglePin(selected);
                break;
            case VirtualKey.Delete when Picking && (ctrl || !inSearch || _query.Length == 0):
            case VirtualKey.Back when Picking && ctrl:
                DeletePicked();
                break;
            case VirtualKey.Delete or VirtualKey.Back when ctrl:
                if (selected is not null) Model.Delete(selected);
                break;
            case VirtualKey.Delete when !inSearch || _query.Length == 0:
                if (selected is not null) Model.Delete(selected);
                break;
            case >= VirtualKey.Number1 and <= VirtualKey.Number9 when ctrl:
                CopyIndex(e.Key - VirtualKey.Number1);
                break;
            case >= VirtualKey.NumberPad1 and <= VirtualKey.NumberPad9 when ctrl:
                CopyIndex(e.Key - VirtualKey.NumberPad1);
                break;
            default:
                // Typing goes to the search from the list, too, which has the focus after a click.
                if (!ctrl && !Down(VirtualKey.Menu) && focused is ListViewItem && IsCharacter(e.Key)) Search.Focus(FocusState.Programmatic);
                return;
        }
        e.Handled = true;
    }

    /// <summary>Letters, digits and punctuation keys.</summary>
    static bool IsCharacter(VirtualKey key) =>
        key is >= VirtualKey.Number0 and <= VirtualKey.Number9 or >= VirtualKey.A and <= VirtualKey.Z or >= VirtualKey.NumberPad0 and <= VirtualKey.Divide ||
        (int)key is >= 0xBA and <= 0xE2;

    void CopyIndex(int i)
    {
        // The numbers do not show while items are being selected.
        if (!Picking && i >= 0 && i < _flat.Count) CopyItem(_flat[i]);
    }

    void Search_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args) => Find(sender.Text ?? "");

    void Find(string query)
    {
        if (query == _query) return;
        _query = query;
        Refresh();
        SelectFirst();
    }

    void Filters_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var s = sender.SelectedItem;
        _filter = s == FilterText ? HistoryFilter.Text : s == FilterLinks ? HistoryFilter.Links : s == FilterImages ? HistoryFilter.Images :
            s == FilterPinned ? HistoryFilter.Pinned : HistoryFilter.All;
        Refresh();
        SelectFirst();
    }

    void AddDevice_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        Host.ShowAddDevice();
    }

    // ------------------------------------------------------------------ pausing (DESIGN.md §8.4)

    readonly MenuFlyout _pauseMenu = new() { Placement = FlyoutPlacementMode.TopEdgeAlignedRight };

    static IEnumerable<MenuFlyoutItem> PauseChoices()
    {
        foreach (var (text, time) in AppModel.PauseChoices)
        {
            var choice = new MenuFlyoutItem { Text = text };
            choice.Click += (_, _) => Model.PauseFor(time);
            yield return choice;
        }
    }

    void FooterPause_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Settings.Paused) Model.SetPaused(false);
        else _pauseMenu.ShowAt(FooterPause);
    }

    void Resume_Click(object sender, RoutedEventArgs e) => Model.SetPaused(false);

    // ------------------------------------------------------------------ putting back what was overwritten (DESIGN.md §8.3)

    void Undo_Click(object sender, RoutedEventArgs e) => Undo();

    async void Undo()
    {
        if (await Model.UndoReplacedAsync()) Model.Show(Loc.S("ClipboardRestored"), NoticeTone.Success);
    }

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        Host.ShowSettings("general");
    }

    void DevicesButton_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        Host.ShowSettings("devices");
    }

    void Quit_Click(object sender, RoutedEventArgs e) => Host.Quit();

    // ------------------------------------------------------------------ several items at once (DESIGN.md §8.2)

    /// <summary>The items being selected, by the ids of their clips and in the order they were chosen; null: not selecting. The
    /// selection of the list stays what the arrow keys move.</summary>
    List<string>? _picks;
    (ClipItem? Item, bool Tapped, long At) _lastClick;

    public bool Picking => _picks is not null;

    public bool IsPicked(ClipItem item) => _picks is { } picks && item.Ids.Any(picks.Contains);

    /// <summary>Clicks select with Ctrl or Shift, and all of them once something is being selected.</summary>
    bool ClickSelects => Picking || Down(VirtualKey.Control) || Down(VirtualKey.Shift);

    void List_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (!ClickSelects) return;
        for (var node = e.OriginalSource as DependencyObject; node is not null and not ButtonBase; node = VisualTreeHelper.GetParent(node))
            if (node is ListViewItem { Content: ClipItem item })
            {
                ClickToPick(item, tapped: true);
                return;
            }
    }

    /// <summary>A click can arrive as Tapped, as ItemClick (the only one a screen reader causes) or as both, which count
    /// once.</summary>
    void ClickToPick(ClipItem item, bool tapped)
    {
        var now = Environment.TickCount64;
        var repeated = _lastClick.Item == item && _lastClick.Tapped != tapped && now - _lastClick.At < 200;
        _lastClick = repeated ? default : (item, tapped, now);
        if (repeated) return;
        if (Down(VirtualKey.Shift)) PickUpTo(item);
        else Pick(item);
        // Ctrl+click also takes the list's own selection away, which the arrow keys start from.
        DispatcherQueue.TryEnqueue(() => { if (_flat.Contains(item)) List.SelectedItem = item; });
    }

    /// <summary>Selects an item or takes it out again; the first one starts selecting.</summary>
    public void Pick(ClipItem item)
    {
        if (Model.IsLocked || !Model.CanSelect(item)) return;
        _picks ??= [];
        if (_picks.RemoveAll(item.Ids.Contains) == 0) _picks.Add(item.Id);
        UpdatePicks();
    }

    /// <summary>Shift+click: everything from the last selected item, or from the current one, to this one.</summary>
    void PickUpTo(ClipItem item)
    {
        var to = _flat.IndexOf(item);
        var from = _picks is { Count: > 0 } ? _flat.FindIndex(i => i.Ids.Contains(_picks[^1])) : List.SelectedItem is ClipItem current ? _flat.IndexOf(current) : to;
        if (Model.IsLocked || to < 0) return;
        if (from < 0) from = to;
        for (var i = from; ; i += Math.Sign(to - from))
        {
            AddPick(_flat[i]);
            if (i == to) break;
        }
        UpdatePicks();
    }

    void PickAll()
    {
        foreach (var item in _flat) AddPick(item);
        UpdatePicks();
    }

    void AddPick(ClipItem item)
    {
        if (!Model.CanSelect(item) || IsPicked(item)) return;
        (_picks ??= []).Add(item.Id);
    }

    void EndPicking()
    {
        if (!Picking) return;
        _picks = null;
        UpdatePicks();
    }

    /// <summary>The selected items in the order they were chosen, without those that are gone or hidden again.</summary>
    List<ClipItem> Picked()
    {
        var items = new Dictionary<string, ClipItem>();
        foreach (var item in Model.Items)
            foreach (var id in item.Ids) items[id] = item;
        return (_picks ?? []).Select(items.GetValueOrDefault).OfType<ClipItem>().Distinct().Where(Model.CanSelect).ToList();
    }

    /// <summary>The bar in place of the footer, and the check marks of the rows that are built.</summary>
    void UpdatePicks()
    {
        Footer.Visibility = Picking ? Visibility.Collapsed : Visibility.Visible;
        PickBar.Visibility = Picking ? Visibility.Visible : Visibility.Collapsed;
        if (Picking)
        {
            var items = Picked();
            var count = Loc.F("SelectedCount", items.Count);
            if (PickCount.Text != count)
            {
                PickCount.Text = count;
                Narration.Say(PickCount, count);
            }
            PickCopy.IsEnabled = items.Any(i => i.Clip.Clip.IsText);
            PickDelete.IsEnabled = items.Count > 0;
            LayOutPickBar();
        }
        if (List.ItemsPanelRoot is not ItemsStackPanel panel) return;
        for (var i = Math.Max(0, panel.FirstCacheIndex); i <= panel.LastCacheIndex; i++)
            if (List.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: ClipRowView row }) row.ShowPick();
    }

    /// <summary>"Copy together" gets a line of its own when it does not fit beside the rest (large text, long words).</summary>
    void LayOutPickBar()
    {
        Place(ownLine: false);
        PickBar.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        if (Root.ActualWidth > 0 && PickBar.DesiredSize.Width > Root.ActualWidth) Place(ownLine: true);
        PickBar.InvalidateMeasure();

        void Place(bool ownLine)
        {
            Grid.SetRow(PickCopy, ownLine ? 1 : 0);
            Grid.SetColumn(PickCopy, ownLine ? 0 : 1);
            Grid.SetColumnSpan(PickCopy, ownLine ? 4 : 1);
            PickCopy.Margin = new Thickness(0, 0, ownLine ? 8 : 0, ownLine ? 4 : 0);
        }
    }

    void PickCopy_Click(object sender, RoutedEventArgs e) => CopyPicked();

    async void CopyPicked()
    {
        if (_busy || Model.IsLocked) return;
        _busy = true;
        try
        {
            if (!await Model.CopyTogetherAsync(Picked())) return;
            EndPicking();
            Search.Focus(FocusState.Programmatic);
            // Otherwise it stays open to say how many were copied.
            if (PastesAfterChoosing) await CloseAndPasteAsync();
        }
        finally { _busy = false; }
    }

    void PickDelete_Click(object sender, RoutedEventArgs e) => DeletePicked();

    async void DeletePicked()
    {
        var items = Picked();
        if (items.Count == 0 || _keepOpen) return;
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = ((FrameworkElement)Content).ActualTheme,
            // A plain text as the title ends after two lines.
            Title = new TextBlock { Text = Loc.F("DeleteSelectedTitle", items.Count), TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = Loc.S("Delete"),
            CloseButtonText = Loc.S("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        _keepOpen = true;
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally { _keepOpen = false; }
        if (result != ContentDialogResult.Primary || Model.IsLocked) return;
        Model.Delete(items);
        EndPicking();
    }

    void PickCancel_Click(object sender, RoutedEventArgs e)
    {
        EndPicking();
        Search.Focus(FocusState.Programmatic);
    }

    /// <summary>A right click, a long press or the menu key on a row.</summary>
    void List_ContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        var node = e.OriginalSource as DependencyObject;
        while (node is not (null or ListViewItem)) node = VisualTreeHelper.GetParent(node);
        if (node is not ListViewItem { Content: ClipItem item } row) return;
        if (e.TryGetPosition(row, out var pointer)) ClipMenu.For(item).ShowAt(row, pointer);
        else ClipMenu.For(item).ShowAt(row);
        e.Handled = true;
    }

    // ------------------------------------------------------------------ snippets (DESIGN.md §7.1)

    void NewSnippet_Click(object sender, RoutedEventArgs e) => _ = EditSnippetAsync(null);

    public void EditSnippet(ClipItem item) => _ = EditSnippetAsync(item);

    async Task EditSnippetAsync(ClipItem? item)
    {
        if (Model.IsLocked || _keepOpen) return;
        var box = new TextBox
        {
            Text = item?.Text ?? "", PlaceholderText = Loc.S("Snippet_Placeholder"), AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MinHeight = 100, MaxHeight = 180, MaxLength = 100_000,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        AutomationProperties.SetName(box, Loc.S("NewSnippet"));
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(box);
        content.Children.Add(new TextBlock { Text = Loc.S("InsertLabel"), FontSize = 12, Style = Themed.Style("TextSecondary"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(PlaceholderButtons(box));
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = ((FrameworkElement)Content).ActualTheme,
            Title = Loc.S(item is null ? "NewSnippet" : "Edit"),
            Content = content,
            PrimaryButtonText = Loc.S("Save"),
            CloseButtonText = Loc.S("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = box.Text.Trim().Length > 0,
        };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        _keepOpen = true;
        ContentDialogResult result;
        try { result = await dialog.ShowAsync(); }
        finally { _keepOpen = false; }
        if (result != ContentDialogResult.Primary) return;
        var text = box.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        var saved = item is null ? Model.SaveSnippet(text) : Model.EditSnippet(item, text);
        if (!saved) Model.Show(Loc.S("TooLarge"), NoticeTone.Warning);
    }

    /// <summary>"Fill in when copying" (DESIGN.md §8.5): each button puts its placeholder where the cursor is.</summary>
    static Grid PlaceholderButtons(TextBox box)
    {
        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        (string Label, string Placeholder)[] buttons =
        [
            (Loc.S("InsertDate"), "{date}"), (Loc.S("InsertTime"), "{time}"), (Loc.S("InsertWeekday"), "{weekday}"), (Loc.S("InsertClipboard"), "{clipboard}"),
        ];
        for (var i = 0; i < 2; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        for (var i = 0; i < buttons.Length; i++)
        {
            var (label, placeholder) = buttons[i];
            var button = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
            button.SetWrappingText(label);
            button.Click += (_, _) =>
            {
                var at = box.SelectionStart;
                box.SelectedText = placeholder;
                box.Select(at + placeholder.Length, 0);
                box.Focus(FocusState.Programmatic);
            };
            Grid.SetRow(button, i / 2);
            Grid.SetColumn(button, i % 2);
            grid.Children.Add(button);
        }
        return grid;
    }

    // ------------------------------------------------------------------ drag and drop (DESIGN.md §7.1)

    static bool MouseButtonDown() =>
        Native.GetAsyncKeyState(Native.VK_LBUTTON) < 0 || Native.GetAsyncKeyState(Native.VK_RBUTTON) < 0;

    /// <summary>The flyout lost focus while a mouse button was down: it stays until the button comes up, so something
    /// dragged from another window can be dropped on it, then closes unless it was used.</summary>
    async Task WatchForDropAsync()
    {
        if (_watchingDrag) return;
        _watchingDrag = true;
        _dropped = false;
        try
        {
            while (MouseButtonDown() && AppWindow.IsVisible) await Task.Delay(80);
            await Task.Delay(150);
        }
        finally { _watchingDrag = false; }
        if (_dropped)
        {
            // Back to normal: focused, and closing when the user moves on.
            _shownAt = DateTime.UtcNow;
            Activate();
            Native.SetForegroundWindow(WindowHelper.Hwnd(this));
        }
        else if (!_keepOpen) Hide();
    }

    void List_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (Model.IsLocked || e.Items.FirstOrDefault() is not ClipItem item || item.Clip.IsExpired(Clock.NowMs()))
        {
            e.Cancel = true;
            return;
        }
        var c = Model.Filled(item.Clip.Clip);
        _draggingOut = true;
        e.Data.RequestedOperation = DataPackageOperation.Copy;
        if (c.IsText)
        {
            e.Data.SetText(c.Text ?? "");
            if (c.Html is { } html) e.Data.SetHtmlFormat(HtmlFormatHelper.CreateHtmlFormat(html));
            if (B64u.Decode(c.Rtf) is { Length: > 0 } rtf) e.Data.SetRtf(System.Text.Encoding.UTF8.GetString(rtf));
            return;
        }
        if (!c.IsImage) return;
        // The picture as a bitmap and as a file; both are made when the drop needs them.
        var id = c.Id;
        var ext = c.Mime == "image/jpeg" ? ".jpg" : ".png";
        e.Data.SetDataProvider(StandardDataFormats.Bitmap, async request =>
        {
            var deferral = request.GetDeferral();
            try
            {
                if (Model.Node.ReadBlob(id) is not { } blob) return;
                var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(blob));
                stream.Seek(0);
                request.SetData(RandomAccessStreamReference.CreateFromStream(stream));
            }
            catch (Exception ex) { Log.Write("drag bitmap: " + ex.Message); }
            finally { deferral.Complete(); }
        });
        e.Data.SetDataProvider(StandardDataFormats.StorageItems, async request =>
        {
            var deferral = request.GetDeferral();
            try
            {
                var dir = AppModel.DragFolder(id);
                var path = System.IO.Path.Combine(dir, "Nearclip " + DateTimeOffset.FromUnixTimeMilliseconds(item.Clip.OrderingTs).LocalDateTime.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture) + ext);
                if (!File.Exists(path) && Model.Node.ReadBlob(id) is { } blob) await File.WriteAllBytesAsync(path, blob);
                request.SetData(new IStorageItem[] { await StorageFile.GetFileFromPathAsync(path) });
            }
            catch (Exception ex) { Log.Write("drag file: " + ex.Message); }
            finally { deferral.Complete(); }
        });
    }

    static bool CanTake(DataPackageView view) =>
        view.Contains(StandardDataFormats.StorageItems) || view.Contains(StandardDataFormats.Bitmap) || view.Contains(StandardDataFormats.Text);

    void Root_DragOver(object sender, DragEventArgs e)
    {
        // Only while syncing and unlocked, and not an item dragged out of this list.
        if (Model.IsLocked || Model.Settings.Paused || _draggingOut || !CanTake(e.DataView))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = Loc.Plain(Loc.S("Drop_Overlay"));
        DropOverlay.Visibility = Visibility.Visible;
    }

    void Root_DragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    async void Root_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (Model.IsLocked || Model.Settings.Paused || _draggingOut) return;
        _dropped = true;
        var deferral = e.GetDeferral();
        try
        {
            var view = e.DataView;
            if (view.Contains(StandardDataFormats.StorageItems))
            {
                // Files go to the other computers as a copied batch (PROTOCOL.md §12.7).
                var items = await view.GetStorageItemsAsync();
                Model.SendDroppedFiles(items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList());
            }
            else if (view.Contains(StandardDataFormats.Bitmap))
            {
                var reference = await view.GetBitmapAsync();
                using var stream = await reference.OpenReadAsync();
                var bytes = new byte[stream.Size];
                using (var reader = new DataReader(stream.GetInputStreamAt(0)))
                {
                    await reader.LoadAsync((uint)stream.Size);
                    reader.ReadBytes(bytes);
                }
                var (bgra, w, h) = await ImageCodec.DecodeAsync(bytes);
                Model.SendDroppedImage(await ImageCodec.EncodeAsync(bgra, w, h, jpeg: false), w, h);
            }
            else if (view.Contains(StandardDataFormats.Text))
            {
                var text = await view.GetTextAsync();
                string? html = null;
                if (view.Contains(StandardDataFormats.Html))
                    html = CfHtml.Fragment(System.Text.Encoding.UTF8.GetBytes(await view.GetHtmlFormatAsync()));
                Model.SendDroppedText(text, html);
            }
        }
        catch (Exception ex) { Log.Write("drop: " + ex.Message); }
        finally { deferral.Complete(); }
    }

    /// <summary>An item of this list is being dragged out (it is not dropped back in).</summary>
    bool _draggingOut;

    void List_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) => _draggingOut = false;
}
