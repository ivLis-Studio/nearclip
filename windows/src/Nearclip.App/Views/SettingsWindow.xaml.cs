using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;

namespace Nearclip.App.Views;

/// <summary>Settings (DESIGN.md §4.5–4.6) in the Windows 11 Settings style: NavigationView + setting cards.</summary>
public sealed partial class SettingsWindow : Window
{
    SettingsPages? _pages;
    string _page = "general";
    bool _initialFocusDone;

    public SettingsWindow()
    {
        InitializeComponent();
        Title = Loc.Raw("SettingsTitle");
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        WindowHelper.SetIcon(this);
        WindowHelper.CenterOnScreen(this, 940 * WindowHelper.Growth, 680 * WindowHelper.Growth);
        foreach (var item in Nav.MenuItems.OfType<NavigationViewItem>()) item.Loaded += (_, _) => MakeRoomFor(item);
        _pages = new SettingsPages(this);
        AppHost.Current.Model.Changed += OnChanged;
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
            AppHost.Current.Model.Changed -= OnChanged;
            _pages?.Look(null);
            _pages?.Detach();
        };
        Activated += (_, e) => _pages?.Look(e.WindowActivationState == WindowActivationState.Deactivated ? null : _page);
    }

    void OnChanged(ModelChange change) => _pages?.OnModelChanged(_page, change);

    /// <summary>The history is locked by now, and so is what tells of it here.</summary>
    internal void Cover() => _pages?.Cover(_page);

    /// <summary>With large text the name of a page can be longer than the pane is wide.</summary>
    void MakeRoomFor(NavigationViewItem item)
    {
        item.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        // The items have a margin on both sides.
        Nav.OpenPaneLength = Math.Max(Nav.OpenPaneLength, Math.Ceiling(item.DesiredSize.Width) + 8);
        item.InvalidateMeasure();
    }

    public void Navigate(string page)
    {
        var item = page switch
        {
            "devices" => NavDevices,
            "window" => NavWindow,
            "privacy" => NavPrivacy,
            "history" => NavHistory,
            "about" => NavAbout,
            _ => NavGeneral,
        };
        if (ReferenceEquals(Nav.SelectedItem, item)) Show(page);
        else Nav.SelectedItem = item;
        // Keep keyboard focus on the selected page when the window already has focus (programmatic navigation
        // would otherwise leave it on the previous item).
        if (_initialFocusDone) item.Focus(FocusState.Programmatic);
    }

    void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: string tag }) Show(tag);
    }

    void Show(string page)
    {
        _page = page;
        _pages?.Look(page);
        PageHost.Content = _pages?.Build(page);
        PageScroll.ChangeView(null, 0, null, true);
    }

    /// <summary>The rule that fills a folder, or a new one for it (DESIGN.md §11.4).</summary>
    internal async void EditRule(string folder)
    {
        await WindowHelper.LoadedAsync(this);
        if (_pages is not null) await _pages.EditRuleAsync(folder);
    }

    internal XamlRoot? DialogRoot => Content.XamlRoot;
}
