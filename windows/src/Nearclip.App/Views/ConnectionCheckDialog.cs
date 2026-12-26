using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;

namespace Nearclip.App.Views;

/// <summary>"Check connection" (DESIGN.md §8.7): what stands between this PC and the others, most urgent first, with a button
/// where one helps.</summary>
internal sealed class ConnectionCheckDialog
{
    readonly ContentDialog _dialog;
    readonly StackPanel _list = new() { Spacing = 16 };
    /// <summary>Shows the settings where Remote connection is set up.</summary>
    readonly Action _showRemote;
    bool _running, _closed;

    static AppHost Host => AppHost.Current;
    static AppModel Model => AppHost.Current.Model;

    ConnectionCheckDialog(XamlRoot? root, ElementTheme theme, Action showRemote)
    {
        _showRemote = showRemote;
        _dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = theme,
            Language = Loc.FontLanguage,
            Title = Emphasis.Title(Loc.S("CheckTitle")),
            Content = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 120, Padding = new Thickness(0, 0, 12, 0) },
            PrimaryButtonText = Loc.S("CheckAgain"),
            CloseButtonText = Loc.S("Done"),
            DefaultButton = ContentDialogButton.Close,
        };
        _dialog.PrimaryButtonClick += (_, e) =>
        {
            e.Cancel = true; // it stays open for the result
            Run();
        };
        _dialog.Closed += (_, _) => _closed = true;
    }

    public static async Task ShowAsync(XamlRoot? root, ElementTheme theme, Action showRemote)
    {
        var check = new ConnectionCheckDialog(root, theme, showRemote);
        check.Run();
        await check._dialog.ShowAsync();
    }

    async void Run()
    {
        if (_running) return;
        _running = true;
        _dialog.IsPrimaryButtonEnabled = false;
        _list.Children.Clear();
        var running = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        running.Children.Add(new ProgressRing { IsActive = true, Width = 18, Height = 18 });
        running.Children.Add(new TextBlock { Text = Loc.S("CheckRunning"), Style = Themed.Style("TextSecondary"), VerticalAlignment = VerticalAlignment.Center });
        _list.Children.Add(running);
        List<CheckFinding>? findings = null;
        try { findings = await Model.CheckConnectionAsync(); }
        catch (Exception e) { Log.Write("connection check: " + e); }
        _running = false;
        if (_closed) return;
        _dialog.IsPrimaryButtonEnabled = true;
        _list.Children.Clear();
        if (findings is null) return;
        if (findings.All(f => f.Tone == CheckTone.Good)) findings = [new CheckFinding(CheckTone.Good, Loc.S("CheckOk")), .. findings];
        foreach (var finding in findings) _list.Children.Add(Row(finding));
        Narration.Say(_dialog, string.Join(". ", findings.Select(f => f.Title)));
    }

    Grid Row(CheckFinding finding)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var (glyph, style) = finding.Tone switch
        {
            CheckTone.Problem => ("\uEA39", "IconError"),
            CheckTone.Good => ("\uE930", "IconOnline"),
            _ => ("\uE7BA", "IconWarning"),
        };
        row.Children.Add(new FontIcon
        {
            Glyph = glyph, FontSize = 18, FontFamily = (FontFamily)Application.Current.Resources["Icons"], Style = Themed.Style(style),
            VerticalAlignment = VerticalAlignment.Top,
        });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = finding.Title, FontWeight = Loc.Strong, TextWrapping = TextWrapping.Wrap });
        if (finding.Detail.Length > 0)
            text.Children.Add(new TextBlock { Text = finding.Detail, FontSize = 12, Style = Themed.Style("TextSecondary"), TextWrapping = TextWrapping.Wrap });
        if (Label(finding.Fix) is { } label)
        {
            var button = new Button { Margin = new Thickness(0, 6, 0, 0) };
            button.SetWrappingText(Loc.S(label));
            AutomationProperties.SetName(button, Loc.Plain(Loc.S(label) + ", " + finding.Title));
            button.Click += (_, _) => _ = FixAsync(finding.Fix, button);
            text.Children.Add(button);
        }
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }

    static string? Label(CheckFix fix) => fix switch
    {
        CheckFix.Resume => "Resume",
        CheckFix.OpenNetworkSettings => "FixOpenSettings",
        CheckFix.AllowFirewall => "FixAllow",
        CheckFix.TurnOnRemote => "FixTurnOn",
        CheckFix.Pair => "FixPair",
        _ => null,
    };

    async Task FixAsync(CheckFix fix, Button button)
    {
        switch (fix)
        {
            case CheckFix.Resume:
                Model.SetPaused(false);
                Run();
                break;
            case CheckFix.OpenNetworkSettings:
                Host.OpenUrl(new Uri("ms-settings:network"));
                break;
            case CheckFix.AllowFirewall:
                button.IsEnabled = false;
                await Task.Run(() => Firewall.RequestAllow(Startup.ExePath));
                Run();
                break;
            case CheckFix.TurnOnRemote:
                // The devices find each other only after signing in, which the settings offer now.
                Model.SetRemoteEnabled(true);
                _dialog.Hide();
                _showRemote();
                break;
            case CheckFix.Pair:
                _dialog.Hide();
                Host.ShowAddDevice();
                break;
        }
    }
}
