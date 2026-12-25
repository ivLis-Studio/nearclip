using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Platform;
using Windows.Foundation;
using Windows.Graphics;

namespace Nearclip.App.Views;

/// <summary>What is asked over the row along the bottom of the screen (DESIGN.md §10.4). Most of it is higher than the row, so it has a window of its own, in
/// the middle of it.</summary>
internal sealed class DialogWindow : Window
{
    const double LogicalWidth = 400, Gap = 6;

    readonly Grid _root = new();
    HistoryDialog? _dialog;
    /// <summary>Where the row is.</summary>
    RectInt32 _bar;

    public DialogWindow()
    {
        Title = "Nearclip";
        WindowHelper.MakePopup(this);
        WindowHelper.SetIcon(this);
        AppWindow.Closing += (_, e) =>
        {
            e.Cancel = true;
            _dialog?.Close();
        };
        Content = _root;
    }

    /// <summary>Shows a dialog, or the same one again.</summary>
    public void Show(HistoryDialog dialog, RectInt32 bar)
    {
        _bar = bar;
        if (_dialog != dialog)
        {
            Remove();
            _dialog = dialog;
            _root.Children.Add(dialog);
            dialog.Resized += FitSoon;
        }
        WindowHelper.ApplyTheme(this, AppHost.Current.Theme);
        Fit();
        TakeKeys();
    }

    /// <summary>What is typed is for the dialog.</summary>
    public void TakeKeys()
    {
        WindowHelper.BringToFront(this);
        _dialog?.TakeFocus();
    }

    public void Remove()
    {
        AppWindow.Hide();
        if (_dialog is null) return;
        _dialog.Resized -= FitSoon;
        _dialog = null;
        _root.Children.Clear();
    }

    /// <summary>Once the window is through with its layout.</summary>
    void FitSoon() => DispatcherQueue.TryEnqueue(() => { if (_dialog is not null) Fit(); });

    /// <summary>As high as what is asked needs, from the lower edge of the row upwards. On a small screen the dialog scrolls.</summary>
    void Fit()
    {
        var middle = new Native.POINT { X = _bar.X + _bar.Width / 2, Y = _bar.Y + _bar.Height / 2 };
        var area = Native.MonitorInfoFor(middle).rcWork;
        WindowHelper.MoveToScreen(this, area);
        var (scale, frame) = (WindowHelper.Scale(this), WindowHelper.Frame(this));
        var width = Math.Min(LogicalWidth * WindowHelper.Growth, area.Width * 0.96 / scale - frame.Width);
        _root.Measure(new Size(width, double.PositiveInfinity));
        // One more, as the size in pixels is rounded down.
        int w = (int)((width + frame.Width) * scale), h = (int)((Math.Ceiling(_root.DesiredSize.Height) + frame.Height + 1) * scale);
        _root.InvalidateMeasure();
        var bottom = _bar.Y + _bar.Height - (int)(Gap * scale);
        h = Math.Min(h, bottom - area.Top);
        AppWindow.MoveAndResize(new RectInt32(middle.X - w / 2, bottom - h, w, h));
    }
}
