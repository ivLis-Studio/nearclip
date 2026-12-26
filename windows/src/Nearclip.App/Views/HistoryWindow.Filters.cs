using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;

namespace Nearclip.App.Views;

// Which items show: the search, the filters by kind, the folders of pinned items, and the filters by device and date.
public abstract partial class HistoryWindow
{
    // ------------------------------------------------------------------ the search (DESIGN.md §10.2)

    private protected string _query = "";
    /// <summary>What an input method is still putting together in the search box.</summary>
    Composition? _typing;

    private protected bool Searching => _query.Trim().Length > 0;

    void FollowSearch()
    {
        _search.ApplyTemplate();
        if (_typing is not null || Tree.In(_search).OfType<TextBox>().FirstOrDefault() is not { } box) return;
        // What people look for is mostly in no dictionary.
        box.IsSpellCheckEnabled = false;
        // It tells of every letter at once, and also of a syllable that is still being put together.
        box.TextChanged += (_, _) => Find(box.Text);
        var typing = _typing = new Composition(box);
        box.ApplyTemplate();
        // The cross leaves the cursor in the box, where the input method would write its syllable all the same. Without the cursor it is through with it.
        if (Tree.In(box).OfType<Button>().FirstOrDefault(b => b.Name == "DeleteButton") is not { } cross) return;
        cross.Click += (_, _) =>
        {
            if (!typing.IsOn) return;
            typing.Ended += Empty;
            _filterButton.Focus(FocusState.Programmatic);
        };

        void Empty()
        {
            typing.Ended -= Empty;
            box.Text = "";
            _search.Focus(FocusState.Programmatic);
        }
    }

    void Find(string query)
    {
        if (query == _query) return;
        _query = query;
        StartOver();
    }

    // ------------------------------------------------------------------ the kinds, and the folders in one line with them (DESIGN.md §10.4, §12.1)

    HistoryFilter _filter = HistoryFilter.All;
    /// <summary>The folder that shows in place of the filter, which comes back when that ends.</summary>
    string? _folder;
    /// <summary>What the user has just called that folder. It has the name as soon as the engine says so.</summary>
    string? _newName;
    /// <summary>The folders there are, with the number of their items.</summary>
    List<(string Name, int Count)> _folders = [];

    /// <summary>The kind of items that shows.</summary>
    private protected HistoryFilter Filter => _folder is null ? _filter : HistoryFilter.Pinned;

    private protected string? ChosenFolder => _folder;

    /// <summary>The pinned items offer "New snippet" (DESIGN.md §7.1).</summary>
    private protected bool OffersSnippet => _folder is null && _filter == HistoryFilter.Pinned;

    /// <summary>Nothing around the rows says which folder they are in.</summary>
    internal bool NamesFolders => _folder is null && (Searching || _filter != HistoryFilter.Pinned);

    IEnumerable<FolderPill> Pills => _pills.Children.OfType<FolderPill>();

    /// <summary>Lights up this filter, or none while a folder shows.</summary>
    private protected abstract void MarkFilter(HistoryFilter? filter);

    /// <summary>What was chosen is lit up and comes into view, whether with the mouse or with the keys.</summary>
    private protected void MarkChoice()
    {
        MarkFilter(_folder is null ? _filter : null);
        foreach (var pill in Pills) pill.IsChosen = pill.Folder == _folder;
    }

    /// <summary>A filter was chosen, or a folder.</summary>
    private protected void ShowOnly(HistoryFilter filter, string? folder = null)
    {
        if (filter == _filter && folder == _folder) return;
        (_filter, _folder, _newName) = (filter, folder, null);
        MarkChoice();
        StartOver();
    }

    /// <summary>To the next filter or folder, or to the one before.</summary>
    void ChangePlace(int step)
    {
        var (filters, pills) = (Enum.GetValues<HistoryFilter>(), Pills.ToList());
        var at = _folder is null ? (int)_filter : filters.Length + pills.FindIndex(pill => pill.Folder == _folder);
        var next = Math.Clamp(at + step, 0, filters.Length + pills.Count - 1);
        if (next < filters.Length)
        {
            ShowOnly(filters[next]);
            Narration.Say(_list, Loc.S("Filter_" + filters[next]));
            return;
        }
        var chosen = pills[next - filters.Length];
        ShowOnly(_filter, chosen.Folder);
        Narration.Say(_list, AutomationProperties.GetName(chosen.Button));
    }

    /// <summary>From the button of a folder to the next one, or to the one before. WinUI would look for it along the stops of the Tab key, and the folders of the popup are one stop.</summary>
    /// <returns>False: this is not a folder, or there is none beside it.</returns>
    bool FocusBeside(object focused, int step)
    {
        var buttons = Pills.Select(pill => pill.Button).ToList();
        var at = buttons.FindIndex(focused.Equals);
        return at >= 0 && buttons.ElementAtOrDefault(at + step)?.Focus(FocusState.Keyboard) == true;
    }

    /// <summary>A button for every folder. There is no line for them while there are none.</summary>
    void ShowFolders()
    {
        var folders = Model.Folders.Select(name => (Name: name, Model.History.In(name).Count)).ToList();
        var isGone = _folder is not null && !Exists(_folder);
        if (isGone && Exists(_newName)) (_folder, _newName) = (_newName, null);
        // Its last item has left it.
        else if (isGone) (_filter, _folder, _startsOver) = (HistoryFilter.All, null, true);
        if (!isGone && folders.SequenceEqual(_folders)) return;
        _folders = folders;
        // Those that stay keep the focus, and the menu that can be open on one of them.
        foreach (var pill in Pills.Where(pill => !Exists(pill.Folder)).ToList()) _pills.Children.Remove(pill);
        for (var i = 0; i < folders.Count; i++)
        {
            var (name, count) = folders[i];
            if (Pills.FirstOrDefault(p => p.Folder == name) is not { } pill)
            {
                _pills.Children.Insert(i, NewPill(name, count));
                continue;
            }
            pill.Count = count;
            var at = _pills.Children.IndexOf(pill);
            if (at != i) _pills.Children.Move((uint)at, (uint)i);
        }
        _folderLine.Visibility = folders.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (isGone) MarkChoice();

        bool Exists(string? folder) => folders.Exists(f => f.Name == folder);

        FolderPill NewPill(string name, int count)
        {
            var pill = new FolderPill(name, count);
            pill.Button.Checked += (_, _) => ShowOnly(_filter, name);
            pill.Button.Ended += () => ShowOnly(_filter);
            pill.Dropped += () => PinIn(name);
            return pill;
        }
    }

    // ------------------------------------------------------------------ kinds, devices and dates (DESIGN.md §9.4, §11.5)

    private protected HistoryScope _scope = HistoryScope.All;

    void SetScope(HistoryScope scope)
    {
        if (scope == _scope) return;
        _scope = scope;
        _chips.Children.Clear();
        if (scope.Kind is { } kind) _chips.Children.Add(Chip(KindWords.Name(kind), () => SetScope(_scope with { Kind = null })));
        if (scope.Device is { } device) _chips.Children.Add(Chip(device.Name, () => SetScope(_scope with { Device = null })));
        if (scope.Days != HistoryDays.Any)
            _chips.Children.Add(Chip(scope.Days == HistoryDays.Day ? Format.Date(scope.Day) : DaysText(scope.Days), () => SetScope(_scope with { Days = HistoryDays.Any })));
        _chips.Visibility = _chips.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _filterButton.Style = (Style)Application.Current.Resources[_chips.Children.Count > 0 ? "AccentButtonStyle" : "SubtleIconButton"];
        StartOver();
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
        Name(chip, Loc.F("FilterRemove", text));
        chip.Click += (_, _) =>
        {
            remove();
            _search.Focus(FocusState.Programmatic);
        };
        return chip;
    }

    /// <summary>The menu with the kinds, the devices and the dates.</summary>
    async void ShowFilters()
    {
        var devices = await Model.HistoryDevicesAsync();
        if (!IsOpen) return;
        var kind = new MenuFlyoutSubItem { Text = Loc.S("FilterKind"), Icon = new FontIcon { Glyph = "\uE8A9" } };
        kind.Items.Add(Choice("kind", Loc.S("FilterAnyKind"), _scope.Kind is null, () => SetScope(_scope with { Kind = null })));
        foreach (var one in KindWords.Special) kind.Items.Add(Choice("kind", KindWords.Name(one), _scope.Kind == one, () => SetScope(_scope with { Kind = one })));
        var device = new MenuFlyoutSubItem { Text = Loc.S("FilterDevice"), Icon = new FontIcon { Glyph = "\uE772" } };
        device.Items.Add(Choice("device", Loc.S("FilterAllDevices"), _scope.Device is null, () => SetScope(_scope with { Device = null })));
        foreach (var one in devices) device.Items.Add(Choice("device", one.Name, _scope.Device?.Id == one.Id, () => SetScope(_scope with { Device = one })));
        var date = new MenuFlyoutSubItem { Text = Loc.S("FilterDate"), Icon = new FontIcon { Glyph = "\uE787" } };
        foreach (var days in Enum.GetValues<HistoryDays>())
            date.Items.Add(Choice("date", DaysText(days), _scope.Days == days, days == HistoryDays.Day
                ? () => DispatcherQueue.TryEnqueue(ChooseDay) // once this menu is closed
                : () => SetScope(_scope with { Days = days })));
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedRight, Items = { kind, device, date } };
        // After a choice the keys are for the list again.
        var before = _scope;
        menu.Closed += (_, _) => { if (_scope != before) _search.Focus(FocusState.Programmatic); };
        menu.ShowAt(_filterButton);

        static RadioMenuFlyoutItem Choice(string group, string text, bool on, Action choose)
        {
            var choice = new RadioMenuFlyoutItem { Text = text, GroupName = group, IsChecked = on };
            choice.Click += (_, _) => choose();
            return choice;
        }
    }

    /// <summary>A calendar in which only the days of the history can be chosen.</summary>
    async void ChooseDay()
    {
        var days = await Model.HistoryDatesAsync();
        if (days.Count == 0 || !IsOpen) return;
        static DateTimeOffset At(DateOnly day) => new(day.ToDateTime(new TimeOnly(12, 0)));
        static DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(at.LocalDateTime);
        // Whole months, because a calendar leaves out the days beyond its range.
        var (first, last) = (days.Min(), days.Max());
        var calendar = new CalendarView
        {
            // Months and days have their names before it belongs to the window.
            Language = Loc.Language,
            MinDate = At(new DateOnly(first.Year, first.Month, 1)), MaxDate = At(new DateOnly(last.Year, last.Month, 1).AddMonths(1).AddDays(-1)),
            SelectionMode = CalendarViewSelectionMode.Single, Style = Themed.Style("CalendarOfSomeDays"),
        };
        calendar.CalendarViewDayItemChanging += (_, e) => { if (!e.InRecycleQueue) e.Item.IsBlackout = !days.Contains(DayOf(e.Item.Date)); };
        AutomationProperties.SetName(calendar, Loc.S("FilterDate"));
        // The row along the bottom is lower than a month.
        var flyout = new Flyout { Content = calendar, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight, ShouldConstrainToRootBounds = !IsRow };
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
        flyout.Closed += (_, _) => _search.Focus(FocusState.Programmatic);
        flyout.ShowAt(_filterButton);
    }

    internal void ClearFilters()
    {
        SetScope(HistoryScope.All);
        ShowOnly(HistoryFilter.All);
        _search.Focus(FocusState.Programmatic);
    }
}
