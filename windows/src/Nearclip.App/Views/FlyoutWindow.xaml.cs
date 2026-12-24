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
/// of the history shows until Windows Hello unlocks it (§7.3). Several items can be selected and copied together (§8.2) or put into a
/// list for pasting in order (§9.1). Pinned items can be in folders, whose rows open and close them (§9.5).</summary>
public sealed partial class FlyoutWindow : Window
{
    public const double LogicalWidth = 360, LogicalHeight = 520;

    readonly CollectionViewSource _cvs = new() { IsSourceGrouped = true };
    HistoryFilter _filter = HistoryFilter.All;
    HistoryScope _scope = HistoryScope.All;
    string _query = "";
    /// <summary>All rows, those of folders included.</summary>
    List<object> _rows = [];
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
            if (e.WindowActivationState != WindowActivationState.Deactivated || !IsOpen || _keepOpen ||
                DateTime.UtcNow - _shownAt <= TimeSpan.FromMilliseconds(300)) return;
            // A press outside may start dragging something onto the flyout: wait for the button to come up.
            if (Native.MouseButtonDown()) _ = WatchForDropAsync();
            // The large view of an item belongs to it.
            else if (Host.IsViewing) DispatcherQueue.TryEnqueue(HideUnlessViewing);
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
        AutomationProperties.SetName(PickFolder, Loc.S("FolderMove"));
        ToolTipService.SetToolTip(PickFolder, Loc.S("FolderMove"));
        AutomationProperties.SetName(FilterButton, Loc.S("FilterButton"));
        ToolTipService.SetToolTip(FilterButton, Loc.S("FilterButton"));
        PickQueue.SetWrappingText(Loc.S("QueueTitle"));
        PickCopy.SetWrappingText(Loc.S("CopyTogether"));
        ResumeButton.SetWrappingText(Loc.S("Resume"));
        foreach (var undo in new[] { UndoButton, TakeBackButton })
        {
            AutomationProperties.SetAcceleratorKey(undo, "Ctrl+Z");
            ToolTipService.SetToolTip(undo, "Ctrl+Z");
        }
        foreach (var choice in PauseChoices()) MenuPause.Items.Add(choice);
        foreach (var choice in PauseChoices()) _pauseMenu.Items.Add(choice);
        List.AddHandler(UIElement.TappedEvent, new TappedEventHandler(List_Tapped), handledEventsToo: true);
        List.ContextRequested += List_ContextRequested;
        ElementCompositionPreview.SetIsTranslationEnabled(Root, true);
        Model.Changed += OnModelChanged;
        Refresh();
    }

    /// <summary>When Nearclip quits, this window can be closed for good while the large view still has to do with it.</summary>
    public bool IsOpen => AppWindow is { IsVisible: true };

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
            if (_query.Trim().Length > 0 && !_flat.ToHashSet().SetEquals(Model.Filtered(_filter, _query, _scope))) Refresh();
            return;
        }
        var devices = (change & (ModelChange.Members | ModelChange.Online)) != 0;
        if (change.HasFlag(ModelChange.History) || (devices && _rows.Count == 0)) Refresh();
        else
        {
            // The rows stay when a device comes or goes, as an open menu belongs to one of them.
            if (devices) foreach (var row in BuiltRows) row.ShowDevices();
            UpdateChrome();
        }
        if (change.HasFlag(ModelChange.Settings)) ApplyLock();
    }

    // ------------------------------------------------------------------ show / hide

    /// <summary>Opens above the taskbar next to the tray icon (or toggles it closed).</summary>
    internal void ToggleNearTray(Native.RECT? icon)
    {
        if (AppWindow.IsVisible) { Hide(); return; }
        _openedByShortcut = false;
        _previousForeground = IntPtr.Zero;
        Native.POINT anchor;
        if (icon is { } r) anchor = new Native.POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
        else Native.GetCursorPos(out anchor);
        var area = Native.MonitorInfoFor(anchor).rcWork;
        WindowHelper.MoveToScreen(this, area);
        var scale = Native.Dpi(WindowHelper.Hwnd(this)) / 96.0;
        var growth = WindowHelper.Growth;
        int w = (int)(LogicalWidth * growth * scale), h = (int)(LogicalHeight * growth * scale), gap = (int)(12 * scale);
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
        WindowHelper.MoveToScreen(this, area);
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
        Model.HistoryShown(this);
        ApplyLock();
        Refresh(startOver: true);
        AppWindow.MoveAndResize(rect);
        _shownAt = DateTime.UtcNow;
        AppWindow.Show();
        Activate();
        Native.SetForegroundWindow(WindowHelper.Hwnd(this));
        Host.HistoryMoved();
        Animate(fromBelow);
        if (Model.IsLocked) UnlockButton.Focus(FocusState.Programmatic);
        else Search.Focus(FocusState.Programmatic);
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
        if (!IsOpen) return;
        AppWindow.Hide();
        Host.HistoryMoved();
        DropOverlay.Visibility = Visibility.Collapsed;
        EndPicking();
        // The filters by device and date are for this once.
        SetScope(HistoryScope.All);
        Model.HistoryHidden(this);
    }

    /// <summary>The flyout or the large view lost the focus: to the other one, or to another app.</summary>
    internal void HideUnlessViewing()
    {
        if (_keepOpen || Host.ShowsHistory(Native.GetForegroundWindow())) return;
        Hide();
    }

    // ------------------------------------------------------------------ app lock (DESIGN.md §7.3)

    void ApplyLock()
    {
        var locked = Model.IsLocked;
        LockPanel.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        foreach (var part in new FrameworkElement[] { SearchArea, Filters, Banners, ListArea })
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
        Refresh(startOver: true);
        Activate();
        Search.Focus(FocusState.Programmatic);
    }

    // ------------------------------------------------------------------ content

    /// <param name="startOver">From the top with the first item selected, when the history opens or other items are to show. Otherwise the
    /// list keeps its place, its selection and the focus.</param>
    void Refresh(bool startOver = false)
    {
        var before = _rows;
        var selected = startOver ? null : List.SelectedItem;
        var place = startOver || !IsOpen ? null : Place();
        // A row that takes the focus brings the history to the front, so this is only for when it is there. The large view may be instead.
        var isInFront = IsOpen && Native.GetForegroundWindow() == WindowHelper.Hwnd(this);
        var focus = startOver || !isInFront ? FocusState.Unfocused : (FocusManager.GetFocusedElement(Content.XamlRoot) as ListViewItem)?.FocusState ?? FocusState.Unfocused;
        var items = Model.Filtered(_filter, _query, _scope);
        var groups = new List<ClipGroup>();
        if (_filter != HistoryFilter.Pinned)
        {
            var pinned = items.Where(i => i.Pinned).ToList();
            if (pinned.Count > 0) groups.Add(new ClipGroup(Loc.S("Section_Pinned"), WithFolders(pinned), pinned: true));
            foreach (var day in items.Where(i => !i.Pinned).GroupBy(i => Format.DaySection(i.Clip.OrderingTs)))
                groups.Add(new ClipGroup(day.Key, day));
        }
        else if (items.Count > 0)
        {
            groups.Add(new ClipGroup(Loc.S("Section_Pinned"), WithFolders(items), pinned: true));
        }
        _rows = groups.SelectMany(g => g).ToList();
        _flat = _rows.OfType<ClipItem>().ToList();
        for (var i = 0; i < _flat.Count; i++) _flat[i].Index = i;
        _cvs.Source = groups;
        List.ItemsSource = _cvs.View;
        List.SelectedItem = Again(selected) ?? FirstRow;
        // A row that is gone leaves its place to the next one.
        if (place is { } at && before.Skip(at.Row).Select(Again).FirstOrDefault(r => r is not null) is { } first) PutBack(first, at.Y);

        var scoped = _scope != HistoryScope.All;
        var filtered = _query.Trim().Length > 0 || _filter != HistoryFilter.All || scoped;
        EmptyState.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        List.Visibility = _rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyGlyph.Glyph = filtered ? "\uE721" : "\uE77F";
        EmptyTitle.Text = Loc.S(filtered ? "Empty_NoMatches" : "Empty_Title");
        EmptyBody.Text = Loc.S(filtered ? "Empty_TryDifferent" : "Empty_Body");
        EmptyAdd.Visibility = !filtered && !Model.OtherMembers.Any() ? Visibility.Visible : Visibility.Collapsed;
        EmptySnippet.Visibility = _filter == HistoryFilter.Pinned && _query.Trim().Length == 0 && !scoped ? Visibility.Visible : Visibility.Collapsed;
        EmptyClear.Visibility = scoped ? Visibility.Visible : Visibility.Collapsed;
        UpdateChrome();
        UpdatePicks();
        if (focus != FocusState.Unfocused) FocusSelected(focus);

        // What a row of the list before is now.
        object? Again(object? row) => row switch
        {
            ClipItem item => _flat.Find(i => i.Id == item.Id),
            FolderRow folder => RowOf(folder.Name),
            _ => null,
        };
    }

    object? FirstRow => _flat.FirstOrDefault() ?? _rows.FirstOrDefault();

    FolderRow? RowOf(string folder) => _rows.OfType<FolderRow>().FirstOrDefault(f => f.Name == folder);

    /// <summary>The rows of items that are built: those in view and some around them.</summary>
    IEnumerable<ClipRowView> BuiltRows
    {
        get
        {
            if (List.ItemsPanelRoot is not ItemsStackPanel panel) yield break;
            for (var i = Math.Max(0, panel.FirstCacheIndex); i <= panel.LastCacheIndex; i++)
                if (List.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: ClipRowView row }) yield return row;
        }
    }

    /// <summary>The part of the list that scrolls. Null until the list has been shown.</summary>
    ScrollViewer? Scroller
    {
        get
        {
            DependencyObject? node = List.ItemsPanelRoot;
            while (node is not (null or ScrollViewer)) node = VisualTreeHelper.GetParent(node);
            return node as ScrollViewer;
        }
    }

    /// <summary>The number of the first row that shows, and where it begins. Null at the top of the list.</summary>
    (int Row, double Y)? Place() =>
        Scroller is { VerticalOffset: > 0 } scroller && List.ItemsPanelRoot is ItemsStackPanel { FirstVisibleIndex: >= 0 and var row } &&
        List.ContainerFromIndex(row) is ListViewItem container ? (row, Top(container, scroller)) : null;

    static double Top(UIElement row, ScrollViewer scroller) => row.TransformToVisual(scroller).TransformPoint(default).Y;

    /// <summary>A new list starts at the top. This has a row begin where it did before.</summary>
    void PutBack(object row, double y)
    {
        List.ScrollIntoView(row, ScrollIntoViewAlignment.Leading);
        List.UpdateLayout();
        if (Scroller is { } scroller && List.ContainerFromItem(row) is ListViewItem container)
            scroller.ChangeView(null, scroller.VerticalOffset + Top(container, scroller) - y, null, disableAnimation: true);
    }

    /// <summary>The row that had the focus is a new one now, or gone.</summary>
    void FocusSelected(FocusState state)
    {
        List.UpdateLayout();
        if (List.SelectedItem is { } row && List.ContainerFromItem(row) is ListViewItem container) container.Focus(state);
        else Search.Focus(FocusState.Programmatic);
    }

    /// <summary>What is in no folder first, then the folders by name. A search shows every match, also in a folder that is closed.</summary>
    IEnumerable<object> WithFolders(List<ClipItem> pinned)
    {
        foreach (var item in pinned.Where(i => i.Folder.Length == 0)) yield return item;
        foreach (var name in Model.Folders)
        {
            var inside = pinned.Where(i => i.Folder == name).ToList();
            if (inside.Count == 0) continue;
            var open = Searching || Model.IsFolderOpen(name);
            yield return new FolderRow(name, inside.Count, open);
            foreach (var item in open ? inside : []) yield return item;
        }
    }

    bool Searching => _query.Trim().Length > 0;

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
        if (Model.DeletedText is { } deleted && deleted != DeletedText.Text) Narration.Say(DeletedText, deleted + " " + Loc.S("ClipboardUndo") + ": Ctrl+Z");
        DeletedText.Text = Model.DeletedText ?? "";
        ShowBar();
        BuildDeviceStack();
    }

    /// <summary>The footer, or what takes its place.</summary>
    void ShowBar()
    {
        var deleted = !Picking && Model.DeletedText is not null && !Model.IsLocked;
        PickBar.Visibility = Picking ? Visibility.Visible : Visibility.Collapsed;
        DeletedBar.Visibility = deleted ? Visibility.Visible : Visibility.Collapsed;
        Footer.Visibility = Picking || deleted ? Visibility.Collapsed : Visibility.Visible;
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

    void Move(int delta)
    {
        if (_rows.Count == 0) return;
        var i = List.SelectedItem is { } current ? _rows.IndexOf(current) : -1;
        GoTo(_rows[Math.Clamp(i + delta, 0, _rows.Count - 1)]);
    }

    void SelectRow(object row)
    {
        List.SelectedItem = row;
        List.ScrollIntoView(row);
    }

    void GoTo(object row)
    {
        SelectRow(row);
        SayRow(row);
    }

    /// <summary>The focus stays in the search box while the keys move the selection, so screen readers would not hear which row it is.</summary>
    void SayRow(object row)
    {
        List.UpdateLayout();
        if (List.ContainerFromItem(row) is ListViewItem { ContentTemplateRoot: { } view }) Narration.Say(List, AutomationProperties.GetName(view));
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

    /// <summary>While a list for pasting in order is open, what is chosen goes to its end, and Ctrl+V would paste something else.</summary>
    bool PastesAfterChoosing => _openedByShortcut && Model.Settings.PasteAfterChoosing && !Host.InOrder.IsCollecting;

    void List_ItemClick(object sender, ItemClickEventArgs e)
    {
        // Once the list is through with the click, as it is built anew.
        if (e.ClickedItem is FolderRow folder) DispatcherQueue.TryEnqueue(() => Toggle(folder));
        if (e.ClickedItem is not ClipItem item) return;
        if (ClickSelects) ClickToPick(item, tapped: false);
        else CopyItem(item);
    }

    static bool Down(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

    void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = Down(VirtualKey.Control);
        var focused = FocusManager.GetFocusedElement(Content.XamlRoot);
        // An open menu or the calendar has keys of its own, which come by here first.
        if (focused is MenuFlyoutItemBase or MenuFlyoutPresenter || (focused is DependencyObject element && !IsInside(element))) return;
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
        var folder = List.SelectedItem as FolderRow;
        // In an empty search box the keys that move or write nothing are for the list.
        var forList = inSearch ? _query.Length == 0 : focused is ListViewItem;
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
            case VirtualKey.Enter when folder is not null:
                Toggle(folder);
                break;
            case VirtualKey.Enter:
                var target = selected ?? _flat.FirstOrDefault();
                if (target is not null) CopyItem(target, Down(VirtualKey.Shift) ? () => Model.CopyPlainAsync(target) : null);
                break;
            case VirtualKey.Space when folder is not null && forList:
                Toggle(folder);
                break;
            case VirtualKey.Left or VirtualKey.Right when folder is not null && forList:
                if (folder.IsOpen != (e.Key == VirtualKey.Right)) Toggle(folder);
                break;
            // To the folder an item is in, as in a tree.
            case VirtualKey.Left when selected is { Folder.Length: > 0 } && forList && RowOf(selected.Folder) is { } parent:
                GoTo(parent);
                break;
            case VirtualKey.F2 when folder is not null:
                RenameFolder(folder.Name);
                break;
            case VirtualKey.Space when ctrl || (Picking && (!inSearch || _query.Length == 0)):
                if (selected is not null) Pick(selected);
                break;
            case VirtualKey.Space when selected is not null && forList:
                ViewLarge(selected);
                break;
            case VirtualKey.A when ctrl && Picking && (!inSearch || _query.Length == 0):
                PickAll();
                break;
            // What was just deleted comes first, also before the text in the search box.
            case VirtualKey.Z when ctrl && Model.UndoDeletion():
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
            case VirtualKey.Delete when !inSearch || _query.Length == 0:
                DeleteRow();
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

    /// <summary>Letters, digits and punctuation keys, and VK_PACKET, which the touch keyboard sends for every character.</summary>
    static bool IsCharacter(VirtualKey key) =>
        key is >= VirtualKey.Number0 and <= VirtualKey.Number9 or >= VirtualKey.A and <= VirtualKey.Z or >= VirtualKey.NumberPad0 and <= VirtualKey.Divide ||
        (int)key is >= 0xBA and <= 0xE2 or 0xE7;

    bool IsInside(DependencyObject element)
    {
        for (var node = element; node is not null; node = VisualTreeHelper.GetParent(node))
            if (ReferenceEquals(node, Root)) return true;
        return false;
    }

    /// <summary>Deletes the current item or folder. The selection goes on to the next row, so that several can be deleted one by one.</summary>
    void DeleteRow()
    {
        if (List.SelectedItem is not { } row) return;
        var at = _rows.IndexOf(row);
        if (row is ClipItem item) Model.Delete(item);
        else if (row is FolderRow folder) Model.RemoveFolder(folder.Name);
        if (_rows.Count > 0) SelectRow(_rows[Math.Clamp(at, 0, _rows.Count - 1)]);
    }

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
        Refresh(startOver: true);
    }

    void Filters_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var s = sender.SelectedItem;
        _filter = s == FilterText ? HistoryFilter.Text : s == FilterLinks ? HistoryFilter.Links : s == FilterImages ? HistoryFilter.Images :
            s == FilterPinned ? HistoryFilter.Pinned : HistoryFilter.All;
        Refresh(startOver: true);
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

    void Resume_Click(object sender, RoutedEventArgs e)
    {
        Model.SetPaused(false);
        // The button is gone with that.
        Search.Focus(FocusState.Programmatic);
    }

    // ------------------------------------------------------------------ putting back what was overwritten (DESIGN.md §8.3)

    void Undo_Click(object sender, RoutedEventArgs e)
    {
        Undo();
        Search.Focus(FocusState.Programmatic);
    }

    async void Undo()
    {
        if (await Model.UndoReplacedAsync()) Model.Show(Loc.S("ClipboardRestored"), NoticeTone.Success);
    }

    void TakeBack_Click(object sender, RoutedEventArgs e)
    {
        Model.UndoDeletion();
        Search.Focus(FocusState.Programmatic);
    }

    // ------------------------------------------------------------------ filters by device and date (DESIGN.md §9.4)

    void SetScope(HistoryScope scope)
    {
        if (scope == _scope) return;
        _scope = scope;
        Chips.Children.Clear();
        if (scope.Device is { } id)
            Chips.Children.Add(Chip(Model.HistoryDevices.Find(d => d.Id == id).Name ?? Model.DeviceNameOf(id), () => SetScope(_scope with { Device = null })));
        if (scope.Days != HistoryDays.Any)
            Chips.Children.Add(Chip(scope.Days == HistoryDays.Day ? Format.Date(scope.Day) : DaysText(scope.Days), () => SetScope(_scope with { Days = HistoryDays.Any })));
        Chips.Visibility = Chips.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FilterButton.Style = (Style)Application.Current.Resources[Chips.Children.Count > 0 ? "AccentButtonStyle" : "SubtleIconButton"];
        Refresh(startOver: true);
    }

    static string DaysText(HistoryDays days) => Loc.S(days switch
    {
        HistoryDays.Today => "Section_Today",
        HistoryDays.Yesterday => "Section_Yesterday",
        HistoryDays.Week => "FilterWeek",
        HistoryDays.Day => "FilterDay",
        _ => "FilterAnyTime",
    });

    /// <summary>A filter that is on. A click takes it away.</summary>
    Button Chip(string text, Action remove)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        // Two of them fit next to each other, also when text is larger.
        content.Children.Add(new TextBlock { Text = text, FontSize = 12, MaxWidth = 116 * WindowHelper.Growth, TextTrimming = TextTrimming.CharacterEllipsis });
        content.Children.Add(new FontIcon { Glyph = "\uE711", FontSize = 9, FontFamily = (FontFamily)Application.Current.Resources["Icons"], Style = Themed.Style("IconSecondary") });
        var chip = new Button { Content = content, Padding = new Thickness(10, 2, 8, 3), CornerRadius = new CornerRadius(12) };
        var label = Loc.F("FilterRemove", text);
        AutomationProperties.SetName(chip, Loc.Plain(label));
        ToolTipService.SetToolTip(chip, label);
        chip.Click += (_, _) =>
        {
            remove();
            Search.Focus(FocusState.Programmatic);
        };
        return chip;
    }

    void Filter_Click(object sender, RoutedEventArgs e)
    {
        var device = new MenuFlyoutSubItem { Text = Loc.S("FilterDevice"), Icon = new FontIcon { Glyph = "\uE772" } };
        device.Items.Add(Choice("device", Loc.S("FilterAllDevices"), _scope.Device is null, () => SetScope(_scope with { Device = null })));
        foreach (var (id, name) in Model.HistoryDevices)
            device.Items.Add(Choice("device", name, _scope.Device == id, () => SetScope(_scope with { Device = id })));
        var date = new MenuFlyoutSubItem { Text = Loc.S("FilterDate"), Icon = new FontIcon { Glyph = "\uE787" } };
        foreach (var days in Enum.GetValues<HistoryDays>())
            date.Items.Add(Choice("date", DaysText(days), _scope.Days == days, days == HistoryDays.Day
                ? () => DispatcherQueue.TryEnqueue(ChooseDay) // once this menu is closed
                : () => SetScope(_scope with { Days = days })));
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight, Items = { device, date } };
        // After a choice the keys are for the list again.
        var before = _scope;
        menu.Closed += (_, _) => { if (_scope != before) Search.Focus(FocusState.Programmatic); };
        menu.ShowAt(FilterButton);

        static RadioMenuFlyoutItem Choice(string group, string text, bool on, Action choose)
        {
            var choice = new RadioMenuFlyoutItem { Text = text, GroupName = group, IsChecked = on };
            choice.Click += (_, _) => choose();
            return choice;
        }
    }

    /// <summary>A calendar in which only the days of the history can be chosen.</summary>
    void ChooseDay()
    {
        var days = Model.HistoryDates;
        if (days.Count == 0) return;
        static DateTimeOffset At(DateOnly day) => new(day.ToDateTime(new TimeOnly(12, 0)));
        static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.LocalDateTime);
        // Whole months, because a calendar leaves out the days beyond its range.
        var (first, last) = (days.Min(), days.Max());
        var calendar = new CalendarView
        {
            MinDate = At(new DateOnly(first.Year, first.Month, 1)), MaxDate = At(new DateOnly(last.Year, last.Month, 1).AddMonths(1).AddDays(-1)),
            SelectionMode = CalendarViewSelectionMode.Single, Style = Themed.Style("CalendarOfSomeDays"),
        };
        calendar.CalendarViewDayItemChanging += (_, e) => { if (!e.InRecycleQueue) e.Item.IsBlackout = !days.Contains(DayOf(e.Item.Date)); };
        AutomationProperties.SetName(calendar, Loc.S("FilterDate"));
        var flyout = new Flyout { Content = calendar, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight };
        if (_scope.Days == HistoryDays.Day && days.Contains(_scope.Day))
        {
            calendar.SelectedDates.Add(At(_scope.Day));
            calendar.SetDisplayDate(At(_scope.Day));
        }
        calendar.SelectedDatesChanged += (_, e) =>
        {
            flyout.Hide();
            // A click on the day that is chosen already takes its mark away, and leaves the filter as it is.
            if (e.AddedDates.Count > 0) SetScope(_scope with { Days = HistoryDays.Day, Day = DayOf(e.AddedDates[0]) });
        };
        flyout.Closed += (_, _) => Search.Focus(FocusState.Programmatic);
        flyout.ShowAt(FilterButton);
    }

    void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        SetScope(HistoryScope.All);
        Filters.SelectedItem = FilterAll;
        Search.Focus(FocusState.Programmatic);
    }

    // ------------------------------------------------------------------ folders for pinned items (DESIGN.md §9.5)

    void Toggle(FolderRow folder)
    {
        // While searching every folder is open.
        if (Searching) return;
        Model.SetFolderOpen(folder.Name, !folder.IsOpen);
        if (RowOf(folder.Name) is { } row) GoTo(row);
    }

    public async void NewFolder(IReadOnlyList<ClipItem> items)
    {
        if (await AskFolderNameAsync("") is not { } name) return;
        Model.MoveTo(items, name);
        EndPicking();
    }

    public async void RenameFolder(string folder)
    {
        if (await AskFolderNameAsync(folder) is { } name) Model.RenameFolder(folder, name);
    }

    async Task<string?> AskFolderNameAsync(string current)
    {
        var box = new TextBox { Text = current, MaxLength = 40, SelectionStart = 0, SelectionLength = current.Length };
        AutomationProperties.SetName(box, Loc.S("FolderName"));
        var dialog = NewDialog(Loc.S("FolderName"), box, Loc.S("Save"));
        dialog.IsPrimaryButtonEnabled = current.Length > 0;
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = GroupRules.FolderName(box.Text).Length > 0;
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        return await AskAsync(dialog) ? GroupRules.FolderName(box.Text) : null;
    }

    ContentDialog NewDialog(string title, object content, string primary) => new()
    {
        XamlRoot = Content.XamlRoot,
        RequestedTheme = ((FrameworkElement)Content).ActualTheme,
        Title = title,
        Content = content,
        PrimaryButtonText = primary,
        CloseButtonText = Loc.S("Cancel"),
        DefaultButton = ContentDialogButton.Primary,
    };

    /// <summary>Shows a dialog, which keeps the history open. True: the user agreed.</summary>
    async Task<bool> AskAsync(ContentDialog dialog)
    {
        if (_keepOpen || Model.IsLocked) return false;
        _keepOpen = true;
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary; }
        finally { _keepOpen = false; }
    }

    // ------------------------------------------------------------------ shortcuts for pinned items (DESIGN.md §9.2)

    public async void SetShortcut(ClipItem item)
    {
        var recorder = new ShortcutRecorder(item);
        var dialog = NewDialog(Loc.S("ShortcutTitle"), recorder.Content, Loc.S("Save"));
        recorder.Attach(dialog);
        if (await AskAsync(dialog) && recorder.Keys is { } keys && !Host.Shortcuts.Set(item, keys)) Model.Show(Loc.S("ShortcutTaken"), NoticeTone.Warning);
        Refresh();
    }

    public void RemoveShortcut(ClipItem item)
    {
        Host.Shortcuts.Remove(item);
        Refresh();
    }

    // ------------------------------------------------------------------ large view (DESIGN.md §9.3)

    public void ViewLarge(ClipItem item)
    {
        if (Model.IsLocked) return;
        List.SelectedItem = item;
        Host.ShowViewer(item, _flat.Select(i => i.Id).ToList());
    }

    /// <summary>The large view went on to another item, or closes.</summary>
    internal void ViewedItem(string id, bool closed)
    {
        if (!IsOpen) return;
        if (_flat.Find(i => i.Ids.Contains(id)) is { } item) SelectRow(item);
        if (!closed) return;
        Activate();
        Native.SetForegroundWindow(WindowHelper.Hwnd(this));
        Search.Focus(FocusState.Programmatic);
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

    /// <summary>1 for the item that was selected first; 0: it is not selected.</summary>
    public int PickNumber(ClipItem item) => (_picks?.FindIndex(item.Ids.Contains) ?? -1) + 1;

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
        if (!Model.CanSelect(item) || PickNumber(item) > 0) return;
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

    /// <summary>The bar in place of the footer, and the marks of the rows that are built.</summary>
    void UpdatePicks()
    {
        ShowBar();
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
            PickFolder.IsEnabled = items.Any(i => i.Pinned || i.CanPin);
            PickQueue.IsEnabled = items.Count is > 0 and <= PasteQueue.MaxItems;
        }
        foreach (var row in BuiltRows) row.ShowPick();
    }

    /// <summary>The selected items are pasted one after another, in the order they were chosen (DESIGN.md §9.1).</summary>
    void PickQueue_Click(object sender, RoutedEventArgs e)
    {
        var items = Picked();
        if (_busy || Model.IsLocked || items.Count == 0) return;
        Host.InOrder.Start(items);
        Hide();
    }

    void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.TopEdgeAlignedRight };
        foreach (var choice in ClipMenu.Folders(Picked())) menu.Items.Add(choice);
        menu.ShowAt(PickFolder);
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

    /// <summary>Without a question: it can be taken back (DESIGN.md §9.9).</summary>
    void DeletePicked()
    {
        var items = Picked();
        if (items.Count == 0 || Model.IsLocked) return;
        EndPicking();
        Model.Delete(items);
        Search.Focus(FocusState.Programmatic);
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
        if (node is not ListViewItem row) return;
        var menu = row.Content switch { ClipItem item => ClipMenu.For(item), FolderRow folder => ClipMenu.For(folder), _ => null };
        if (menu is null) return;
        if (e.TryGetPosition(row, out var pointer)) menu.ShowAt(row, pointer);
        else menu.ShowAt(row);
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
        var (folder, chosen) = FolderPicker(item?.Folder ?? "");
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(box);
        content.Children.Add(new TextBlock { Text = Loc.S("InsertLabel"), FontSize = 12, Style = Themed.Style("TextSecondary"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(PlaceholderButtons(box));
        content.Children.Add(folder);
        // On a small screen or with large text the editor is higher than the history.
        var dialog = NewDialog(Loc.S(item is null ? "NewSnippet" : "Edit"), new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Loc.S("Save"));
        dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        dialog.Opened += (_, _) => box.Focus(FocusState.Programmatic);
        if (!await AskAsync(dialog)) return;
        var text = box.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        var saved = item is null ? Model.SaveSnippet(text, chosen()) : Model.EditSnippet(item, text, chosen());
        if (!saved) Model.Show(Loc.S("TooLarge"), NoticeTone.Warning);
    }

    /// <summary>"Folder" in the editor: none, one of the folders, or a new one with a box for its name (DESIGN.md §9.5).</summary>
    static (FrameworkElement Row, Func<string> Chosen) FolderPicker(string current)
    {
        var folders = Model.Folders;
        if (current.Length > 0 && !folders.Contains(current)) folders.Add(current);
        var choice = new ComboBox { Header = Loc.S("FolderLabel"), HorizontalAlignment = HorizontalAlignment.Stretch };
        choice.Items.Add(Loc.S("FolderNone"));
        foreach (var folder in folders) choice.Items.Add(folder);
        choice.Items.Add(Loc.S("FolderNew"));
        choice.SelectedIndex = folders.IndexOf(current) + 1;
        var name = new TextBox { PlaceholderText = Loc.S("FolderName"), MaxLength = 40, Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(name, Loc.S("FolderName"));
        bool IsNew() => choice.SelectedIndex > folders.Count;
        choice.SelectionChanged += (_, _) =>
        {
            name.Visibility = IsNew() ? Visibility.Visible : Visibility.Collapsed;
            if (IsNew()) name.Focus(FocusState.Programmatic);
        };
        var row = new StackPanel { Spacing = 6 };
        row.Children.Add(choice);
        row.Children.Add(name);
        return (row, () => IsNew() ? name.Text : choice.SelectedIndex > 0 ? folders[choice.SelectedIndex - 1] : "");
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

    /// <summary>The flyout lost focus while a mouse button was down: it stays until the button comes up, so something
    /// dragged from another window can be dropped on it, then closes unless it was used.</summary>
    async Task WatchForDropAsync()
    {
        if (_watchingDrag) return;
        _watchingDrag = true;
        _dropped = false;
        try
        {
            while (Native.MouseButtonDown() && AppWindow.IsVisible) await Task.Delay(80);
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
        else HideUnlessViewing();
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
