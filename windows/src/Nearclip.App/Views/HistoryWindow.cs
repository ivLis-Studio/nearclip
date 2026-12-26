using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.Graphics;

namespace Nearclip.App.Views;

/// <summary>The history, whatever it looks like (DESIGN.md §4.4, §10.4): what shows, what can be done with it, by mouse and with the keyboard, and when it closes. A
/// look only says where everything stands. With App lock on, nothing of the history shows until Windows Hello unlocks it (§7.3).</summary>
public abstract partial class HistoryWindow : Window
{
    private protected static AppHost Host => AppHost.Current;
    private protected static AppModel Model => AppHost.Current.Model;

    // What every look has, wherever it stands.
    private protected Grid _root = null!;
    private protected AutoSuggestBox _search = null!;
    private protected ListView _list = null!;
    private protected EmptyHistory _empty = null!;
    private protected LockedView _locked = null!;
    private protected PickBar _pickBar = null!;
    Button _filterButton = null!;
    ToggleButton _keepButton = null!;
    Panel _chips = null!;
    Panel _pills = null!;
    UIElement _folderLine = null!;
    DropOverlay _dropOverlay = null!;
    Button _backButton = null!;

    /// <summary>What is in the list. It hears of every change of it.</summary>
    ObservableCollection<ClipGroup> _groups = [];
    /// <summary>Everything that can be selected: the items, and the rows of folders.</summary>
    private protected List<object> _rows = [];
    List<ClipItem> _flat = [];
    /// <summary>What the rows are made of, how many of them there may be, and whether there is more than that.</summary>
    IHistoryItems _items = new FoundItems([]);
    int _room = HistoryList.FirstRoom;
    bool _hasMore, _makesMore;
    /// <summary>The rows do not show yet what is wanted, because it is still being looked for.</summary>
    bool _isStale;
    /// <summary>The next rows begin at the top.</summary>
    bool _startsOver;
    /// <summary>Counts what was asked for: only the last answer shows.</summary>
    int _turn;
    bool _isUp;
    /// <summary>Something was chosen. The window closes by itself.</summary>
    bool _busy;
    DateTime _shownAt;
    /// <summary>Windows Hello, the snippet editor or a question is up: the history stays, also without the keys.</summary>
    private protected bool _keepOpen;

    private protected HistoryWindow(bool hasFrame)
    {
        Title = "Nearclip";
        WindowHelper.MakePopup(this, hasFrame);
        WindowHelper.SetIcon(this);
        AppWindow.Closing += (_, e) => { e.Cancel = true; Hide(); };
        Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) LoseKeys(); };
    }

    /// <summary>The parts of the look are there: they show the history from now on.</summary>
    /// <param name="chips">For the filters by kind, device and date that are on.</param>
    /// <param name="pills">For the buttons of the folders.</param>
    /// <param name="folderLine">Has them in it, and only shows when there are some.</param>
    /// <param name="keepButton">Has the window stay open.</param>
    /// <param name="backButton">From what was copied around an item to what had been found.</param>
    private protected void Use(Grid root, AutoSuggestBox search, Button filterButton, Panel chips, Panel pills, UIElement folderLine, ListView list, EmptyHistory empty,
        LockedView locked, PickBar pickBar, DropOverlay dropOverlay, ToggleButton keepButton, Button settingsButton, Button moreButton, Button backButton)
    {
        (_root, _search, _filterButton, _chips, _pills, _folderLine, _list, _keepButton) = (root, search, filterButton, chips, pills, folderLine, list, keepButton);
        (_empty, _locked, _pickBar, _dropOverlay, _backButton) = (empty, locked, pickBar, dropOverlay, backButton);
        root.PreviewKeyDown += Root_PreviewKeyDown;
        root.PreviewKeyUp += Root_PreviewKeyUp;
        root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => StopChoosing()), handledEventsToo: true);
        search.Loaded += (_, _) =>
        {
            FollowSearch();
            // Right after the start the window can open before anything in it is able to have the cursor.
            if (IsOpen) PutCursor();
        };
        filterButton.Click += (_, _) => ShowFilters();
        keepButton.Checked += (_, _) => ShowPin();
        keepButton.Unchecked += (_, _) => ShowPin();
        // With the dot on it, it is about the new version (DESIGN.md §12.3).
        settingsButton.Click += (_, _) => Leave(() => Host.ShowSettings(Host.Updates.New is null ? "window" : "general"));
        NewsDot.Follow(settingsButton, Loc.S("SettingsTitle"));
        moreButton.Flyout = _menu;
        FillMenu();
        foreach (var (button, name) in new (ButtonBase, string)[] { (filterButton, "FilterButton"), (keepButton, "KeepOpen"), (moreButton, "More") })
            Name(button, Loc.S(name));
        MakeBackButton();
        list.ItemClick += List_ItemClick;
        list.AddHandler(UIElement.TappedEvent, new TappedEventHandler(List_Tapped), handledEventsToo: true);
        list.ContextRequested += List_ContextRequested;
        list.ContainerContentChanging += FollowRows;
        // An empty row that stands in for one that is not made yet has no height. The list guessed its length with those too, and moved away under what was in view.
        list.ShowsScrollingPlaceholders = false;
        empty.Attach(this);
        pickBar.Attach(this);
        locked.Unlock += Unlock;
        root.Children.Add(_workshop);
        TakeDrops();
        Model.Changed += OnModelChanged;
        StartOver();

        void ShowPin() => ((FontIcon)keepButton.Content).Glyph = StaysOpen ? "\uE842" : "\uE718";
    }

    private protected static void Name(FrameworkElement button, string name)
    {
        AutomationProperties.SetName(button, Loc.Plain(name));
        ToolTipService.SetToolTip(button, name);
    }

    /// <summary>A button that takes something back says which keys do the same.</summary>
    private protected static void NameUndo(Button button)
    {
        AutomationProperties.SetAcceleratorKey(button, "Ctrl+Z");
        ToolTipService.SetToolTip(button, "Ctrl+Z");
    }

    /// <summary>When Nearclip quits, this window can be closed for good while the large view still has to do with it.</summary>
    public bool IsOpen => _isUp && AppWindow is { IsVisible: true };

    /// <summary>It has the keys, and neither the large view nor another app.</summary>
    bool IsInFront => IsOpen && Native.GetForegroundWindow() == WindowHelper.Hwnd(this);

    /// <summary>All windows that belong to it.</summary>
    internal virtual IEnumerable<Window> Windows => [this];

    /// <summary>Where it stands, or is about to.</summary>
    internal virtual RectInt32 Area => WindowHelper.AreaOf(this);

    // ------------------------------------------------------------------ what a look does its own way

    /// <summary>The items stand next to each other, and not below each other.</summary>
    internal virtual bool IsRow => false;

    /// <summary>The rows for these items, in the order of the look.</summary>
    private protected abstract HistoryList Arrange(IHistoryItems items, int room);

    /// <summary>Gives the list other rows. From now on it follows what changes in them.</summary>
    private protected virtual void ShowRows(ObservableCollection<ClipGroup> groups) => _list.ItemsSource = groups[0];

    /// <summary>What there is to say besides the items: the state of the connection, a notice, a deletion that can be taken back.</summary>
    private protected abstract void ShowNews();

    /// <summary>Everything of the history, or nothing of it.</summary>
    private protected abstract void ShowContent(bool shows);

    /// <param name="icon">Where the icon in the notification area is, if that is known.</param>
    private protected abstract void ComeAtIcon(Native.RECT? icon);

    private protected abstract void Come();

    /// <summary>The window goes. <see cref="Forget"/> comes when nobody sees it any more.</summary>
    private protected abstract Task GoAsync();

    /// <summary>An image that is on its way from another device, and how far it is. Null: there is none any more.</summary>
    internal virtual void ShowTransfer(IncomingTransfer? transfer) { }

    // ------------------------------------------------------------------ opening and closing

    /// <summary>Neither a click elsewhere nor choosing something closes the window (DESIGN.md §11.6). The next time it opens this is off again.</summary>
    internal bool StaysOpen => _keepButton.IsChecked == true;

    /// <summary>A click on the icon in the notification area: opens or closes the history.</summary>
    internal void Toggle(Native.RECT? icon)
    {
        if (IsOpen) Hide();
        else ComeAtIcon(icon);
    }

    /// <summary>The shortcut would close it. When it stays open and the keys are elsewhere, it gets them back first.</summary>
    internal bool ClosesNext => IsOpen && (!StaysOpen || Host.ShowsHistory(Native.GetForegroundWindow()));

    /// <summary>The shortcut: opens or closes the history on the screen the user is on.</summary>
    public void Toggle()
    {
        if (ClosesNext) Hide();
        else if (IsOpen) TakeKeys();
        else Come();
    }

    /// <summary>Before the window shows: the history from its beginning, whatever the last visit was about.</summary>
    private protected void Prepare()
    {
        _isUp = true;
        _keepButton.IsChecked = false;
        _search.Text = "";
        _query = "";
        Model.HistoryShown(this);
        ApplyLock();
        MarkChoice();
        StartOver();
    }

    private protected void Appear()
    {
        _shownAt = DateTime.UtcNow;
        AppWindow.Show();
        TakeKeys();
        Host.HistoryMoved();
    }

    /// <summary>The keys are for the history, and what is typed for its search, or for what is asked.</summary>
    internal void TakeKeys()
    {
        Activate();
        Native.SetForegroundWindow(WindowHelper.Hwnd(this));
        PutCursor();
    }

    void PutCursor()
    {
        if (_dialog is { } dialog) dialog.TakeFocus();
        else if (Model.IsLocked) _locked.TakeFocus();
        else _search.Focus(FocusState.Programmatic);
    }

    /// <summary>The last time that the window went. Until this ends something of it can still be seen.</summary>
    Task _going = Task.CompletedTask;

    public void Hide()
    {
        if (!IsOpen) return;
        _isUp = _draggingOut = _escIsSpent = _willChoose = false;
        // Changes of keywords are saved, and what is still in the field counts too.
        _keywords?.Add();
        // Only a draft waits for the next time. With App lock on there must be nothing to read in it then.
        if (_dialog is { IsDraft: false } || Model.Settings.AppLock) _dialog?.Close();
        _waiting.Clear();
        Model.HistoryHidden(this);
        _going = GoAsync();
        Host.HistoryMoved();
    }

    /// <summary>The app in front goes on, with the keys. The window closes, unless it stays open.</summary>
    void StepAside()
    {
        if (!StaysOpen)
        {
            Hide();
            return;
        }
        EndPicking();
        Native.SetForegroundWindow(FrontApp.Window);
    }

    /// <summary>What was for this visit only.</summary>
    private protected void Forget()
    {
        _dropOverlay.Visibility = Visibility.Collapsed;
        EndPicking();
        SetScope(HistoryScope.All);
        ShowOnly(HistoryFilter.All);
    }

    /// <summary>Closes the history for something else of Nearclip.</summary>
    private protected void Leave(Action then)
    {
        Hide();
        then();
    }

    /// <summary>The user turned to something else.</summary>
    void LoseKeys()
    {
        if (!IsOpen || DateTime.UtcNow - _shownAt <= TimeSpan.FromMilliseconds(300)) return;
        StopChoosing();
        if (StaysOpen || _keepOpen || _busy || _draggingOut) return;
        // A press outside may start dragging something onto the history: wait for the button to come up.
        if (Native.MouseButtonDown()) _ = WatchForDropAsync();
        // The large view of an item belongs to it.
        else if (Host.IsViewing) DispatcherQueue.TryEnqueue(HideUnlessViewing);
        else Hide();
    }

    /// <summary>The history or the large view lost the focus: to the other one, or to another app.</summary>
    internal void HideUnlessViewing()
    {
        if (StaysOpen || _keepOpen || _busy || Host.ShowsHistory(Native.GetForegroundWindow())) return;
        Hide();
    }

    // ------------------------------------------------------------------ app lock (DESIGN.md §7.3)

    void ApplyLock()
    {
        var isLocked = Model.IsLocked;
        _locked.Visibility = isLocked ? Visibility.Visible : Visibility.Collapsed;
        ShowContent(!isLocked);
        if (isLocked) EndPicking();
    }

    async void Unlock()
    {
        _keepOpen = true;
        try
        {
            if (!await Model.UnlockAsync(WindowHelper.Hwnd(this))) return;
        }
        finally { _keepOpen = false; }
        ApplyLock();
        StartOver();
        TakeKeys();
    }

    // ------------------------------------------------------------------ content

    void OnModelChanged(ModelChange change)
    {
        // What nobody sees is brought up to date when it opens.
        if (Host.History != this || !_isUp) return;
        if (change == ModelChange.ImageText)
        {
            // One image after the other is being read: only a search can find something else now.
            if (Searching) Refresh(isChanged: false);
            return;
        }
        if (change == ModelChange.Folders)
        {
            Show(startOver: false);
            return;
        }
        var devices = (change & (ModelChange.Members | ModelChange.Online)) != 0;
        if (change.HasFlag(ModelChange.History) || (devices && _rows.Count == 0)) Refresh();
        else
        {
            // The rows stay when a device comes or goes, as an open menu belongs to one of them.
            if (devices) foreach (var view in Views) view.ShowDevices();
            UpdateMenu();
            ShowNews();
        }
        if (change.HasFlag(ModelChange.Settings)) ApplyLock();
    }

    /// <summary>Other items are to show, from the top and with the first one selected.</summary>
    private protected void StartOver()
    {
        if (_isAsking) return;
        (_room, _around, _leadsTo, _startsOver) = (HistoryList.FirstRoom, null, null, true);
        Refresh();
    }

    /// <summary>Has the list show what is wanted now: at once, or when it was found in the background (DESIGN.md §10.2, §11.2). It keeps its place, its selection and the focus
    /// unless it starts over.</summary>
    /// <param name="isChanged">False: until then the rows are not wrong.</param>
    private protected async void Refresh(bool isChanged = true)
    {
        _isStale |= isChanged;
        // The row that is being dragged stays, or Windows would not say what became of it.
        if (_draggingOut) return;
        ShowFolders();
        var turn = ++_turn;
        if (await Model.FindAsync(new HistoryQuestion(Filter, _query, _scope, ChosenFolder)) is not { } items || turn != _turn || _draggingOut) return;
        _items = items;
        Show(_startsOver);
        (_isStale, _startsOver) = (false, false);
        while (!_isStale && _waiting.TryDequeue(out var act)) act();
    }

    void Show(bool startOver)
    {
        var selected = startOver ? null : _list.SelectedItem;
        var place = selected is null ? -1 : _rows.IndexOf(selected);
        // A row that takes the focus brings the history to the front, so this is only for when it is there. The large view may be instead.
        var focus = startOver || !IsInFront ? FocusState.Unfocused : (FocusManager.GetFocusedElement(Content.XamlRoot) as ListViewItem)?.FocusState ?? FocusState.Unfocused;
        Fill(startOver);
        var goal = startOver && _leadsTo is { } id ? _flat.Find(i => i.Ids.Contains(id)) : null;
        if (startOver) _leadsTo = null;
        // A row that is gone leaves its place to the next one.
        _list.SelectedItem = goal ?? Again(selected) ?? (place >= 0 && _rows.Count > 0 ? _rows[Math.Min(place, _rows.Count - 1)] : FirstRow);
        _backButton.Visibility = _around is null ? Visibility.Collapsed : Visibility.Visible;
        ShowWhetherEmpty();
        UpdateMenu();
        UpdatePicks();
        if (focus != FocusState.Unfocused) FocusSelected(focus);
        if (goal is not null) _ = ShowInMiddleAsync(goal);

        // What a row of the list before is now.
        object? Again(object? row) => row switch
        {
            ClipItem item => _flat.Find(i => i.Key == item.Key),
            FolderRow folder => RowOf(folder.Name),
            _ => null,
        };
    }

    /// <summary>Makes the rows: all of them when the list starts over, and otherwise only those that are other ones now (DESIGN.md §11.2).</summary>
    void Fill(bool startOver)
    {
        var list = Arrange(_items, _room);
        if (startOver) ShowRows(_groups = new(list.Groups));
        else
        {
            // At its beginning the list shows what comes first. Further down it stays with the rows that are in view.
            if (_list.ItemsPanelRoot is ItemsStackPanel panel)
                panel.ItemsUpdatingScrollMode = Scroller is { } scroller && OffsetOf(scroller) > 0 ? ItemsUpdatingScrollMode.KeepItemsInView : ItemsUpdatingScrollMode.KeepScrollOffset;
            HistoryList.Exchange(_groups, list.Groups);
        }
        _hasMore = list.HasMore;
        _rows = _groups.SelectMany(group => group).ToList();
        _flat = _rows.OfType<ClipItem>().ToList();
    }

    /// <summary>A row is built, or given up for another one.</summary>
    void FollowRows(ListViewBase sender, ContainerContentChangingEventArgs e)
    {
        if (!e.ItemContainer.CanDrag) LetDrag(e.ItemContainer);
        // The same item once more in the same view would count as no change, although its place can be another one.
        if (e.InRecycleQueue)
        {
            if (e.ItemContainer.ContentTemplateRoot is IClipView view) view.Item = null;
        }
        // Not in the middle of the layout.
        else if (_hasMore && !_makesMore && e.ItemIndex >= _rows.Count - HistoryList.NearEnd) _makesMore = DispatcherQueue.TryEnqueue(MakeMore);
    }

    /// <summary>The end of the rows is near, and there is more.</summary>
    void MakeMore()
    {
        _makesMore = false;
        if (!_hasMore || _draggingOut) return;
        _room += HistoryList.MoreRoom;
        Fill(startOver: false);
    }

    private protected virtual void ShowWhetherEmpty()
    {
        var isEmpty = _rows.Count == 0;
        _list.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        _empty.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        var isScoped = _scope != HistoryScope.All;
        var isFiltered = Searching || Filter != HistoryFilter.All || isScoped;
        _empty.Show(isFiltered, offersDevice: !isFiltered && !Model.OtherMembers.Any(), offersSnippet: OffersSnippet && !Searching && !isScoped, offersAll: isScoped);
    }

    object? FirstRow => _flat.FirstOrDefault() ?? _rows.FirstOrDefault();

    FolderRow? RowOf(string folder) => _rows.OfType<FolderRow>().FirstOrDefault(f => f.Name == folder);

    /// <summary>The items that are built: those in view and some around them.</summary>
    private protected IEnumerable<IClipView> Views
    {
        get
        {
            if (_list.ItemsPanelRoot is not ItemsStackPanel panel) yield break;
            for (var i = Math.Max(0, panel.FirstCacheIndex); i <= panel.LastCacheIndex; i++)
                if (_list.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: IClipView view }) yield return view;
        }
    }

    /// <summary>The part of the list that scrolls. Null until the list has been shown.</summary>
    private protected ScrollViewer? Scroller => Tree.Around(_list.ItemsPanelRoot).OfType<ScrollViewer>().FirstOrDefault();

    double OffsetOf(ScrollViewer scroller) => IsRow ? scroller.HorizontalOffset : scroller.VerticalOffset;

    /// <summary>The item is in the middle of the list, and lit up for a moment. A list guesses how large the rows are that it has never made. So the item comes into view at the far edge:
    /// then the rows before it are there, and the rest of the way goes on to those behind it. It begins with the next frame, as the list forgets what it is told while it still moves.</summary>
    async Task ShowInMiddleAsync(ClipItem item)
    {
        var (turn, isLit) = (_turn, false);
        _list.ScrollIntoView(item);
        // Most of the time the second look finds it in its place.
        for (var look = 0; look < 6; look++)
        {
            await Motion.DrawnAsync();
            if (turn != _turn || Scroller is not { } scroller) return;
            // It can be about to be made again.
            if (_list.ContainerFromItem(item) is not ListViewItem { ActualHeight: > 0 } row) continue;
            if (!isLit) (row.ContentTemplateRoot as IClipView)?.Glow();
            isLit = true;
            var begin = row.TransformToVisual(scroller).TransformPoint(default);
            var (left, most) = IsRow ? (begin.X - (scroller.ViewportWidth - row.ActualWidth) / 2, scroller.ScrollableWidth) :
                (begin.Y - (scroller.ViewportHeight - row.ActualHeight) / 2, scroller.ScrollableHeight);
            var to = Math.Clamp(OffsetOf(scroller) + left, 0, most);
            if (Math.Abs(to - OffsetOf(scroller)) < 1) return;
            scroller.ChangeView(IsRow ? to : null, IsRow ? null : to, null, disableAnimation: true);
        }
    }

    /// <summary>The row that had the focus is a new one now, or gone.</summary>
    void FocusSelected(FocusState state)
    {
        _list.UpdateLayout();
        if (_list.SelectedItem is { } row && _list.ContainerFromItem(row) is ListViewItem container) container.Focus(state);
        else _search.Focus(FocusState.Programmatic);
    }

    // ------------------------------------------------------------------ the selected row

    void Move(int delta)
    {
        if (_rows.Count == 0) return;
        var i = _list.SelectedItem is { } current ? _rows.IndexOf(current) : -1;
        // The next ones are there before the keys get to them.
        if (i + delta > _rows.Count - HistoryList.NearEnd) MakeMore();
        GoTo(_rows[Math.Clamp(i + delta, 0, _rows.Count - 1)]);
    }

    private protected void SelectRow(object row)
    {
        _list.SelectedItem = row;
        BringIntoView(row);
    }

    private protected virtual void BringIntoView(object row) => _list.ScrollIntoView(row);

    /// <param name="more">What there is to say besides its name.</param>
    void GoTo(object row, string more = "")
    {
        SelectRow(row);
        // The focus stays in the search box while the keys move the selection, so screen readers would not hear which row it is.
        _list.UpdateLayout();
        if (_list.ContainerFromItem(row) is ListViewItem { ContentTemplateRoot: { } view }) Narration.Say(_list, AutomationProperties.GetName(view) + more);
    }

    // ------------------------------------------------------------------ the menu in the corner

    readonly MenuFlyout _menu = new() { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight };
    MenuFlyoutItem _files = null!, _resume = null!;
    MenuFlyoutSubItem _pause = null!;

    void FillMenu()
    {
        Add("AddDevice_Ellipsis", "\uE710", AddDevice);
        // One of the two shows (DESIGN.md §8.4).
        _pause = new MenuFlyoutSubItem { Text = Loc.S("PauseSyncing"), Icon = new FontIcon { Glyph = "\uE769" } };
        foreach (var choice in PauseChoices()) _pause.Items.Add(choice);
        _menu.Items.Add(_pause);
        _resume = Add("Resume", "\uE768", ResumeSyncing);
        _menu.Items.Add(new MenuFlyoutSeparator());
        _files = Add("Files_Title", "\uE8CB", () => Leave(Host.ShowTransfers));
        Add("Settings_Ellipsis", "\uE713", () => Leave(() => Host.ShowSettings()));
        Add("Quit", "\uE7E8", Host.Quit);

        MenuFlyoutItem Add(string text, string glyph, Action click)
        {
            var entry = new MenuFlyoutItem { Text = Loc.S(text), Icon = new FontIcon { Glyph = glyph } };
            entry.Click += (_, _) => click();
            _menu.Items.Add(entry);
            return entry;
        }
    }

    void UpdateMenu()
    {
        var offers = Model.FileTransfers.Count(t => t.Status == "offered");
        _files.Text = offers == 0 ? Loc.S("Files_Title") : Loc.F("Files_TitleCount", offers);
        _pause.Visibility = Model.Settings.Paused ? Visibility.Collapsed : Visibility.Visible;
        _resume.Visibility = Model.Settings.Paused ? Visibility.Visible : Visibility.Collapsed;
    }

    private protected static IEnumerable<MenuFlyoutItem> PauseChoices()
    {
        foreach (var (text, time) in AppModel.PauseChoices)
        {
            var choice = new MenuFlyoutItem { Text = text };
            choice.Click += (_, _) => Model.PauseFor(time);
            yield return choice;
        }
    }

    private protected void ResumeSyncing()
    {
        Model.SetPaused(false);
        // The button is gone with that.
        _search.Focus(FocusState.Programmatic);
    }

    internal void AddDevice() => Leave(Host.ShowAddDevice);

    // ------------------------------------------------------------------ large view (DESIGN.md §9.3)

    public void ViewLarge(ClipItem item)
    {
        if (Model.IsLocked) return;
        _list.SelectedItem = item;
        // Also the items that have no row yet.
        Host.ShowViewer(item, Arrange(_items, int.MaxValue).Items.Select(i => i.Id).ToList());
    }

    /// <summary>The large view went on to another item, or closes.</summary>
    internal void ViewedItem(string id, bool closed)
    {
        if (!IsOpen) return;
        if (!_flat.Exists(i => i.Ids.Contains(id))) MakeMore();
        if (_flat.Find(i => i.Ids.Contains(id)) is { } item) SelectRow(item);
        // What was chosen there closes the history as well, and the keys are for the app in front.
        if (closed && !_busy) TakeKeys();
    }
}
