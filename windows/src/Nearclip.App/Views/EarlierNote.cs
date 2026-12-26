using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>"Get the earlier history" for a device that was added without it, and how far that is (DESIGN.md §11.3). It stands above the history and in the settings, and as a rule
/// there is nothing to say. Screen readers find it like anything else, as it is no news.</summary>
public sealed partial class EarlierNote : Grid
{
    static AppModel Model => AppHost.Current.Model;

    readonly Button _get, _close;
    readonly TextBlock _title = Text("HistoryGet", 13), _info = Text("HistoryGetInfo", 12, "TextSecondary"), _problem = Text("HistoryGetOffline", 12, "TextWarning");
    readonly TextBlock _count = Text("HistoryGetting", 13), _done = Text("HistoryGot", 13);
    readonly ProgressBar _bar = new() { MinWidth = 110, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _progress = new() { Spacing = 6, Margin = new Thickness(10, 7, 10, 9) };
    readonly StackPanel _isHere = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 7, 10, 8) };

    /// <summary>There it cannot be closed, and it says itself why nothing comes.</summary>
    internal bool IsInSettings { get; init; }

    /// <summary>The button that had the focus is gone.</summary>
    internal event Action? Used;

    public EarlierNote()
    {
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _title.FontWeight = Loc.Strong;
        _problem.Visibility = Visibility.Collapsed;
        foreach (var text in new[] { _title, _info, _problem }) words.Children.Add(text);
        var offer = new Grid { ColumnSpacing = 10 };
        offer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        offer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        offer.Children.Add(Icon("\uE896", 14, "IconIris"));
        offer.Children.Add(words);
        SetColumn(words, 1);
        _get = new Button { Content = offer, Padding = new Thickness(10, 6, 8, 7), Style = Themed.Style("RowButton") };
        AutomationProperties.SetName(_get, Loc.Plain(_title.Text));
        AutomationProperties.SetHelpText(_get, Loc.Plain(_info.Text));
        AutomationProperties.SetAutomationId(_get, "HistoryGet");
        _get.Click += (_, _) => Get();
        _close = new Button { Content = Icon("\uE711", 11, null), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), Style = Themed.Style("SubtleIconButton") };
        AutomationProperties.SetName(_close, Loc.Plain(Loc.S("Toast_NotNow")));
        ToolTipService.SetToolTip(_close, Loc.S("Toast_NotNow"));
        _close.Click += (_, _) =>
        {
            Model.CloseHistoryOffer();
            Used?.Invoke();
        };
        SetColumn(_close, 1);
        AutomationProperties.SetName(_bar, Loc.Plain(_title.Text));
        AutomationProperties.SetAutomationId(_count, "HistoryGetting");
        AutomationProperties.SetAutomationId(_done, "HistoryGot");
        _progress.Children.Add(_count);
        _progress.Children.Add(_bar);
        _isHere.Children.Add(Icon("\uEC61", 15, "IconOnline"));
        _isHere.Children.Add(_done);
        foreach (var part in new UIElement[] { _get, _close, _progress, _isHere }) Children.Add(part);
    }

    /// <summary>In one line, above the row of cards.</summary>
    internal void MakeLow()
    {
        _info.Visibility = Visibility.Collapsed;
        ToolTipService.SetToolTip(_get, _info.Text);
        _progress.Orientation = Orientation.Horizontal;
        _progress.Spacing = 10;
        _progress.Margin = _isHere.Margin = default;
        foreach (var text in new[] { _title, _count, _done }) text.FontSize = 12;
    }

    static TextBlock Text(string key, double size, string? style = null)
    {
        var text = new TextBlock { Text = Loc.S(key), FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        if (style is not null) text.Style = Themed.Style(style);
        return text;
    }

    static FontIcon Icon(string glyph, double size, string? style)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        if (style is not null) icon.Style = Themed.Style(style);
        return icon;
    }

    /// <summary>Shows what there is to say now. False: nothing.</summary>
    internal bool Refresh()
    {
        var progress = Model.HistoryProgress;
        var isHere = progress is null && Model.IsHistoryHere;
        var offers = progress is null && !isHere && Model.LacksHistory && (IsInSettings || !Model.Settings.HistoryOfferClosed);
        if (progress is var (received, total))
        {
            _count.Text = Loc.F("HistoryGetting", received.ToString("N0", CultureInfo.CurrentUICulture), total.ToString("N0", CultureInfo.CurrentUICulture));
            _bar.IsIndeterminate = total == 0;
            (_bar.Maximum, _bar.Value) = (Math.Max(total, 1), received);
        }
        Show(_progress, progress is not null);
        Show(_isHere, isHere);
        Show(_get, offers);
        Show(_close, offers && !IsInSettings);
        var shows = progress is not null || isHere || offers;
        Show(this, shows);
        return shows;

        static void Show(UIElement part, bool shows) => part.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
    }

    void Get()
    {
        var problem = Model.GetEarlierHistory();
        if (problem is null) Used?.Invoke();
        else if (!IsInSettings) Model.Show(problem, NoticeTone.Warning);
        else
        {
            _problem.Text = problem;
            _problem.Visibility = Visibility.Visible;
            Narration.Say(_problem, problem);
        }
    }
}
