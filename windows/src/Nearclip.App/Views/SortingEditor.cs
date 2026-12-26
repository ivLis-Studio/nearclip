using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>Which folder, and what goes into it by itself (DESIGN.md §11.4). Everything that is chosen has to fit, and what nothing is chosen for does not matter.</summary>
internal sealed class SortingEditor
{
    /// <summary>More apps than this nobody looks through.</summary>
    const int MostApps = 16;

    static AppModel Model => AppHost.Current.Model;

    readonly FolderRule _rule;
    readonly FolderChoice _folder;
    readonly Choices<ItemKind> _kinds;
    readonly Choices<string> _apps, _devices;
    readonly TextBox _words;
    readonly TextBlock _anyWords, _advice = RuleEditor.Caption("");
    readonly CheckBox _existing = new();
    /// <summary>Counts the changes: only what was found for the last one shows.</summary>
    int _turn;

    public StackPanel View { get; } = new() { Spacing = 6, MinWidth = 440 };

    /// <summary>It can be saved now, or not any more.</summary>
    public event Action? Changed;
    /// <summary>The rule goes.</summary>
    public event Action? Deleted;

    public SortingEditor(FolderRule rule, bool isNew)
    {
        _rule = rule;
        _folder = new FolderChoice(rule.Folder, canBeNone: false);
        _folder.Changed += Follow;
        View.Children.Add(_folder);
        View.Children.Add(_advice);

        _kinds = new("FilterKind", Follow);
        foreach (var kind in KindWords.All) _kinds.Add(kind, KindWords.Name(kind), KindWords.Glyph(kind), rule.Kinds?.Contains(kind) == true);
        View.Children.Add(_kinds.View);

        _words = new TextBox { Text = KeywordEditor.Joined(rule.Words ?? []), PlaceholderText = Loc.S("SortingWordsHint"), MaxLength = 700, IsSpellCheckEnabled = false };
        AutomationProperties.SetName(_words, Loc.S("SortingWords"));
        AutomationProperties.SetAutomationId(_words, "SortingWords");
        _words.TextChanged += (_, _) => Follow();
        (var heading, _anyWords) = Heading("SortingWords");
        foreach (var part in new FrameworkElement[] { heading, _words, RuleEditor.Caption(Loc.S("KeywordsCommas")) }) View.Children.Add(part);

        _apps = new("SortingApps", Follow);
        foreach (var app in rule.Apps ?? []) _apps.Add(app, app, null, isOn: true);
        View.Children.Add(_apps.View);
        _ = OfferAppsAsync();

        _devices = new("SortingDevices", Follow);
        var ids = Model.OtherMembers.Select(m => m.Id).Prepend(Model.DeviceId).Union(rule.Sources ?? []).ToList();
        // Alone, this PC is no choice.
        if (ids.Count > 1)
            foreach (var id in ids) _devices.Add(id, Model.NameOf(id), id == Model.DeviceId ? Format.PlatformGlyph(Model.Platform, Model.Me?.Model) : Model.DeviceGlyphOf(id), rule.Sources?.Contains(id) == true);
        View.Children.Add(_devices.View);

        _existing.Margin = new Thickness(0, 10, 0, 0);
        AutomationProperties.SetAutomationId(_existing, "SortingExisting");
        ShowExisting(0);
        View.Children.Add(_existing);
        if (!isNew)
        {
            var delete = new Button { Content = Loc.S("SortingDelete"), Margin = new Thickness(0, 10, 0, 0) };
            AutomationProperties.SetAutomationId(delete, "SortingDelete");
            delete.Click += (_, _) => Deleted?.Invoke();
            View.Children.Add(delete);
            View.Children.Add(RuleEditor.Caption(Loc.S("SortingDeleteInfo")));
        }
        if (Model.OlderDevices(NearclipNode.FolderRulesVersion) is { } names)
            View.Children.Add(new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Informational, Message = Loc.F("SortingOldDevices", names), Margin = new Thickness(0, 10, 0, 0) });
        Follow();
    }

    /// <summary>The rule as it is set now.</summary>
    public FolderRule Rule => _rule with
    {
        Folder = _folder.Chosen, Kinds = _kinds.Chosen, Apps = _apps.Chosen, Sources = _devices.Chosen,
        Words = KeywordEditor.Split(_words.Text).Select(word => word.Trim()).Where(word => word.Length > 0).ToList() is { Count: > 0 } words ? words : null,
    };

    /// <summary>It names a folder and at least one thing that has to fit.</summary>
    public bool IsReady => AutoFolders.Clean(Rule) is { IsDeleted: false };

    /// <summary>What is in the history already goes into the folder as well.</summary>
    public bool SortsExisting => _existing is { IsEnabled: true, IsChecked: true };

    void Follow()
    {
        var isReady = IsReady;
        _advice.Text = Loc.S(isReady ? "SortingAllFit" : "SortingNeeds");
        _advice.Style = Themed.Style(isReady ? "TextSecondary" : "TextWarning");
        _anyWords.Visibility = Rule.Words is null ? Visibility.Visible : Visibility.Collapsed;
        Changed?.Invoke();
        _ = CountAsync(isReady);
    }

    /// <summary>How many items there are already that would go into the folder. In the background, a moment after the last change.</summary>
    async Task CountAsync(bool isReady)
    {
        var turn = ++_turn;
        await Task.Delay(250);
        if (turn != _turn) return;
        var rule = Rule;
        var clips = isReady ? await Task.Run(() => Model.Node.ItemsFor(rule)) : [];
        if (turn != _turn) return;
        ShowExisting(clips.Select(Model.History.ItemOf).OfType<ClipItem>().Distinct().Count());
    }

    /// <summary>Without any it cannot be seen, but keeps its place: the dialog would grow a moment after a click, and everything in it move away under the pointer.</summary>
    void ShowExisting(int count)
    {
        var text = Loc.F("SortingExisting", count.ToString("N0", CultureInfo.CurrentUICulture));
        _existing.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(_existing, Loc.Plain(text));
        AutomationProperties.SetAccessibilityView(_existing, count > 0 ? AccessibilityView.Content : AccessibilityView.Raw);
        (_existing.IsEnabled, _existing.Opacity) = (count > 0, count > 0 ? 1 : 0);
    }

    /// <summary>The apps that things in the history were copied in, those used most first.</summary>
    async Task OfferAppsAsync()
    {
        foreach (var app in (await Model.HistoryAppsAsync()).Except(_rule.Apps ?? []).Take(MostApps)) _apps.Add(app, app, null, isOn: false);
    }

    /// <summary>What a condition looks at, with "Any" behind it as long as nothing is chosen.</summary>
    static (StackPanel Row, TextBlock Any) Heading(string key)
    {
        var any = new TextBlock { Text = Loc.S("SortingAny"), Style = Themed.Style("TextSecondary") };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(new TextBlock { Text = Loc.S(key), FontWeight = Loc.Strong });
        row.Children.Add(any);
        return (row, any);
    }

    /// <summary>The buttons for one condition, which go on and off. Without any there is nothing to see of it.</summary>
    sealed class Choices<T>
    {
        readonly string _heading;
        readonly Action _changed;
        readonly TextBlock _any;
        readonly WrapPanel _panel = new() { Spacing = 6 };
        readonly List<(T Choice, ToggleButton Button)> _buttons = [];

        public StackPanel View { get; } = new() { Spacing = 6, Visibility = Visibility.Collapsed };

        public Choices(string heading, Action changed)
        {
            (_heading, _changed) = (heading, changed);
            (var row, _any) = Heading(heading);
            View.Children.Add(row);
            View.Children.Add(_panel);
        }

        /// <summary>Null: it does not matter.</summary>
        public IReadOnlyList<T>? Chosen => _buttons.Where(b => b.Button.IsChecked == true).Select(b => b.Choice).ToList() is { Count: > 0 } chosen ? chosen : null;

        public void Add(T choice, string name, string? glyph, bool isOn)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            if (glyph is not null) content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13 });
            content.Children.Add(new TextBlock { Text = name, MaxWidth = 260 * WindowHelper.Growth, TextTrimming = TextTrimming.CharacterEllipsis });
            var button = new ToggleButton { Content = content, IsChecked = isOn, Padding = new Thickness(12, 4, 12, 5), CornerRadius = new CornerRadius(15) };
            AutomationProperties.SetName(button, Loc.Plain(name));
            AutomationProperties.SetHelpText(button, Loc.Plain(Loc.S(_heading)));
            button.Click += (_, _) =>
            {
                ShowAny();
                _changed();
            };
            _buttons.Add((choice, button));
            _panel.Children.Add(button);
            View.Visibility = Visibility.Visible;
            ShowAny();
        }

        void ShowAny() => _any.Visibility = Chosen is null ? Visibility.Visible : Visibility.Collapsed;
    }
}
