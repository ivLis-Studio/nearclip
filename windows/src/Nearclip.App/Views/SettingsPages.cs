using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;

namespace Nearclip.App.Views;

/// <summary>Builds the pages of the settings from Windows 11 setting cards (DESIGN.md §12.2). Every row takes its words from a <see cref="SettingsItem"/>, and the search goes through the same
/// ones.</summary>
internal sealed partial class SettingsPages
{
    readonly SettingsWindow _window;
    /// <summary>The rows of the page that shows, each with what lights it up.</summary>
    readonly Dictionary<SettingsItem, (Grid Row, Border Light)> _rows = [];

    static AppHost Host => AppHost.Current;
    static AppModel Model => AppHost.Current.Model;
    static AppSettings S => AppHost.Current.Settings;

    public SettingsPages(SettingsWindow window) => _window = window;

    static Style St(string key) => Themed.Style(key);

    public FrameworkElement Build(SettingsPage page)
    {
        _rows.Clear();
        var p = new StackPanel { Spacing = 4 };
        p.Children.Add(Title(page.Title));
        p.Children.Add(new TextBlock { Text = page.Info, Style = St("SecondaryText") });
        Action<StackPanel> fill = page.Name switch
        {
            "devices" => AddDevices,
            "window" => AddHistoryWindow,
            "exchange" => AddExchange,
            "keeping" => AddKeeping,
            "privacy" => AddPrivacy,
            "keys" => AddKeys,
            _ => AddGeneral,
        };
        fill(p);
        return p;
    }

    public void OnModelChanged(SettingsPage page, ModelChange change)
    {
        bool Has(ModelChange any) => (change & any) != 0;
        switch (page.Name)
        {
            case "devices":
                if (Has(ModelChange.Members | ModelChange.Online | ModelChange.Network | ModelChange.Identity | ModelChange.Settings | ModelChange.Battery)) RefreshDevices();
                if (Has(ModelChange.Remote | ModelChange.Settings)) RefreshRemote();
                break;
            case "window" when Has(ModelChange.Settings):
                RefreshCardSize();
                break;
            case "exchange" when Has(ModelChange.Settings):
                RefreshPause();
                RefreshFolder();
                break;
            case "keeping":
                if (Has(ModelChange.History | ModelChange.Transfers)) RefreshStorage();
                if (Has(ModelChange.Members | ModelChange.Online | ModelChange.Earlier)) RefreshEarlier();
                if (Has(ModelChange.Members | ModelChange.Settings | ModelChange.FolderRules)) RefreshRules();
                break;
            case "keys" when Has(ModelChange.History | ModelChange.Settings):
                RefreshItemKeys();
                break;
        }
    }

    // ------------------------------------------------------------------ building blocks

    static TextBlock Title(string title) => new() { Text = title, Style = St("PageTitleStyle"), FontWeight = Loc.Strong };

    static TextBlock Section(string title) => new() { Text = title, Style = St("SectionHeaderStyle"), FontWeight = Loc.Strong };

    /// <summary>What a group is about, under its title.</summary>
    static TextBlock SectionInfo(string text) => new() { Text = text, Style = St("SecondaryText"), Margin = new Thickness(1, 0, 0, 6) };

    /// <summary>Before cards that belong together and need no title for that.</summary>
    static Border Gap() => new() { Height = 14 };

    /// <summary>Something on the page that the search can lead to.</summary>
    /// <param name="beyond">How far the light goes beyond it.</param>
    Grid Row(SettingsItem item, UIElement content, double beyond = 0)
    {
        var light = new Border { Style = St("Glow"), Margin = new Thickness(-beyond), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        var row = new Grid();
        row.Children.Add(content);
        row.Children.Add(light);
        _rows[item] = (row, light);
        return row;
    }

    /// <summary>Null: the page has no such row right now.</summary>
    public (Grid Row, Border Light)? RowOf(SettingsItem item) => _rows.TryGetValue(item, out var row) ? row : null;

    static SettingsCard Card(string glyph, string header, string description = "", object? content = null) =>
        new() { Glyph = glyph, Header = header, Description = description, Content = content };

    /// <summary>The card of a setting, with what changes it.</summary>
    SettingsCard Add(StackPanel page, SettingsItem item, object? content = null)
    {
        var card = Card(item.Glyph, item.Title, item.Detail, content);
        page.Children.Add(Row(item, card));
        return card;
    }

    /// <summary>The card of a setting that is on or off.</summary>
    /// <param name="tag">What stands before the switch, in a frame.</param>
    (SettingsCard Card, ToggleSwitch Switch) AddSwitch(StackPanel page, SettingsItem item, bool value, Action<bool> changed, bool enabled = true, string? tag = null)
    {
        var toggle = Toggle(value, changed, item.Title, enabled);
        if (tag is not null) toggle.Children.Insert(0, new Border
        {
            Style = St("TileIris"), CornerRadius = new CornerRadius(9), Padding = new Thickness(8, 1, 8, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = tag, FontSize = 11, FontWeight = Loc.Strong, Style = St("TextIris") },
        });
        return (Add(page, item, toggle), toggle.Children.OfType<ToggleSwitch>().First());
    }

    /// <summary>For a setting that only the app itself looks at.</summary>
    static Action<bool> Saved(Action<bool> set) => on =>
    {
        set(on);
        Model.SaveSettings();
    };

    /// <summary>"On ◯" toggle like Windows Settings (label left of the switch).</summary>
    static StackPanel Toggle(bool value, Action<bool> changed, string name, bool enabled = true)
    {
        var label = new TextBlock { Text = Loc.S(value ? "On" : "Off"), VerticalAlignment = VerticalAlignment.Center, Style = St("TextSecondary") };
        var sw = BareSwitch.New(value);
        sw.IsEnabled = enabled;
        AutomationProperties.SetName(sw, Loc.Plain(name));
        sw.Toggled += (_, _) =>
        {
            label.Text = Loc.S(sw.IsOn ? "On" : "Off");
            changed(sw.IsOn);
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        row.Children.Add(label);
        row.Children.Add(sw);
        return row;
    }

    /// <summary>One of several choices, like the boxes in Windows Settings.</summary>
    static ComboBox Choice(string name, double width, IEnumerable<object> choices, int current, Action<int> changed)
    {
        var box = new ComboBox { MinWidth = width };
        foreach (var choice in choices) box.Items.Add(choice);
        box.SelectedIndex = Math.Max(0, current);
        AutomationProperties.SetName(box, Loc.Plain(name));
        box.SelectionChanged += (_, _) => changed(Math.Max(0, box.SelectedIndex));
        return box;
    }

    /// <summary>A line of a list that is all on one card, with something at its right.</summary>
    static Grid Line(string text, FrameworkElement aside)
    {
        var line = new Grid { MinHeight = 38, ColumnSpacing = 18 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        aside.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(aside, 1);
        line.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(aside);
        return line;
    }

    /// <summary>"+ New rule", for a list above it.</summary>
    static StackPanel Plus(string text)
    {
        var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        words.Children.Add(new FontIcon { Glyph = "\uE710", FontSize = 12 });
        words.Children.Add(new TextBlock { Text = text });
        return words;
    }

    /// <summary>A card that leads to something when it is clicked.</summary>
    /// <param name="aside">Stands at its right.</param>
    static (Border Card, Button Button) Link(string glyph, UIElement text, string? aside, string name, string id, Action open)
    {
        var row = new Grid { ColumnSpacing = 18 };
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        UIElement?[] parts =
        [
            new FontIcon { Glyph = glyph, FontSize = 20, Style = St("IconIris") }, text,
            aside is null ? null : new TextBlock { Text = aside, FontSize = 12, Style = St("TextSecondary"), VerticalAlignment = VerticalAlignment.Center },
            new FontIcon { Glyph = "\uE76C", FontSize = 12, Style = St("IconSecondary") },
        ];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i] is not FrameworkElement part) continue;
            Grid.SetColumn(part, i);
            row.Children.Add(part);
        }
        var button = new Button { Content = row, MinHeight = 62, Padding = new Thickness(18, 11, 16, 12), Style = St("RowButton") };
        AutomationProperties.SetName(button, Loc.Plain(name));
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) => open();
        return (new Border { Child = button, CornerRadius = new CornerRadius(4), Style = St("CardBorder") }, button);
    }

    /// <summary>Builds rows again when they say something else now. The keys go on where they were: at the same button, or at the next one when that is gone.</summary>
    /// <param name="shown">What the rows said until now.</param>
    void Renew(StackPanel rows, ref List<string>? shown, List<string> says, Func<IEnumerable<UIElement>> build)
    {
        if (shown?.SequenceEqual(says) == true) return;
        shown = says;
        var hasFocus = _window.DialogRoot is { } root && Tree.IsWithin(FocusManager.GetFocusedElement(root), rows);
        var at = Math.Max(0, Buttons().FindIndex(button => button.FocusState != FocusState.Unfocused));
        rows.Children.Clear();
        foreach (var row in build()) rows.Children.Add(row);
        if (!hasFocus) return;
        rows.UpdateLayout();
        var buttons = Buttons();
        if (buttons.Count > 0) buttons[Math.Min(at, buttons.Count - 1)].Focus(FocusState.Programmatic);

        List<Button> Buttons() => Tree.In(rows).OfType<Button>().ToList();
    }

    ContentDialog Dialog(string title, string body, string primary)
    {
        return new ContentDialog
        {
            XamlRoot = _window.DialogRoot,
            RequestedTheme = ((FrameworkElement)_window.Content).ActualTheme,
            Language = Loc.FontLanguage,
            Title = Emphasis.Title(title),
            Content = new TextBlock { Text = body, TextWrapping = TextWrapping.WrapWholeWords },
            PrimaryButtonText = primary,
            CloseButtonText = Loc.S("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
    }

    // ------------------------------------------------------------------ App lock (DESIGN.md §7.3)

    bool _isUnlocking;

    /// <summary>The rules say what is in the folders, and the shortcuts what is pinned. So for App lock these pages count as the history while the user is looking at them.</summary>
    /// <param name="at">The page that the user looks at; null: another window has the keys.</param>
    public void Look(SettingsPage? at)
    {
        // That can be the one of Windows Hello.
        if (_isUnlocking) return;
        if (at?.Name is "keeping" or "keys") Model.HistoryShown(this);
        else Model.HistoryHidden(this);
    }

    /// <summary>The history is locked by now.</summary>
    public void Cover(SettingsPage page)
    {
        if (page.Name == "keeping") RefreshRules();
        if (page.Name == "keys") RefreshItemKeys();
    }

    /// <summary>In place of what App lock hides.</summary>
    SettingsCard LockCard()
    {
        var unlock = new Button { Content = Loc.S("Unlock") };
        unlock.Click += (_, _) => _ = UnlockAsync();
        return Card("\uE72E", Loc.S("Locked_Title"), "", unlock);
    }

    async Task UnlockAsync()
    {
        _isUnlocking = true;
        try { await Model.UnlockAsync(WindowHelper.Hwnd(_window)); }
        finally { _isUnlocking = false; }
    }
}
