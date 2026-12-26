using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Windows.System;

namespace Nearclip.App.Views;

/// <summary>The settings (DESIGN.md §12.2) in the style of those of Windows 11: a NavigationView with the search above the pages, and setting cards.</summary>
public sealed partial class SettingsWindow : Window
{
    readonly SettingsPages _pages;
    /// <summary>The page that shows, or did the last time.</summary>
    static SettingsPage s_page = SettingsPage.Devices;
    /// <summary>What is looked for. While there is something, the settings that were found stand in place of the page.</summary>
    string _query = "";
    SearchTyping? _typing;
    bool _initialFocusDone;
    /// <summary>It filled the screen the last time, and does so again once there is something in it.</summary>
    bool _comesLarge;
    double _scale;

    static AppHost Host => AppHost.Current;

    public SettingsWindow()
    {
        InitializeComponent();
        Title = Loc.Raw("SettingsTitle");
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        WindowHelper.SetIcon(this);
        foreach (var page in SettingsPage.All)
        {
            var item = new NavigationViewItem { Content = page.Title, Icon = new FontIcon { Glyph = page.Glyph }, Tag = page };
            AutomationProperties.SetAutomationId(item, "Nav" + char.ToUpperInvariant(page.Name[0]) + page.Name[1..]);
            item.Loaded += (_, _) => MakeRoomFor(item, 8);
            Nav.MenuItems.Add(item);
        }
        SearchBox.Loaded += (_, _) =>
        {
            MakeRoomFor(SearchBox, 32, Root.ActualWidth * 0.36);
            _typing ??= SearchTyping.Follow(SearchBox, Find, ItemOf(s_page));
        };
        _pages = new SettingsPages(this);
        StandWhereItWas();
        Host.Model.Changed += OnChanged;
        Host.Updates.Changed += OnUpdate;
        OnUpdate();
        // The first keyboard focus goes to the selected page's item, as in Windows Settings (not to the first item).
        Nav.GettingFocus += (_, e) =>
        {
            if (_initialFocusDone) return;
            _initialFocusDone = true;
            if (Nav.SelectedItem is NavigationViewItem selected && !ReferenceEquals(e.NewFocusedElement, selected))
                e.TrySetNewFocusedElement(selected);
        };
        Closed += (_, _) =>
        {
            Host.Model.Changed -= OnChanged;
            Host.Updates.Changed -= OnUpdate;
            Host.Updates.Forget();
            Host.Settings.Save();
            _pages.Look(null);
        };
        Activated += (_, e) => _pages.Look(e.WindowActivationState == WindowActivationState.Deactivated || IsSearching ? null : s_page);
    }

    bool IsSearching => _query.Length > 0;

    NavigationViewItem ItemOf(SettingsPage page) => Nav.MenuItems.OfType<NavigationViewItem>().First(item => page.Equals(item.Tag));

    void OnChanged(ModelChange change)
    {
        if (!IsSearching) _pages.OnModelChanged(s_page, change);
    }

    /// <summary>The page General has a dot while there is a new version (DESIGN.md §12.3).</summary>
    void OnUpdate()
    {
        var (general, news) = (ItemOf(SettingsPage.General), NewsDot.News);
        if (news is null) general.InfoBadge = null;
        else general.InfoBadge ??= NewsDot.New();
        AutomationProperties.SetName(general, Loc.Plain(SettingsPage.General.Title + (news is null ? "" : ", " + news)));
        if (!IsSearching && s_page == SettingsPage.General) _pages.RefreshUpdate();
    }

    /// <summary>The history is locked by now, and so is what tells of it here.</summary>
    internal void Cover()
    {
        if (!IsSearching) _pages.Cover(s_page);
    }

    /// <summary>With large text the name of a page can be longer than the pane is wide.</summary>
    /// <param name="margin">What the element has on both sides together.</param>
    void MakeRoomFor(FrameworkElement element, double margin, double most = double.PositiveInfinity)
    {
        element.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        Nav.OpenPaneLength = Math.Max(Nav.OpenPaneLength, Math.Min(Math.Ceiling(element.DesiredSize.Width) + margin, most));
        element.InvalidateMeasure();
    }

    // ------------------------------------------------------------------ its place

    void StandWhereItWas()
    {
        if (Host.Settings.SettingsPlace is { } place) WindowHelper.PutBack(this, place);
        else WindowHelper.CenterOnScreen(this, 960 * WindowHelper.Growth, 700 * WindowHelper.Growth);
        _comesLarge = Host.Settings.SettingsPlace is { IsLarge: true };
        AppWindow.Changed += (_, e) => { if (e.DidPositionChange || e.DidSizeChange || e.DidPresenterChange) KeepPlace(); };
        KeepPlace();
    }

    void KeepPlace()
    {
        if (!_comesLarge) Host.Settings.SettingsPlace = WindowHelper.PlaceOf(this, Host.Settings.SettingsPlace);
        // Every display has its own scaling. Below this size there is no room for the cards beside the pages.
        var scale = WindowHelper.Scale(this);
        if (scale == _scale || AppWindow.Presenter is not OverlappedPresenter presenter) return;
        _scale = scale;
        var area = WindowHelper.WorkAreaFor(this);
        presenter.PreferredMinimumWidth = (int)Math.Min(740 * WindowHelper.Growth * scale, area.Width);
        presenter.PreferredMinimumHeight = (int)Math.Min(440 * WindowHelper.Growth * scale, area.Height);
    }

    // ------------------------------------------------------------------ the pages

    /// <summary>Shows a page by its name. Null: the one that shows already, or did the last time.</summary>
    public void Navigate(string? page)
    {
        if (page is not null || PageHost.Content is null) Open(page is null ? s_page : SettingsPage.Named(page) ?? SettingsPage.Devices);
        // Keep keyboard focus on the selected page when the window already has focus (programmatic navigation
        // would otherwise leave it on the previous item).
        if (_initialFocusDone && page is not null) ItemOf(s_page).Focus(FocusState.Programmatic);
        if (!_comesLarge) return;
        _comesLarge = false;
        (AppWindow.Presenter as OverlappedPresenter)?.Maximize();
    }

    void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        // Also when this window has chosen it itself.
        if (args.SelectedItem is NavigationViewItem { Tag: SettingsPage page } && (page != s_page || IsSearching)) Open(page);
    }

    /// <summary>Shows a page from its beginning.</summary>
    void Open(SettingsPage page)
    {
        s_page = page;
        if (IsSearching)
        {
            _query = "";
            _typing?.Empty(comesBack: false);
            ShowBar(true);
        }
        Nav.SelectedItem = ItemOf(page);
        _pages.Look(page);
        PageHost.Content = _pages.Build(page);
        PageScroll.ChangeView(null, 0, null, true);
        if (page == SettingsPage.General) Host.Updates.LookAgain();
    }

    /// <summary>The row of a setting is in the middle of its page and lit up for a moment, and the keys are for it.</summary>
    internal void Lead(SettingsItem item)
    {
        if (IsSearching || s_page != item.Page) Open(item.Page);
        if (_pages.RowOf(item) is not var (row, light)) return;
        PageScroll.UpdateLayout();
        var top = row.TransformToVisual(PageHost).TransformPoint(default).Y + PageHost.Margin.Top;
        // One that is higher than the window begins at its top.
        PageScroll.ChangeView(null, Math.Max(0, top - Math.Max(0, (PageScroll.ViewportHeight - row.ActualHeight) / 2)), null, true);
        // Else the focus brings the row into view by itself, at the edge.
        PageScroll.UpdateLayout();
        Motion.Flash(light, 2.2);
        if (FocusManager.FindFirstFocusableElement(row) is Control control) control.Focus(FocusState.Programmatic);
        else ItemOf(s_page).Focus(FocusState.Programmatic);
    }

    /// <summary>The rule that fills a folder, or a new one for it (DESIGN.md §11.4).</summary>
    internal async void EditRule(string folder)
    {
        await WindowHelper.LoadedAsync(this);
        await _pages.EditRuleAsync(folder);
    }

    internal XamlRoot? DialogRoot => Content.XamlRoot;

    // ------------------------------------------------------------------ the search

    /// <summary>The settings for what is in the search box take the place of the page.</summary>
    void Find(string text)
    {
        var query = text.Trim();
        if (query == _query || _typing?.IsEmptying == true) return;
        if (query.Length == 0)
        {
            Open(s_page);
            return;
        }
        _query = query;
        Nav.SelectedItem = null;
        ShowBar(false);
        _pages.Look(null);
        PageHost.Content = _pages.Find(query);
        PageScroll.ChangeView(null, 0, null, true);
    }

    /// <summary>The bar beside the chosen page. The control leaves it where it was when no page is chosen any more.</summary>
    void ShowBar(bool shows)
    {
        foreach (var bar in Nav.MenuItems.OfType<NavigationViewItem>().SelectMany(Tree.In).OfType<Rectangle>().Where(bar => bar.Name == "SelectionIndicator"))
            bar.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void FocusSearch() => SearchBox.Focus(FocusState.Keyboard);

    /// <summary>For screen readers, while the focus stays in the search box.</summary>
    internal void Say(string text) => Narration.Say(SearchBox, text);

    /// <summary>Ctrl+F and Ctrl+E, as in the settings of Windows. AltGr types a character, and comes as Ctrl and Alt. Esc ends a search from everywhere.</summary>
    void Root_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && IsSearching) _typing?.Empty();
        else if (e.Key is not (VirtualKey.F or VirtualKey.E) || !Keyboard.IsDown(VirtualKey.Control) || Keyboard.IsDown(VirtualKey.Menu)) return;
        FocusSearch();
        e.Handled = true;
    }

    /// <summary>Enter that is still down, as it has just opened a page, presses nothing there.</summary>
    void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && e.KeyStatus.WasKeyDown) e.Handled = true;
    }

    void Search_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_typing is not { NeedsKeys: false } typing) return;
        switch (e.Key)
        {
            case VirtualKey.Escape when typing.Text.Length > 0:
                typing.Empty();
                break;
            case VirtualKey.Enter or VirtualKey.Down:
                // What can be read in the box counts, also a letter that was typed just now. When nothing was found, the cursor stays.
                Find(typing.Text);
                if (!IsSearching) return;
                _pages.TakeFirst(opens: e.Key == VirtualKey.Enter);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
