using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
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
    Panel _chips = null!;
    DropOverlay _dropOverlay = null!;

    /// <summary>Everything that can be selected: the items, and the rows of folders.</summary>
    private protected List<object> _rows = [];
    List<ClipItem> _flat = [];
    /// <summary>The rows do not show yet what is wanted, because the search is still looking.</summary>
    bool _isStale;
    /// <summary>The next rows begin at the top.</summary>
    bool _startsOver;
    /// <summary>The app in front, which gets the keys when the history is through with them.</summary>
    private protected IntPtr _front;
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
    /// <param name="chips">For the filters by device and date that are on.</param>
    private protected void Use(Grid root, AutoSuggestBox search, Button filterButton, Panel chips, ListView list, EmptyHistory empty, LockedView locked, PickBar pickBar,
        DropOverlay dropOverlay, Button settingsButton, Button moreButton)
    {
        (_root, _search, _filterButton, _chips, _list) = (root, search, filterButton, chips, list);
        (_empty, _locked, _pickBar, _dropOverlay) = (empty, locked, pickBar, dropOverlay);
        root.PreviewKeyDown += Root_PreviewKeyDown;
        search.Loaded += (_, _) => FollowSearch();
        filterButton.Click += (_, _) => ShowFilters();
        settingsButton.Click += (_, _) => Leave(() => Host.ShowSettings("window"));
        moreButton.Flyout = _menu;
        FillMenu();
        foreach (var (button, name) in new[] { (filterButton, "FilterButton"), (settingsButton, "SettingsTitle"), (moreButton, "More") }) Name(button, Loc.S(name));
        list.ItemClick += List_ItemClick;
        list.AddHandler(UIElement.TappedEvent, new TappedEventHandler(List_Tapped), handledEventsToo: true);
        list.ContextRequested += List_ContextRequested;
        empty.Attach(this);
        pickBar.Attach(this);
        locked.Unlock += Unlock;
        TakeDrops();
        Model.Changed += OnModelChanged;
        Refresh();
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

    /// <summary>All windows that belong to it.</summary>
    internal virtual IEnumerable<Window> Windows => [this];

    /// <summary>Where it stands, or is about to.</summary>
    internal virtual RectInt32 Area => WindowHelper.AreaOf(this);

    // ------------------------------------------------------------------ what a look does its own way

    /// <summary>The items stand next to each other, and not below each other.</summary>
    internal virtual bool IsRow => false;

    /// <summary>Puts the items into the list.</summary>
    /// <returns>Everything in it that can be selected.</returns>
    private protected abstract List<object> Fill(List<ClipItem> items);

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

    /// <summary>A click on the icon in the notification area: opens or closes the history.</summary>
    internal void Toggle(Native.RECT? icon) => Toggle(() => ComeAtIcon(icon));

    /// <summary>The shortcut: opens or closes the history on the screen the user is on.</summary>
    public void Toggle() => Toggle(Come);

    void Toggle(Action come)
    {
        if (IsOpen)
        {
            Hide();
            return;
        }
        _front = FrontApp.Window;
        come();
    }

    /// <summary>Before the window shows: the history from its beginning, whatever the last visit was about.</summary>
    private protected void Prepare()
    {
        _isUp = true;
        _search.Text = "";
        _query = "";
        Model.HistoryShown(this);
        ApplyLock();
        Refresh(startOver: true);
    }

    private protected void Appear()
    {
        _shownAt = DateTime.UtcNow;
        AppWindow.Show();
        TakeKeys();
        Host.HistoryMoved();
    }

    /// <summary>The keys are for the history, and what is typed for its search, or for what is asked.</summary>
    private protected void TakeKeys()
    {
        Activate();
        Native.SetForegroundWindow(WindowHelper.Hwnd(this));
        if (_dialog is { } dialog) dialog.TakeFocus();
        else if (Model.IsLocked) _locked.TakeFocus();
        else _search.Focus(FocusState.Programmatic);
    }

    /// <summary>The last time that the window went. Until this ends something of it can still be seen.</summary>
    Task _going = Task.CompletedTask;

    public void Hide()
    {
        if (!IsOpen) return;
        _isUp = _draggingOut = false;
        // Changes of keywords are saved, and what is still in the field counts too.
        _keywords?.Add();
        // Only a draft waits for the next time. With App lock on there must be nothing to read in it then.
        if (_dialog is { IsDraft: false } || Model.Settings.AppLock) _dialog?.Close();
        _waiting.Clear();
        Model.HistoryHidden(this);
        _going = GoAsync();
        Host.HistoryMoved();
    }

    /// <summary>What was for this visit only.</summary>
    private protected void Forget()
    {
        _dropOverlay.Visibility = Visibility.Collapsed;
        EndPicking();
        SetScope(HistoryScope.All);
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
        if (!IsOpen || _keepOpen || _busy || _draggingOut || DateTime.UtcNow - _shownAt <= TimeSpan.FromMilliseconds(300)) return;
        // A press outside may start dragging something onto the history: wait for the button to come up.
        if (Native.MouseButtonDown()) _ = WatchForDropAsync();
        // The large view of an item belongs to it.
        else if (Host.IsViewing) DispatcherQueue.TryEnqueue(HideUnlessViewing);
        else Hide();
    }

    /// <summary>The history or the large view lost the focus: to the other one, or to another app.</summary>
    internal void HideUnlessViewing()
    {
        if (_keepOpen || _busy || Host.ShowsHistory(Native.GetForegroundWindow())) return;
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
        Refresh(startOver: true);
        TakeKeys();
    }

    // ------------------------------------------------------------------ content

    void OnModelChanged(ModelChange change)
    {
        // The look that is not in use is brought up to date when it opens.
        if (Host.History != this) return;
        if (change == ModelChange.ImageText)
        {
            // One image after the other is being read: the list is only built again when a search finds something else.
            if (Searching) Refresh(isChanged: false);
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

    /// <summary>Builds the list anew: at once, or when a search is through with what is new to it (DESIGN.md §10.2).</summary>
    /// <param name="startOver">From the top with the first item selected, when the history opens or other items are to show. Otherwise the
    /// list keeps its place, its selection and the focus.</param>
    /// <param name="isChanged">False: the rows only change when the search finds other items.</param>
    private protected async void Refresh(bool startOver = false, bool isChanged = true)
    {
        _startsOver |= startOver;
        _isStale |= isChanged;
        // The row that is being dragged stays, or Windows would not say what became of it.
        if (_draggingOut) return;
        if (await ItemsAsync() is not { } items) return;
        if (_isStale || !items.ToHashSet().SetEquals(_flat)) Show(items, _startsOver);
        (_isStale, _startsOver) = (false, false);
        while (!_isStale && _waiting.TryDequeue(out var press)) Do(press);
    }

    /// <summary>The items to show; null: they were wanted once more meanwhile.</summary>
    private protected virtual Task<List<ClipItem>?> ItemsAsync() => Model.ItemsAsync(Filter, _query, _scope);

    void Show(List<ClipItem> items, bool startOver)
    {
        var before = _rows;
        var selected = startOver ? null : _list.SelectedItem;
        var place = startOver || !IsOpen ? null : Place();
        // A row that takes the focus brings the history to the front, so this is only for when it is there. The large view may be instead.
        var isInFront = IsOpen && Native.GetForegroundWindow() == WindowHelper.Hwnd(this);
        var focus = startOver || !isInFront ? FocusState.Unfocused : (FocusManager.GetFocusedElement(Content.XamlRoot) as ListViewItem)?.FocusState ?? FocusState.Unfocused;
        _rows = Fill(items);
        _flat = _rows.OfType<ClipItem>().ToList();
        for (var i = 0; i < _flat.Count; i++) _flat[i].Index = i;
        _list.SelectedItem = Again(selected) ?? FirstRow;
        // A row that is gone leaves its place to the next one.
        if (place is { } at && before.Skip(at.Row).Select(Again).FirstOrDefault(r => r is not null) is { } first) PutBack(first, at.Offset);
        ShowWhetherEmpty();
        UpdateMenu();
        ShowNews();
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

    /// <summary>The number of the first row that shows, and where it begins. Null at the beginning of the list.</summary>
    (int Row, double Offset)? Place()
    {
        if (Scroller is not { } scroller || OffsetOf(scroller) <= 0 || _list.ItemsPanelRoot is not ItemsStackPanel { FirstVisibleIndex: >= 0 and var at } ||
            _list.ContainerFromIndex(at) is not ListViewItem { Content: { } content } container || _rows.IndexOf(content) is not (>= 0 and var row)) return null;
        return (row, Begin(container, scroller));
    }

    double OffsetOf(ScrollViewer scroller) => IsRow ? scroller.HorizontalOffset : scroller.VerticalOffset;

    double Begin(UIElement row, ScrollViewer scroller) => row.TransformToVisual(scroller).TransformPoint(default) is var point && IsRow ? point.X : point.Y;

    /// <summary>A new list starts at its beginning. This has a row begin where it did before.</summary>
    void PutBack(object row, double offset)
    {
        _list.ScrollIntoView(row, ScrollIntoViewAlignment.Leading);
        _list.UpdateLayout();
        if (Scroller is not { } scroller || _list.ContainerFromItem(row) is not ListViewItem container) return;
        var to = OffsetOf(scroller) + Begin(container, scroller) - offset;
        scroller.ChangeView(IsRow ? to : null, IsRow ? null : to, null, disableAnimation: true);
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
        GoTo(_rows[Math.Clamp(i + delta, 0, _rows.Count - 1)]);
    }

    private protected void SelectRow(object row)
    {
        _list.SelectedItem = row;
        BringIntoView(row);
    }

    private protected virtual void BringIntoView(object row) => _list.ScrollIntoView(row);

    void GoTo(object row)
    {
        SelectRow(row);
        // The focus stays in the search box while the keys move the selection, so screen readers would not hear which row it is.
        _list.UpdateLayout();
        if (_list.ContainerFromItem(row) is ListViewItem { ContentTemplateRoot: { } view }) Narration.Say(_list, AutomationProperties.GetName(view));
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
        Add("Settings_Ellipsis", "\uE713", () => Leave(() => Host.ShowSettings("general")));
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
        Host.ShowViewer(item, _flat.Select(i => i.Id).ToList());
    }

    /// <summary>The large view went on to another item, or closes.</summary>
    internal void ViewedItem(string id, bool closed)
    {
        if (!IsOpen) return;
        if (_flat.Find(i => i.Ids.Contains(id)) is { } item) SelectRow(item);
        // What was chosen there closes the history as well, and the keys are for the app in front.
        if (closed && !_busy) TakeKeys();
    }
}
