using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>On the History page: the earlier history of the other devices (DESIGN.md §11.3), and the rules for folders that fill themselves (§11.4).</summary>
internal sealed partial class SettingsPages
{
    EarlierNote? _earlier;
    Border? _earlierCard;
    StackPanel? _rules;
    /// <summary>What the rows say. They are built again only when that changes.</summary>
    List<string>? _shownRules;
    /// <summary>The editor of a rule while it is open.</summary>
    ContentDialog? _ruleDialog;

    Border EarlierCard()
    {
        _earlier = new EarlierNote { IsInSettings = true };
        _earlierCard = new Border { Child = _earlier, Style = St("CardBorder"), CornerRadius = new CornerRadius(4), Padding = new Thickness(6), Margin = new Thickness(0, 12, 0, 0) };
        RefreshEarlier();
        return _earlierCard;
    }

    void RefreshEarlier()
    {
        if (_earlier is not null && _earlierCard is not null) _earlierCard.Visibility = _earlier.Refresh() ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ the rules

    void AddRules(StackPanel page)
    {
        page.Children.Add(Section(Loc.S("SortingTitle")));
        page.Children.Add(new TextBlock { Text = Loc.S("SortingInfo"), Style = St("SecondaryText"), Margin = new Thickness(1, 0, 0, 6) });
        _rules = new StackPanel { Spacing = 4 };
        _shownRules = null;
        page.Children.Add(_rules);
        RefreshRules();
    }

    void RefreshRules()
    {
        if (_rules is null) return;
        var isLocked = Model.IsLocked;
        if (isLocked) _ruleDialog?.Hide();
        var rules = Model.FolderRules.Select(rule => (Rule: rule, Summary: Model.SummaryOf(rule))).ToList();
        List<string> shown = isLocked ? ["locked"] : ["open", .. rules.Select(r => r.Rule.Id + r.Rule.Folder + "\n" + r.Summary)];
        if (_shownRules?.SequenceEqual(shown) == true) return;
        _shownRules = shown;
        // After a change the keys go on where they were: at the rule, or at the next one when that is gone.
        var hasFocus = _window.DialogRoot is { } root && Tree.IsWithin(FocusManager.GetFocusedElement(root), _rules);
        var at = Math.Max(0, Buttons().FindIndex(button => button.FocusState != FocusState.Unfocused));
        _rules.Children.Clear();
        if (isLocked)
        {
            var unlock = new Button { Content = Loc.S("Unlock") };
            unlock.Click += (_, _) => _ = UnlockAsync();
            _rules.Children.Add(Card("\uE72E", Loc.S("Locked_Title"), "", unlock));
            return;
        }
        if (rules.Count == 0) _rules.Children.Add(Card("\uE8B7", Loc.S("SortingNone"), Loc.S("SortingExample")));
        foreach (var (rule, summary) in rules) _rules.Children.Add(RuleRow(rule, summary));
        var add = new Button { Margin = new Thickness(0, 6, 0, 0) };
        var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        words.Children.Add(new FontIcon { Glyph = "\uE710", FontSize = 12 });
        words.Children.Add(new TextBlock { Text = Loc.S("SortingNew") });
        add.Content = words;
        AutomationProperties.SetName(add, Loc.Plain(Loc.S("SortingNew")));
        AutomationProperties.SetAutomationId(add, "SortingNew");
        add.Click += (_, _) => _ = EditRuleAsync(null, "");
        _rules.Children.Add(add);
        if (!hasFocus) return;
        _rules.UpdateLayout();
        var buttons = Buttons();
        buttons[Math.Min(at, buttons.Count - 1)].Focus(FocusState.Programmatic);

        // The rules, and the one for the next.
        List<Button> Buttons() => _rules.Children.Select(row => row as Button ?? (row as Border)?.Child as Button).OfType<Button>().ToList();
    }

    /// <summary>The folder, and what goes into it. A click opens the editor.</summary>
    Border RuleRow(FolderRule rule, string summary)
    {
        var row = new Grid { ColumnSpacing = 18 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = rule.Folder, FontWeight = Loc.Strong, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = summary, FontSize = 12, Style = St("TextSecondary"), TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        var chevron = new FontIcon { Glyph = "\uE76C", FontSize = 12, Style = St("IconSecondary") };
        Grid.SetColumn(chevron, 2);
        row.Children.Add(new FontIcon { Glyph = "\uE8B7", FontSize = 20, Style = St("IconIris") });
        row.Children.Add(text);
        row.Children.Add(chevron);
        var button = new Button { Content = row, MinHeight = 62, Padding = new Thickness(18, 11, 16, 12), Style = St("RowButton") };
        AutomationProperties.SetName(button, Loc.Plain(rule.Folder + ", " + summary));
        AutomationProperties.SetAutomationId(button, "SortingRule");
        button.Click += (_, _) => _ = EditRuleAsync(rule, rule.Folder);
        return new Border { Child = button, CornerRadius = new CornerRadius(4), Style = St("CardBorder") };
    }

    /// <summary>The rule of a folder, or a new one for it.</summary>
    public Task EditRuleAsync(string folder) => EditRuleAsync(Model.FolderRules.FirstOrDefault(rule => rule.Folder == folder), folder);

    /// <param name="known">Null: a new one.</param>
    async Task EditRuleAsync(FolderRule? known, string folder)
    {
        var rule = known ?? new FolderRule(Ids.New(), folder);
        var editor = new SortingEditor(rule, isNew: known is null);
        var dialog = SaveDialog(Loc.S(known is null ? "SortingNew" : "SortingEdit"), editor.View);
        dialog.IsPrimaryButtonEnabled = editor.IsReady;
        editor.Changed += () => dialog.IsPrimaryButtonEnabled = editor.IsReady;
        editor.Deleted += () =>
        {
            dialog.Hide();
            // Without a folder a rule is deleted, and what is in that stays.
            Model.SaveRule(rule with { Folder = "" }, sorts: false);
        };
        _ruleDialog = dialog;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) Model.SaveRule(editor.Rule, editor.SortsExisting);
        }
        // The window shows another dialog.
        catch (Exception e) { Log.Write("rule of a folder: " + e.Message); }
        finally { _ruleDialog = null; }
    }

    // ------------------------------------------------------------------ App lock (DESIGN.md §7.3)

    bool _isUnlocking;

    /// <summary>The rules say what is in the folders. So for App lock this page counts as the history while the user is looking at it.</summary>
    /// <param name="at">The page that the user looks at; null: another window has the keys.</param>
    public void Look(string? at)
    {
        // That can be the one of Windows Hello.
        if (_isUnlocking) return;
        if (at == "history") Model.HistoryShown(this);
        else Model.HistoryHidden(this);
    }

    async Task UnlockAsync()
    {
        _isUnlocking = true;
        try { await Model.UnlockAsync(WindowHelper.Hwnd(_window)); }
        finally { _isUnlocking = false; }
    }

    /// <summary>The history is locked by now.</summary>
    public void Cover(string page)
    {
        if (page == "history") RefreshRules();
    }
}
