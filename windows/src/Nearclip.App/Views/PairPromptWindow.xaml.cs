using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;

namespace Nearclip.App.Views;

/// <summary>Inviter side of code pairing when no Add-device window is open: a small always-on-top window
/// "Add ‘Pixel 9’?" with the code and Decline / Add (DESIGN.md §4.2). It is as high as its content: names can be long, and
/// languages and text sizes differ.</summary>
public sealed partial class PairPromptWindow : Window
{
    readonly PairPrompt _prompt;
    readonly bool _preview;
    bool _answered;
    bool _focused;

    internal PairPromptWindow(PairPrompt prompt, bool preview)
    {
        _prompt = prompt;
        _preview = preview;
        InitializeComponent();
        Title = Loc.Plain(PairingDialogs.PromptTitle(prompt.Name, prompt.Merge)) + " — Nearclip";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        var presenter = OverlappedPresenter.CreateForDialog();
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        WindowHelper.SetIcon(this);
        SystemBackdrop = new ActiveMicaBackdrop();
        Body.Children.Add(PairingDialogs.DeviceBadge(prompt.Platform));
        Body.Children.Add(new TextBlock
        {
            Text = PairingDialogs.PromptTitle(prompt.Name, prompt.Merge), FontSize = 20, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        });
        Body.Children.Add(new TextBlock
        {
            Text = PairingDialogs.PromptBody(prompt.Name, prompt.Merge), FontSize = 14, Style = Themed.Style("TextSecondary"),
            HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        });
        Body.Children.Add(PairingDialogs.CodeDigits(prompt.Code));
        if (PairingDialogs.WaitingLine(prompt) is { } waiting) Body.Children.Add(waiting);
        DeclineButton.SetWrappingText(Loc.S("Decline"));
        AddButton.SetWrappingText(Loc.S(prompt.Merge ? "Pair_Merge" : "Add"));
        AppHost.Current.Model.OnPaired += OnPaired;
        Closed += (_, _) =>
        {
            AppHost.Current.Model.OnPaired -= OnPaired;
            if (!_answered && !_preview) AppHost.Current.Model.AnswerPrompt(false);
        };
        // Merging two groups requires a deliberate click.
        Root.GettingFocus += (_, e) =>
        {
            if (_focused) return;
            _focused = true;
            var initial = prompt.Merge ? DeclineButton : AddButton;
            if (!ReferenceEquals(e.NewFocusedElement, initial)) e.TrySetNewFocusedElement(initial);
        };
        Root.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Escape || _answered) return;
            e.Handled = true;
            Decline_Click(DeclineButton, new RoutedEventArgs());
        };
        // Measured again once it is laid out on the screen.
        Root.Loaded += (_, _) => Fit();
    }

    void Fit() => WindowHelper.FitToContent(this, (_prompt.Merge ? 460 : 380) * Math.Min(WindowHelper.TextScale, 1.5));

    public void Present()
    {
        Fit();
        WindowHelper.BringToFront(this);
        (_prompt.Merge ? DeclineButton : AddButton).Focus(FocusState.Keyboard);
    }

    /// <summary>The joiner gave up or the request timed out.</summary>
    public void Dismissed()
    {
        if (!_answered) { _answered = true; Close(); return; }
        // The remote device can cancel after our approval. Wait for the current
        // Paired event to finish before dismissing a still-pending window.
        DispatcherQueue.TryEnqueue(() => { if (Buttons.Visibility == Visibility.Visible) Close(); });
    }

    void OnPaired(string name, bool joined)
    {
        if (joined) return;
        Body.Children.Clear();
        Body.Children.Add(new FontIcon
        {
            Glyph = "\uEC61", FontSize = 52, FontFamily = (FontFamily)Application.Current.Resources["Icons"],
            Style = Themed.Style("IconOnline"), HorizontalAlignment = HorizontalAlignment.Center,
        });
        Body.Children.Add(new TextBlock
        {
            Text = Loc.F("Pair_Joined", name), FontSize = 16, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center,
        });
        Buttons.Visibility = Visibility.Collapsed;
        _ = Task.Delay(1800).ContinueWith(_ => DispatcherQueue.TryEnqueue(Close));
    }

    void Decline_Click(object sender, RoutedEventArgs e)
    {
        _answered = true;
        if (!_preview) AppHost.Current.Model.AnswerPrompt(false);
        Close();
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        _answered = true;
        if (_preview) { OnPaired(_prompt.Name, false); return; }
        AddButton.IsEnabled = DeclineButton.IsEnabled = false;
        AppHost.Current.Model.AnswerPrompt(true);
    }
}
