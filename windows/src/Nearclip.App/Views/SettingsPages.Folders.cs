using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>On the page about storage: the earlier history of the other devices (DESIGN.md §11.3), and the rules for folders that fill themselves (§11.4).</summary>
internal sealed partial class SettingsPages
{
    EarlierNote? _earlier;
    Grid? _earlierRow;
    StackPanel? _rules;
    /// <summary>What the rows say. They are built again only when that changes.</summary>
    List<string>? _shownRules;
    /// <summary>The editor of a rule while it is open.</summary>
    ContentDialog? _ruleDialog;

    Grid EarlierCard()
    {
        _earlier = new EarlierNote { IsInSettings = true };
        _earlierRow = Row(SettingsItem.Earlier, new Border { Child = _earlier, Style = St("CardBorder"), CornerRadius = new CornerRadius(4), Padding = new Thickness(6) });
        RefreshEarlier();
        return _earlierRow;
    }

    void RefreshEarlier()
    {
        if (_earlier is not null && _earlierRow is not null) _earlierRow.Visibility = _earlier.Refresh() ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ the rules

    void AddRules(StackPanel page)
    {
        page.Children.Add(Section(SettingsItem.Sorting.Title));
        page.Children.Add(SectionInfo(SettingsItem.Sorting.Detail));
        _rules = new StackPanel { Spacing = 4 };
        _shownRules = null;
        page.Children.Add(Row(SettingsItem.Sorting, _rules));
        RefreshRules();
    }

    void RefreshRules()
    {
        if (_rules is null) return;
        var isLocked = Model.IsLocked;
        if (isLocked) _ruleDialog?.Hide();
        var rules = Model.FolderRules.Select(rule => (Rule: rule, Summary: Model.SummaryOf(rule))).ToList();
        Renew(_rules, ref _shownRules, isLocked ? ["locked"] : ["open", .. rules.Select(r => r.Rule.Id + r.Rule.Folder + "\n" + r.Summary)], Rows);

        IEnumerable<UIElement> Rows()
        {
            if (isLocked)
            {
                yield return LockCard();
                yield break;
            }
            if (rules.Count == 0) yield return Card("\uE8B7", Loc.S("SortingNone"), Loc.S("SortingExample"));
            foreach (var (rule, summary) in rules) yield return RuleRow(rule, summary);
            var add = new Button { Content = Plus(Loc.S("SortingNew")), Margin = new Thickness(0, 6, 0, 0) };
            AutomationProperties.SetName(add, Loc.Plain(Loc.S("SortingNew")));
            AutomationProperties.SetAutomationId(add, "SortingNew");
            add.Click += (_, _) => _ = EditRuleAsync(null, "");
            yield return add;
        }
    }

    /// <summary>The folder, and what goes into it. A click opens the editor.</summary>
    Border RuleRow(FolderRule rule, string summary)
    {
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = rule.Folder, FontWeight = Loc.Strong, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = summary, FontSize = 12, Style = St("TextSecondary"), TextWrapping = TextWrapping.Wrap });
        return Link("\uE8B7", text, null, rule.Folder + ", " + summary, "SortingRule", () => _ = EditRuleAsync(rule, rule.Folder)).Card;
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
}
