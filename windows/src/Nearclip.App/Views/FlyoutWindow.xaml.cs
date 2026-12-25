using System.Runtime.InteropServices;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;

namespace Nearclip.App.Views;

/// <summary>The history as a popup in the style of Win+V (DESIGN.md §5 Windows): 360 × 520, Mica, above the icon in the notification area, or in the middle of the
/// screen. Its rows stand below each other, by day. Pinned items can be in folders, whose rows open and close them (§9.5).</summary>
public sealed partial class FlyoutWindow : HistoryWindow
{
    const double LogicalWidth = 360, LogicalHeight = 520;

    readonly CollectionViewSource _cvs = new() { IsSourceGrouped = true };
    readonly MenuFlyout _pauseMenu = new() { Placement = FlyoutPlacementMode.TopEdgeAlignedRight };

    public FlyoutWindow() : base(hasFrame: true)
    {
        InitializeComponent();
        Name(FooterAdd, Loc.S("AddDevice"));
        ToolTipService.SetToolTip(FooterAdd, Loc.S("AddDevice_Ellipsis"));
        ResumeButton.SetWrappingText(Loc.S("Resume"));
        NameUndo(UndoButton);
        NameUndo(TakeBackButton);
        foreach (var choice in PauseChoices()) _pauseMenu.Items.Add(choice);
        KeepFocusIn(DialogLayer);
        Use(Root, Search, FilterButton, Chips, List, Empty, Locked, Picks, DropArea, SettingsButton, MoreButton);
    }

    // ------------------------------------------------------------------ opening and closing

    /// <summary>Above the taskbar, next to the icon.</summary>
    private protected override void ComeAtIcon(Native.RECT? icon)
    {
        Native.POINT anchor;
        if (icon is { } r) anchor = new Native.POINT { X = (r.Left + r.Right) / 2, Y = (r.Top + r.Bottom) / 2 };
        else Native.GetCursorPos(out anchor);
        var area = Native.MonitorInfoFor(anchor).rcWork;
        WindowHelper.MoveToScreen(this, area);
        var scale = WindowHelper.Scale(this);
        var growth = WindowHelper.Growth;
        int w = (int)(LogicalWidth * growth * scale), h = (int)(LogicalHeight * growth * scale), gap = (int)(12 * scale);
        w = Math.Min(w, area.Width - 2 * gap);
        h = Math.Min(h, area.Height - 2 * gap);
        var abd = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>() };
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

    /// <summary>In the middle of the screen the user is on.</summary>
    private protected override void Come()
    {
        var area = WindowHelper.WorkAreaAtCursor();
        WindowHelper.MoveToScreen(this, area);
        var scale = WindowHelper.Scale(this);
        var growth = WindowHelper.Growth;
        var gap = (int)(24 * scale);
        int w = Math.Min((int)(LogicalWidth * growth * scale), area.Width - gap), h = Math.Min((int)(LogicalHeight * growth * scale), area.Height - gap);
        Present(new RectInt32(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h), fromBelow: false);
    }

    void Present(RectInt32 rect, bool fromBelow)
    {
        Prepare();
        AppWindow.MoveAndResize(rect);
        Appear();
        Motion.Appear(Root, fromBelow ? 14 : -10);
    }

    private protected override Task GoAsync()
    {
        AppWindow.Hide();
        Forget();
        return Task.CompletedTask;
    }

    private protected override void ShowContent(bool shows)
    {
        foreach (var part in new FrameworkElement[] { SearchArea, Filters, Banners, ListArea })
            part.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ the rows

    private protected override List<object> Fill(List<ClipItem> items)
    {
        if (Searching)
        {
            // The best ones first, whatever day they are from.
            List<object> found = [.. items];
            List.ItemsSource = found;
            return found;
        }
        var groups = Grouped(items).ToList();
        _cvs.Source = groups;
        List.ItemsSource = _cvs.View;
        return groups.SelectMany(g => g).ToList();
    }

    /// <summary>The pinned items, and then those of every day.</summary>
    static IEnumerable<ClipGroup> Grouped(List<ClipItem> items)
    {
        var pinned = items.Where(i => i.Pinned).ToList();
        if (pinned.Count > 0) yield return new ClipGroup(Loc.S("Section_Pinned"), WithFolders(pinned), pinned: true);
        foreach (var day in items.Where(i => !i.Pinned).GroupBy(i => Format.DaySection(i.Clip.OrderingTs))) yield return new ClipGroup(day.Key, day);
    }

    /// <summary>What is in no folder first, then the folders by name.</summary>
    static IEnumerable<object> WithFolders(List<ClipItem> pinned)
    {
        foreach (var item in pinned.Where(i => i.Folder.Length == 0)) yield return item;
        foreach (var name in Model.Folders)
        {
            var inside = pinned.Where(i => i.Folder == name).ToList();
            if (inside.Count == 0) continue;
            var open = Model.IsFolderOpen(name);
            yield return new FolderRow(name, inside.Count, open);
            foreach (var item in open ? inside : []) yield return item;
        }
    }

    void NewSnippet_Click(object sender, RoutedEventArgs e) => NewSnippet();

    void List_DragItemsStarting(object sender, DragItemsStartingEventArgs e) => e.Cancel = e.Items.FirstOrDefault() is not ClipItem item || !Pack(e.Data, item);

    /// <summary>Where the user goes on in another app, the history closes.</summary>
    void List_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        EndDrag();
        HideUnlessViewing();
    }

    // ------------------------------------------------------------------ the filters by kind

    void Filters_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var chosen = sender.SelectedItem;
        var filter = chosen == FilterText ? HistoryFilter.Text : chosen == FilterLinks ? HistoryFilter.Links : chosen == FilterImages ? HistoryFilter.Images :
            chosen == FilterPinned ? HistoryFilter.Pinned : HistoryFilter.All;
        // The first one is chosen while the window is only being made.
        if (filter != Filter) Filter = filter;
    }

    private protected override void ShowAllKinds() => Filters.SelectedItem = FilterAll;

    private protected override string ChangeFilter(int step) =>
        (Filters.SelectedItem = Filters.Items[Math.Clamp(Filters.Items.IndexOf(Filters.SelectedItem) + step, 0, Filters.Items.Count - 1)]).Text;

    // ------------------------------------------------------------------ what there is to say

    private protected override void ShowNews()
    {
        var paused = Model.Settings.Paused;
        StatusText.Text = Model.StatusLine;
        StatusDot.Style = Themed.Style(paused ? "DotWarning" : Model.ConnectedCount > 0 ? "DotOnline" : "DotOffline");
        FooterPauseGlyph.Glyph = paused ? "\uE768" : "\uE769";
        Name(FooterPause, Loc.S(paused ? "Resume" : "PauseSyncing"));
        PausedBar.Title = Model.PausedText;
        PausedBar.Message = Model.IsPausedForAWhile ? "" : Loc.S("Paused_Body");
        // A bar that is only closed still takes up its margin.
        PausedBar.IsOpen = paused;
        Show(PausedBar, paused);
        if (Model.Replaced is { } replaced) ReplacedText.Text = Loc.F("ClipboardReplaced", replaced.Device);
        Show(ReplacedBar, Model.Replaced is not null);
        if (Model.Notice is { } n)
        {
            NoticeBar.Message = n.Text;
            NoticeBar.Severity = n.Tone switch { NoticeTone.Warning => InfoBarSeverity.Warning, NoticeTone.Success => InfoBarSeverity.Success, _ => InfoBarSeverity.Informational };
        }
        Show(NoticeCard, Model.Notice is not null);
        NoticeBar.IsOpen = Model.Notice is not null;
        SayDeleted(DeletedText);
        // One of the three is at the bottom.
        var deleted = !Picking && Model.DeletedText is not null && !Model.IsLocked;
        Show(Picks, Picking);
        Show(DeletedBar, deleted);
        Show(Footer, !Picking && !deleted);
        BuildDeviceStack();

        static void Show(UIElement element, bool shows) => element.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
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
            avatar.Children.Add(new Ellipse { Style = Themed.Style(on ? "AvatarIris" : "AvatarSubtle"), StrokeThickness = 1 });
            avatar.Children.Add(new FontIcon
            {
                Glyph = Format.PlatformGlyph(m.Platform, m.Model),
                FontFamily = (FontFamily)Application.Current.Resources["Icons"],
                FontSize = 11,
                Style = Themed.Style(on ? "IconIris" : "IconSecondary"),
            });
            if (on)
            {
                avatar.Children.Add(new Ellipse
                {
                    Width = 9, Height = 9, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Style = Themed.Style("DotOnlineRinged"),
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
            more.Children.Add(new Ellipse { Style = Themed.Style("AvatarSubtle"), StrokeThickness = 1 });
            more.Children.Add(new TextBlock { Text = "+" + (others.Count - 4), FontSize = 10, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            DeviceStack.Children.Add(more);
        }
        Name(DevicesButton, Model.StatusLine);
    }

    void DevicesButton_Click(object sender, RoutedEventArgs e) => Leave(() => Host.ShowSettings("devices"));

    void AddDevice_Click(object sender, RoutedEventArgs e) => AddDevice();

    void Resume_Click(object sender, RoutedEventArgs e) => ResumeSyncing();

    void FooterPause_Click(object sender, RoutedEventArgs e)
    {
        if (Model.Settings.Paused) Model.SetPaused(false);
        else _pauseMenu.ShowAt(FooterPause);
    }

    // ------------------------------------------------------------------ what is asked

    private protected override void Open(HistoryDialog dialog)
    {
        DialogFrame.Child = dialog;
        DialogLayer.Visibility = Visibility.Visible;
        Motion.Appear(DialogLayer, 0);
    }

    private protected override void Remove(HistoryDialog dialog)
    {
        DialogLayer.Visibility = Visibility.Collapsed;
        DialogFrame.Child = null;
    }

    private protected override KeywordEditor NewKeywordEditor(ClipItem item) => new(item, isLine: false);

    /// <summary>Every change is saved at once, so there is nothing to cancel.</summary>
    private protected override Task ShowAsync(KeywordEditor keywords)
    {
        var dialog = new HistoryDialog(Loc.S("KeywordsTitle"), keywords.Content, keywords.Field, Loc.S("Done"), cancel: null);
        keywords.Done += () => dialog.Close();
        return AskAsync(dialog);
    }
}
