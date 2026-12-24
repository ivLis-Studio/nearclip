using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Windows.System;

namespace Nearclip.App.Views;

/// <summary>A text or link of the history as a large QR code, for a phone without Nearclip (DESIGN.md §8.1). Esc, Done or a click
/// outside closes it.</summary>
internal sealed class QrWindow : Window
{
    const double CodeSize = 340, Space = 20;
    /// <summary>For what is below the code, on a small screen.</summary>
    const double Below = 220;

    readonly double _width;
    readonly Button _done = new() { Content = Loc.S("Done"), MinWidth = 120, HorizontalAlignment = HorizontalAlignment.Center };
    DateTime _shownAt = DateTime.MaxValue;
    bool _closing;

    public QrWindow(string text)
    {
        Title = Loc.Raw("ShowQr") + " — Nearclip";
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        WindowHelper.SetIcon(this);
        WindowHelper.SetCorner(this, Native.DWMWCP_ROUND);

        var area = WindowHelper.WorkAreaAtCursor();
        WindowHelper.MoveToScreen(this, area);
        var scale = WindowHelper.Scale(this);
        var max = Math.Min(area.Width * 0.96 - 2 * Space * scale, area.Height * 0.96 - Below * scale);
        var bitmap = QrCode.RenderText(text, (int)(CodeSize * scale), (int)Math.Ceiling(4 * scale), (int)max);
        var code = new Image { Source = bitmap, Width = bitmap.PixelWidth / scale, Height = bitmap.PixelHeight / scale };
        AutomationProperties.SetName(code, Loc.Raw("ShowQr"));
        _width = Math.Max(CodeSize, code.Width) + 2 * Space;

        var content = new StackPanel { Padding = new Thickness(Space), Spacing = 12 };
        content.Children.Add(new Border
        {
            Child = code, HorizontalAlignment = HorizontalAlignment.Center, CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
        });
        content.Children.Add(new TextBlock { Text = Loc.S("QrHint"), FontSize = 14, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock
        {
            Text = Format.Preview(text, 1), FontSize = 12, MaxLines = 1, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Style = Themed.Style("TextSecondary"),
        });
        _done.Click += (_, _) => Dismiss();
        content.Children.Add(_done);
        content.Loaded += (_, _) =>
        {
            WindowHelper.FitToContent(this, _width);
            _done.Focus(FocusState.Programmatic); // it cannot take the focus before
        };
        var root = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape) return;
            e.Handled = true;
            Dismiss();
        };
        Content = root;
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated && DateTime.UtcNow - _shownAt > TimeSpan.FromMilliseconds(300)) Dismiss();
        };
    }

    public void Present()
    {
        WindowHelper.FitToContent(this, _width);
        _shownAt = DateTime.UtcNow;
        WindowHelper.BringToFront(this);
    }

    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        DispatcherQueue.TryEnqueue(Close);
    }
}
