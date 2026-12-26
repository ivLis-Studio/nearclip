using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.Graphics;
using Windows.System;

namespace Nearclip.App.Views;

/// <summary>The history along the bottom of the screen (DESIGN.md §10.4): search, filters and folders above one row of cards. The window is as large as what shows
/// of it, so everything around it belongs to the programs there. It comes up from behind the taskbar.</summary>
public sealed partial class BarWindow : HistoryWindow
{
    /// <summary>How high the row can be, how high it is with cards of one line, and where it changes to them.</summary>
    const double LeastHeight = 280, MostHeight = 440, LowHeight = 140, Turn = 216;
    /// <summary>On a small screen something has to be left of the program that the user is in.</summary>
    const double MostOfScreen = 0.75;

    readonly IntPtr _window;
    readonly ArrivingCard _arriving = new();

    static AppSettings Settings => AppHost.Current.Settings;

    internal override bool IsRow => true;

    internal override IEnumerable<Window> Windows => [this, _dialogs];

    public BarWindow() : base(hasFrame: false)
    {
        InitializeComponent();
        _window = WindowHelper.Hwnd(this);
        WindowHelper.SeeThrough(this);
        WindowHelper.AddShadow(this);
        Picks.IsWide = true;
        Earlier.MakeLow();
        Earlier.Used += () => Search.Focus(FocusState.Programmatic);
        Middle.ButtonWords = SnippetWords;
        Name(SnippetButton, Loc.S("NewSnippet"));
        NameUndo(UndoButton);
        NameUndo(TakeBackButton);
        foreach (var kind in Kinds) ToolTipService.SetToolTip(kind, Loc.S("KeysFilter") + " (Ctrl+PageUp, Ctrl+PageDown)");
        Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) DispatcherQueue.TryEnqueue(AskFirst); };
        KeepFocusIn(KeywordLine);
        FollowEdge();
        ShowSize();
        Use(Root, Search, FilterButton, Chips, List, Empty, Locked, Picks, DropArea, KeepOpenButton, SettingsButton, MoreButton, AroundBackButton);
    }

    // ------------------------------------------------------------------ its place

    /// <summary>The part of the screen it stands in.</summary>
    Native.RECT _place;
    /// <summary>The end of the screen, and whether another one begins there.</summary>
    (int Y, bool IsScreen) _below;
    double _scale = 1, _growth = 1;

    internal override RectInt32 Area
    {
        get
        {
            var height = (Settings.SmallCards ? LowHeight : Math.Clamp(Settings.BarHeight, LeastHeight, MostHeight)) * _growth * _scale;
            var h = (int)Math.Min(height, _place.Height * MostOfScreen);
            return new RectInt32(_place.Left, _place.Bottom - h, _place.Width, h);
        }
    }

    /// <summary>The whole width of the screen with the mouse, above the taskbar. A program that has all of the screen covers that, and the row is at the very
    /// bottom.</summary>
    void FindPlace()
    {
        Native.GetCursorPos(out var pointer);
        var screen = Native.MonitorInfoFor(pointer);
        var all = screen.rcMonitor;
        var app = FrontApp.Window;
        var isCovered = Native.GetWindowRect(app, out var front) && front.Left <= all.Left && front.Top <= all.Top && front.Right >= all.Right && front.Bottom >= all.Bottom &&
            Native.ClassOf(app) is not ("Progman" or "WorkerW");
        _place = isCovered ? all : screen.rcWork;
        var under = all with { Top = all.Bottom, Bottom = all.Bottom + all.Height / 2 };
        _below = (all.Bottom, Native.MonitorFromRect(ref under, Native.MONITOR_DEFAULTTONULL) != IntPtr.Zero);
        WindowHelper.MoveToScreen(this, _place);
        (_scale, _growth) = (WindowHelper.Scale(this), WindowHelper.Growth);
    }

    /// <summary>It comes up from behind the taskbar of its screen, and goes back there.</summary>
    void GoBehindTaskbar()
    {
        var (screen, taskbar) = (Native.MonitorFromWindow(_window, Native.MONITOR_DEFAULTTONEAREST), IntPtr.Zero);
        Native.EnumWindows((window, _) =>
        {
            if (Native.ClassOf(window) is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" && Native.MonitorFromWindow(window, Native.MONITOR_DEFAULTTONEAREST) == screen) taskbar = window;
            return taskbar == IntPtr.Zero;
        }, IntPtr.Zero);
        // Behind one that is not on top, as with a program that has all of the screen, the row would not be on top either.
        if ((Native.GetWindowLongPtr(taskbar, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TOPMOST) != 0)
            Native.SetWindowPos(_window, taskbar, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    // ------------------------------------------------------------------ coming and going

    /// <summary>How much of the row is in view: 0 to 1.</summary>
    double _shown;
    /// <summary>Counts the ways up and down. A new one ends the one before.</summary>
    int _way;

    private protected override void ComeAtIcon(Native.RECT? icon) => Come();

    private protected override void Come()
    {
        // On its way out it turns around.
        var turns = AppWindow.IsVisible;
        if (turns) Forget();
        else FindPlace();
        ShowSize();
        Prepare();
        // It is made ready where nobody sees it.
        if (!turns) Put(Area, 0);
        Appear();
        Root.UpdateLayout();
        if (_asked is { } draft) _dialogs.Show(draft, Area);
        _ = ComeUpAsync();
    }

    /// <summary>Once the cards have been drawn: the first time that takes a moment.</summary>
    async Task ComeUpAsync()
    {
        var way = Interlocked.Increment(ref _way);
        await Motion.DrawnAsync();
        if (way == _way) await SlideAsync(isIn: true);
    }

    private protected override async Task GoAsync()
    {
        EndKeywords();
        _dialogs.AppWindow.Hide();
        // The program in front has the keys while the row is still on its way.
        var front = Native.GetForegroundWindow();
        if (Windows.Any(window => WindowHelper.Hwnd(window) == front)) Native.SetForegroundWindow(FrontApp.Window);
        if (!await SlideAsync(isIn: false) || IsOpen) return;
        AppWindow.Hide();
        Forget();
    }

    /// <summary>Slides the row up, or down and out of view. False: it turned around on its way.</summary>
    Task<bool> SlideAsync(bool isIn)
    {
        var (way, area, isStill) = (Interlocked.Increment(ref _way), Area, _below.IsScreen || !Motion.IsOn);
        return Task.Run(() => Slide(isIn, way, area, isStill));
    }

    /// <summary>In the background: so it goes evenly, and also while Windows keeps the window busy with something that is being dragged.</summary>
    /// <param name="isStill">Animations are off, or there is another screen below, where the row would show.</param>
    bool Slide(bool isIn, int way, RectInt32 area, bool isStill)
    {
        double from = Volatile.Read(ref _shown), to = isIn ? 1 : 0;
        var time = TimeSpan.FromMilliseconds(isIn ? 340 : 180);
        GoBehindTaskbar();
        for (var watch = Stopwatch.StartNew(); way == Volatile.Read(ref _way);)
        {
            var part = isStill ? 1 : Math.Min(watch.Elapsed / time, 1);
            Put(area, from + (to - from) * (isIn ? 1 - Math.Pow(1 - part, 4) : part * part));
            if (part == 1) return true;
            Native.DwmFlush(); // until the next frame
        }
        return false;
    }

    /// <summary>Lower than its place by what does not show of it. All the way down only a line of it is left on the screen, so that it still belongs to that. Where
    /// another screen is below, the row is as high as this line.</summary>
    void Put(RectInt32 area, double shown)
    {
        Volatile.Write(ref _shown, shown);
        var (y, height) = shown > 0 ? (area.Y + (int)(area.Height * (1 - shown)), area.Height) : (_below.Y - 1, _below.IsScreen ? 1 : area.Height);
        Native.SetWindowPos(_window, IntPtr.Zero, area.X, y, area.Width, height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private protected override void ShowContent(bool shows)
    {
        Show(ListArea, shows);
        // One of the two.
        Show(UpperLine, shows && _editing is null);
        Show(KeywordLine, shows && _editing is not null);
    }

    static void Show(UIElement part, bool shows) => part.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;

    // ------------------------------------------------------------------ its size

    /// <summary>Large cards or those of one line, and what goes with the size of text in Windows.</summary>
    void ShowSize()
    {
        var isLow = Settings.SmallCards;
        var width = _place.Width / _scale;
        // Large text leaves room for the filters, also on a small screen.
        Search.Width = Math.Min(260 * _growth, width * 0.3);
        // What is left beside the search, a button, some of the filters, and all that does not grow.
        var most = Math.Clamp(width - 230 - Search.Width - (80 + 150) * _growth, 80, 340 * _growth);
        foreach (var text in new[] { DeletedText, NoticeText, ReplacedText, PausedText, StatusText }) text.MaxWidth = most;
        if (List.ItemTemplate is not null && Locked.IsLow == isLow) return;
        List.ItemTemplate = (DataTemplate)Root.Resources[isLow ? "SmallCard" : "LargeCard"];
        Locked.IsLow = Empty.IsLow = _arriving.IsLow = isLow;
        CardSizeGlyph.Glyph = isLow ? "\uE740" : "\uE73F";
        Name(CardSizeButton, Loc.S(isLow ? "CardMakeLarge" : "CardMakeSmall"));
    }

    /// <summary>The size of the cards or of the row is another one now.</summary>
    internal void Resize()
    {
        ShowSize();
        if (!IsOpen) return;
        Put(Area, 1);
        Host.HistoryMoved();
    }

    void ChangeCards()
    {
        Settings.SmallCards = !Settings.SmallCards;
        Model.SaveSettings();
        Resize();
    }

    void CardSize_Click(object sender, RoutedEventArgs e)
    {
        ChangeCards();
        Search.Focus(FocusState.Programmatic);
    }

    /// <summary>Dragging the upper edge changes the height, and a double click the cards.</summary>
    void FollowEdge()
    {
        var (from, large, moves) = (0.0, 0.0, false);
        new PointerDrag(this).Attach(Edge, _ =>
        {
            (from, large, moves) = (Area.Height / _scale / _growth, Settings.BarHeight, false);
            return true;
        }, (_, down) =>
        {
            moves |= Math.Abs(down) > 2 * _scale;
            if (moves) DragTo(from - down / _scale / _growth);
        }, _ =>
        {
            if (!moves) return;
            // On the way to small cards it went through every height. Large ones come back as they were.
            if (Settings.SmallCards) Settings.BarHeight = large;
            Model.SaveSettings();
        });
        Edge.DoubleTapped += (_, _) => ChangeCards();
    }

    void DragTo(double height)
    {
        var isLow = height < Turn;
        if (isLow && Settings.SmallCards) return;
        Settings.SmallCards = isLow;
        if (!isLow) Settings.BarHeight = Math.Clamp(height, LeastHeight, MostHeight);
        Resize();
    }

    // ------------------------------------------------------------------ filters and folders

    /// <summary>The folder that shows, in place of a filter.</summary>
    string? _folder;
    List<(string Name, int Count)> _folders = [];

    RadioButton[] Kinds => [FilterAll, FilterText, FilterLinks, FilterImages, FilterPinned];

    IEnumerable<FolderPill> Pills => Folders.Children.OfType<FolderPill>();

    /// <summary>A filter or a folder was chosen, with the mouse or with the keys.</summary>
    void ShowOnly(RadioButton choice, HistoryFilter filter, string? folder = null)
    {
        // It can be out of sight.
        if (choice.IsLoaded) choice.StartBringIntoView();
        if (filter == Filter && folder == _folder) return;
        _folder = folder;
        Filter = filter;
    }

    void Kind_Checked(object sender, RoutedEventArgs e)
    {
        var kind = (RadioButton)sender;
        ShowOnly(kind, kind == FilterText ? HistoryFilter.Text : kind == FilterLinks ? HistoryFilter.Links : kind == FilterImages ? HistoryFilter.Images :
            kind == FilterPinned ? HistoryFilter.Pinned : HistoryFilter.All);
    }

    private protected override string? ChosenFolder => _folder;

    private protected override void ShowKind(HistoryFilter filter, string? folder)
    {
        _folder = folder;
        var choice = Pills.FirstOrDefault(pill => pill.Folder == folder)?.Button ?? filter switch
        {
            HistoryFilter.Text => FilterText,
            HistoryFilter.Links => FilterLinks,
            HistoryFilter.Images => FilterImages,
            HistoryFilter.Pinned => FilterPinned,
            _ => FilterAll,
        };
        choice.IsChecked = true;
    }

    private protected override string ChangeFilter(int step)
    {
        List<RadioButton> choices = [.. Kinds, .. Pills.Select(pill => pill.Button)];
        var next = choices[Math.Clamp(choices.FindIndex(choice => choice.IsChecked == true) + step, 0, choices.Count - 1)];
        next.IsChecked = true;
        return next.Content as string ?? AutomationProperties.GetName(next);
    }

    private protected override bool OffersSnippet => base.OffersSnippet && _folder is null;

    void Snippet_Click(object sender, RoutedEventArgs e) => NewSnippet();

    /// <summary>The one that shows goes on under its new name.</summary>
    private protected override void Rename(string folder, string name)
    {
        if (_folder == folder) _folder = name;
        base.Rename(folder, name);
    }

    /// <summary>A button for every folder, with the number of its items.</summary>
    private protected override void ShowChoices()
    {
        var folders = Model.Folders.Select(name => (Name: name, Model.History.In(name).Count)).ToList();
        if (folders.SequenceEqual(_folders)) return;
        _folders = folders;
        if (_folder is not null && !folders.Any(f => f.Name == _folder))
        {
            _folder = null;
            FilterPinned.IsChecked = true;
        }
        Folders.Children.Clear();
        foreach (var (name, count) in folders)
        {
            var pill = new FolderPill(name, count, FilterAll.GroupName);
            pill.Button.IsChecked = name == _folder;
            pill.Button.Checked += (_, _) => ShowOnly(pill.Button, HistoryFilter.Pinned, name);
            pill.Dropped += () => PinIn(name);
            Folders.Children.Add(pill);
        }
        Show(FolderDivider, folders.Count > 0);
    }

    // ------------------------------------------------------------------ the cards

    /// <summary>Newest first: pinned items stand at their time. Where only those show, they are in the order of their folders as in the popup.</summary>
    private protected override HistoryList Arrange(IHistoryItems items, int room) =>
        HistoryList.Plain(Searching || Filter != HistoryFilter.Pinned ? items.All : _folder is { } folder ? items.In(folder) : items.In("").Concat(items.Folders.SelectMany(items.In)), room);

    private protected override void ShowRows(ObservableCollection<ClipGroup> groups)
    {
        ShowArriving();
        _goal = default;
        base.ShowRows(groups);
    }

    /// <summary>An image on its way from another device comes first, and shows how far it is.</summary>
    internal override void ShowTransfer(IncomingTransfer? transfer)
    {
        if (transfer is not null) _arriving.Show(transfer);
        ShowArriving();
        ShowWhetherEmpty();
    }

    void ShowArriving()
    {
        var shows = Model.ShownTransfer is not null && !Searching && !IsAround && Filter is HistoryFilter.All or HistoryFilter.Images;
        if (shows != List.Header is not null) List.Header = shows ? _arriving : null;
    }

    private protected override void ShowWhetherEmpty()
    {
        base.ShowWhetherEmpty();
        if (List.Header is null) return;
        Show(List, true);
        Show(Empty, false);
    }

    void List_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs e)
    {
        FollowWheel();
        if (e.InRecycleQueue) return;
        e.ItemContainer.Opacity = OpacityOf(e.Item);
        if (e.ItemContainer.ContentTemplateRoot is not { CanDrag: false } card) return;
        card.CanDrag = true;
        card.DragStarting += Card_DragStarting;
        card.DropCompleted += Card_DropCompleted;
    }

    // ------------------------------------------------------------------ moving the row

    /// <summary>How much of the card after the selected one shows.</summary>
    const double Peek = 0.35;
    /// <summary>Where the row is on its way to, and since when.</summary>
    (double X, long Since) _goal;
    bool _followsWheel;

    double Offset(ScrollViewer scroller) => Environment.TickCount64 - _goal.Since < 250 ? _goal.X : scroller.HorizontalOffset;

    void ScrollTo(ScrollViewer scroller, double x)
    {
        _goal = (Math.Clamp(x, 0, scroller.ScrollableWidth), Environment.TickCount64);
        scroller.ChangeView(_goal.X, null, null, disableAnimation: !Motion.IsOn);
    }

    /// <summary>Only as far as it takes to see the card and the beginning of the next one.</summary>
    private protected override void BringIntoView(object row)
    {
        if (Scroller is not { } scroller) return;
        if (List.ContainerFromItem(row) is null)
        {
            // It is too far away to be there already.
            List.ScrollIntoView(row);
            List.UpdateLayout();
        }
        if (List.ContainerFromItem(row) is not ListViewItem card) return;
        var left = card.TransformToVisual(scroller).TransformPoint(default).X + scroller.HorizontalOffset;
        double peek = card.ActualWidth * Peek, least = left + card.ActualWidth + peek - scroller.ViewportWidth, most = left - peek;
        ScrollTo(scroller, Math.Min(Math.Max(Offset(scroller), least), most));
    }

    /// <summary>The wheel of a mouse only knows up and down.</summary>
    void FollowWheel()
    {
        if (_followsWheel || List.ItemsPanelRoot is not { } cards) return;
        _followsWheel = true;
        cards.PointerWheelChanged += (_, e) =>
        {
            if (Scroller is not { } scroller) return;
            var wheel = e.GetCurrentPoint(null).Properties;
            ScrollTo(scroller, Offset(scroller) + wheel.MouseWheelDelta * (wheel.IsHorizontalMouseWheel ? 1.2 : -1.2));
            e.Handled = true;
        };
    }

    // ------------------------------------------------------------------ what there is to say

    /// <summary>The most urgent thing, in one place.</summary>
    private protected override void ShowNews()
    {
        SayDeleted(DeletedText);
        if (Model.Notice is { } notice)
        {
            if (NoticeText.Text != notice.Text) Narration.Say(NoticeText, notice.Text);
            NoticeGlyph.Glyph = notice.Tone switch { NoticeTone.Warning => "\uE7BA", NoticeTone.Success => "\uE73E", _ => "\uE946" };
            NoticeGlyph.Style = Themed.Style(notice.Tone == NoticeTone.Warning ? "IconWarning" : "IconIris");
        }
        NoticeText.Text = Model.Notice?.Text ?? "";
        if (Model.Replaced is { } replaced) ReplacedText.Text = Loc.F("ClipboardReplaced", replaced.Device);
        PausedText.Text = Model.PausedText;
        StatusText.Text = Model.StatusLine;
        StatusDot.Style = Themed.Style(Model.ConnectedCount > 0 ? "DotOnline" : "DotOffline");
        ShowHints();
        Panel most = Model.DeletedText is not null ? DeletedBar : Model.Notice is not null ? NoticeBar : Model.Replaced is not null ? ReplacedBar : Model.Settings.Paused ? PausedBar :
            Earlier.Refresh() ? Earlier : StatusBar;
        foreach (var bar in new Panel[] { DeletedBar, NoticeBar, ReplacedBar, PausedBar, Earlier, StatusBar }) Show(bar, bar == most);
        Show(SnippetButton, OffersSnippet);
        // The folders need the room while a card is on its way to one of them.
        Show(News, _dragged is null);
        Show(Hints, _dragged is null && most == StatusBar);
        Show(Middle, !Picking);
        Show(Picks, Picking);
    }

    void Resume_Click(object sender, RoutedEventArgs e) => ResumeSyncing();

    /// <summary>What the hints say that Enter does.</summary>
    bool? _pastes;

    /// <summary>Which keys do what. Enter does what the settings say.</summary>
    void ShowHints()
    {
        var pastes = Settings.PasteAfterChoosing;
        if (pastes == _pastes) return;
        _pastes = pastes;
        Hints.Children.Clear();
        Add(("Enter", pastes ? "ChoosePaste" : "Copy"), ("Alt+Enter", pastes ? "Copy" : "ChoosePaste"), ("Space", "ViewLarge"), ("Ctrl+K", "KeywordsTitle"));
        Add(("Enter", pastes ? "ChoosePaste" : "Copy"), ("Space", "ViewLarge"), ("Ctrl+K", "KeywordsTitle"));
        Add();

        void Add(params (string Keys, string What)[] hints)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            foreach (var (keys, what) in hints)
            {
                line.Children.Add(new Border
                {
                    Child = Text(keys, 10.5, FontWeights.Medium), Margin = new Thickness(line.Children.Count > 0 ? 8 : 0, 0, 0, 0), Padding = new Thickness(6, 1, 6, 2),
                    CornerRadius = new CornerRadius(4), Style = Themed.Style("TileSubtle"),
                });
                line.Children.Add(Text(Loc.S(what), 12, FontWeights.Normal));
            }
            Hints.Children.Add(line);
        }

        // Screen readers have the keys from the menu of an item.
        static TextBlock Text(string text, double size, Windows.UI.Text.FontWeight weight)
        {
            var block = new TextBlock { Text = text, FontSize = size, FontWeight = weight, VerticalAlignment = VerticalAlignment.Center, Style = Themed.Style("TextSecondary") };
            AutomationProperties.SetAccessibilityView(block, AccessibilityView.Raw);
            return block;
        }
    }

    // ------------------------------------------------------------------ keywords, in place of the upper line (DESIGN.md §10.1)

    /// <summary>Ends when the user is through with them.</summary>
    TaskCompletionSource? _editing;

    private protected override KeywordEditor NewKeywordEditor(ClipItem item) => new(item, isLine: true);

    private protected override async Task ShowAsync(KeywordEditor keywords)
    {
        _editing = new TaskCompletionSource();
        keywords.Done += EndKeywords;
        KeywordLine.Children.Add(keywords.Content);
        ShowContent(true);
        KeywordLine.UpdateLayout();
        // At once: what the user types next is for it.
        keywords.Field.Focus(FocusState.Programmatic);
        Dim();
        await _editing.Task;
        _editing = null;
        ShowContent(!Model.IsLocked);
        KeywordLine.Children.Clear();
        Dim();
        if (IsOpen) TakeKeys();
    }

    void EndKeywords() => _editing?.TrySetResult();

    private protected override bool EditorTakes(KeyRoutedEventArgs e)
    {
        if (_editing is null) return false;
        if (e.Key != VirtualKey.Escape) return true;
        e.Handled = true;
        EndKeywords();
        return true;
    }

    /// <summary>The card whose keywords are being changed stands out.</summary>
    double OpacityOf(object item) => _editing is null || item == List.SelectedItem ? 1 : 0.45;

    void Dim()
    {
        foreach (var card in List.ItemsPanelRoot?.Children.OfType<ListViewItem>() ?? []) card.Opacity = OpacityOf(card.Content);
    }

    // ------------------------------------------------------------------ what is asked

    readonly DialogWindow _dialogs = new();
    /// <summary>Also while the row is closed: a draft waits for the next time.</summary>
    HistoryDialog? _asked;

    private protected override void Open(HistoryDialog dialog)
    {
        _asked = dialog;
        (Root.Opacity, Root.IsHitTestVisible) = (0.4, false);
        _dialogs.Show(dialog, Area);
    }

    private protected override void Remove(HistoryDialog dialog)
    {
        _asked = null;
        (Root.Opacity, Root.IsHitTestVisible) = (1, true);
        // Before the dialog goes, so that no other program gets the keys in between.
        if (IsOpen) Native.SetForegroundWindow(_window);
        _dialogs.Remove();
    }

    /// <summary>The row was clicked. What is asked comes before it.</summary>
    void AskFirst()
    {
        if (_asked is not null && IsOpen) _dialogs.TakeKeys();
    }
}
