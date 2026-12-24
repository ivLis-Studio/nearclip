using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>What a device gets (DESIGN.md §9.12): a switch for every kind, and the hours in which something has to be copied.</summary>
internal sealed class RuleEditor
{
    /// <summary>Weekdays from nine to six, until the user says something else.</summary>
    static readonly RuleTimes FirstTimes = new([1, 2, 3, 4, 5], 9 * 60, 18 * 60);

    readonly Dictionary<RuleKind, ToggleSwitch> _kinds = [];
    /// <summary>What the rule of a phone says about copied files, which has no switch.</summary>
    readonly bool _takesFiles;
    readonly ToggleSwitch _limited;
    readonly Dictionary<int, ToggleButton> _days = [];
    readonly TimePicker _from, _to;

    public StackPanel View { get; } = new() { Spacing = 4 };

    public RuleEditor(DeviceRule? rule, bool computer)
    {
        _takesFiles = rule?.Takes(RuleKind.File) ?? true;
        foreach (var kind in RuleSummary.Kinds(computer)) _kinds[kind] = AddSwitch(View, Loc.S(RuleSummary.Label(kind)), rule?.Takes(kind) ?? true);
        _limited = AddSwitch(View, Loc.S("RulesTimes"), rule?.When is not null);

        var when = rule?.When ?? FirstTimes;
        var times = new StackPanel { Spacing = 12, Margin = new Thickness(0, 4, 0, 0), Visibility = _limited.IsOn ? Visibility.Visible : Visibility.Collapsed };
        _limited.Toggled += (_, _) => times.Visibility = _limited.IsOn ? Visibility.Visible : Visibility.Collapsed;
        times.Children.Add(Days(when));
        // Another device may have set a minute between two steps.
        var step = when.From % 5 == 0 && when.To % 5 == 0 ? 5 : 1;
        var hours = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        hours.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hours.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _from = AddTime(hours, "RulesFrom", when.From, step);
        _to = AddTime(hours, "RulesTo", when.To, step);
        times.Children.Add(hours);
        times.Children.Add(Caption(Loc.S("RulesTimesInfo")));
        View.Children.Add(times);
    }

    /// <summary>The rule as it is set now. Null: the device gets everything.</summary>
    public DeviceRule? Rule
    {
        get
        {
            var kinds = _kinds.Where(k => k.Value.IsOn).Select(k => k.Key).ToList();
            if (_takesFiles && !_kinds.ContainsKey(RuleKind.File)) kinds.Add(RuleKind.File);
            var when = _limited.IsOn ? new RuleTimes(_days.Where(d => d.Value.IsChecked == true).Select(d => d.Key).ToArray(), Minute(_from), Minute(_to)) : null;
            return GroupRules.CleanRule(new DeviceRule(kinds, when)) is { IsEmpty: false } rule ? rule : null;
        }
    }

    /// <summary>A row with a switch at its end, like in Windows Settings.</summary>
    public static ToggleSwitch AddSwitch(Panel panel, string label, bool on)
    {
        var row = new Grid { ColumnSpacing = 12, MinHeight = 36 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        var toggle = BareSwitch.New(on);
        AutomationProperties.SetName(toggle, Loc.Plain(label));
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);
        panel.Children.Add(row);
        return toggle;
    }

    public static TextBlock Caption(string text) => new() { Text = text, FontSize = 12, Style = Themed.Style("TextSecondary"), TextWrapping = TextWrapping.Wrap };

    /// <summary>Seven round buttons in the order of the user's calendar.</summary>
    StackPanel Days(RuleTimes when)
    {
        var size = 40 * WindowHelper.Growth;
        var names = CultureInfo.CurrentUICulture.DateTimeFormat;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var day in RuleSummary.Week(Format.Regional))
        {
            var button = new ToggleButton
            {
                Content = names.ShortestDayNames[day % 7], IsChecked = when.Days.Contains(day),
                Width = size, Height = size, MinWidth = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(size / 2),
            };
            AutomationProperties.SetName(button, names.DayNames[day % 7]);
            ToolTipService.SetToolTip(button, names.DayNames[day % 7]);
            // Hours need a day. For none at all there are the switches above.
            button.Click += (_, _) => { if (_days.Values.All(d => d.IsChecked != true)) button.IsChecked = true; };
            _days[day] = button;
            row.Children.Add(button);
        }
        var days = new StackPanel { Spacing = 6 };
        days.Children.Add(new TextBlock { Text = Loc.S("RulesDays") });
        days.Children.Add(row);
        return days;
    }

    static TimePicker AddTime(Grid grid, string label, int minute, int step)
    {
        var picker = new TimePicker { MinuteIncrement = step, SelectedTime = TimeSpan.FromMinutes(minute) };
        AutomationProperties.SetName(picker, Loc.Raw(label));
        var text = new TextBlock { Text = Loc.S(label), VerticalAlignment = VerticalAlignment.Center };
        var row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(text, row);
        Grid.SetRow(picker, row);
        Grid.SetColumn(picker, 1);
        grid.Children.Add(text);
        grid.Children.Add(picker);
        return picker;
    }

    static int Minute(TimePicker picker) => (int)(picker.SelectedTime ?? default).TotalMinutes;
}
