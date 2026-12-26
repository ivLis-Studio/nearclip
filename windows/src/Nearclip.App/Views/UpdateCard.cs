using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>A new version, as the first thing on the page General, and how far it has come (DESIGN.md §12.3). There is one button for everything, so that it keeps the focus.</summary>
internal sealed partial class UpdateCard : Grid
{
    static Updates Updates => AppHost.Current.Updates;

    readonly FontIcon _sign = new() { FontSize = 24, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _title = new() { FontWeight = Loc.Strong, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _info = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Style = Themed.Style("TextSecondary") };
    readonly ProgressBar _bar = new() { Margin = new Thickness(0, 7, 0, 5) };
    readonly HyperlinkButton _page = new() { FontSize = 12, Padding = new Thickness(5, 2, 5, 3), Margin = new Thickness(-6, 2, 0, -4) };
    readonly Button _button = new() { MinWidth = 100, VerticalAlignment = VerticalAlignment.Center };
    UpdateStep _step;
    TimeSpan _pressed;

    public UpdateCard()
    {
        (Style, CornerRadius, Padding, ColumnSpacing) = (Themed.Style("CardGrid"), new CornerRadius(4), new Thickness(18, 14, 16, 14), 18);
        foreach (var width in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        foreach (var part in new UIElement[] { _title, _info, _bar, _page }) text.Children.Add(part);
        SetColumn(text, 1);
        SetColumn(_button, 2);
        foreach (var part in new UIElement[] { _sign, text, _button }) Children.Add(part);
        foreach (var (part, id) in new (DependencyObject, string)[] { (_title, "UpdateTitle"), (_info, "UpdateState"), (_bar, "UpdateBar"), (_page, "UpdatePage"), (_button, "UpdateButton") })
            AutomationProperties.SetAutomationId(part, id);
        _page.Click += (_, _) => AppHost.Current.OpenUrl(Updates.Page);
        _button.Click += (_, _) =>
        {
            // By the second click of a double click the button is another one.
            if (Clock.Running - _pressed < TimeSpan.FromMilliseconds(500)) return;
            _pressed = Clock.Running;
            if (_step == UpdateStep.Loading) Updates.Cancel();
            else _ = Updates.UpdateAsync();
        };
        Loaded += (_, _) => Say();
        Refresh();
    }

    /// <summary>Shows what there is to say now.</summary>
    internal void Refresh()
    {
        var before = _step;
        _step = Updates.Step;
        var (isLoading, isDone) = (_step == UpdateStep.Loading, _step == UpdateStep.Done);
        var isBusy = isLoading || _step == UpdateStep.Installing;
        var hasFailed = _step is UpdateStep.Failed or UpdateStep.Untrusted or UpdateStep.Folder;
        Show(this, isDone || Updates.New is not null);
        (_sign.Glyph, _sign.Style) = isDone ? ("\uEC61", Themed.Style("IconOnline")) : hasFailed ? ("\uE7BA", Themed.Style("IconWarning")) : ("\uE896", Themed.Style("IconIris"));
        _title.Text = isDone ? Loc.F("UpdateDone", AppHost.AppVersion) : NewsDot.News ?? "";
        _info.Text = _step switch
        {
            UpdateStep.None => Loc.S("UpdateInfo"),
            UpdateStep.Loading => Loc.F("UpdateLoading", Updates.Size > 0 ? Format.Megabytes(Updates.Received, Updates.Size) : ""),
            UpdateStep.Done => "",
            _ => Loc.S("Update" + _step),
        };
        Show(_info, !isDone);
        Show(_bar, isBusy);
        // Out of sight it would go on moving.
        _bar.IsIndeterminate = isBusy && !(isLoading && Updates.Size > 0);
        (_bar.Maximum, _bar.Value) = (Math.Max(Updates.Size, 1), Updates.Received);
        AutomationProperties.SetName(_bar, Loc.Plain(_title.Text));
        Show(_page, !isBusy);
        _page.Content = Loc.S(hasFailed ? "UpdateByHand" : "UpdateNotes");
        Show(_button, isLoading || !isBusy && !isDone);
        _button.Content = Loc.S(isLoading ? "Cancel" : hasFailed ? "Files_Retry" : "UpdateNow");
        _button.Style = Themed.Style(_step == UpdateStep.None ? "AccentButtonStyle" : "DefaultButtonStyle");
        if (_step != before) Say();

        static void Show(UIElement part, bool shows) => part.Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>For screen readers, as the focus is on the button at most.</summary>
    void Say()
    {
        if (IsLoaded && _step != UpdateStep.None) Narration.Say(_title, _title.Text + ". " + _info.Text);
    }
}
