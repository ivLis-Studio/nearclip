using System.Numerics;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;

namespace Nearclip.App.Views;

/// <summary>The card for pasting in order (DESIGN.md §9.1), which is there for as long as Ctrl+V pastes something else than usual. It never
/// takes the focus from the app the user is filling in. Only the menu of the tray icon gives it to the card, for the keyboard. It sits
/// above the tray, or where the user moved it.</summary>
public sealed partial class QueueWindow : Window
{
    const double LogicalWidth = 300, Gap = 12;
    const int VisibleRows = 6;
    /// <summary>A press that moves this far drags a row or the card.</summary>
    const double DragStart = 6;

    static AppHost Host => AppHost.Current;
    static AppModel Model => AppHost.Current.Model;
    static PasteInOrder List => AppHost.Current.InOrder;

    /// <summary>A point on the screen the card is on.</summary>
    Native.POINT _screen;
    readonly PointerDrag _pointer;
    PasteItem? _shownNext;
    string _said = "";
    int _width, _height;

    public QueueWindow()
    {
        InitializeComponent();
        Title = Loc.Raw("QueueTitle") + " — Nearclip";
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Closing += (_, e) =>
        {
            e.Cancel = true;
            List.End();
        };
        SystemBackdrop = new ActiveMicaBackdrop();
        WindowHelper.SetToolWindow(this, noActivate: true);
        WindowHelper.SetCorner(this, Native.DWMWCP_ROUND);
        ElementCompositionPreview.SetIsTranslationEnabled(Root, true);
        BackButton.SetWrappingText(Loc.S("QueueBack"));
        SkipButton.SetWrappingText(Loc.S("QueueSkip"));
        EndButton.SetWrappingText(Loc.S("QueueEnd"));
        ContinueButton.SetWrappingText(Loc.S("QueueContinue"));
        AutomationProperties.SetName(CloseButton, Loc.Plain(Loc.S("QueueEnd")));
        ToolTipService.SetToolTip(CloseButton, Loc.S("QueueEnd"));
        AutomationProperties.SetName(Rows, Loc.Plain(Loc.S("QueueTitle")));
        _pointer = new PointerDrag(this);
        _pointer.Attach(Header, TakeCard, MoveCard, DropCard);
        // What App lock hid shows again.
        Model.Changed += change => { if (change.HasFlag(ModelChange.Settings) && AppWindow.IsVisible) Refresh(); };
    }

    // ------------------------------------------------------------------ content

    /// <summary>Shows the list as it is now. Without one the card goes.</summary>
    internal void Refresh()
    {
        if (List.Queue is not { } queue)
        {
            if (!AppWindow.IsVisible) return;
            _drag = null;
            _grab = null;
            AppWindow.Hide();
            _shownNext = null;
            _said = "";
            Host.QueueMoved();
            return;
        }
        var state = queue.State;
        var locked = Model.IsLocked;
        Counter.Text = $"{queue.DoneCount}/{queue.Items.Count}";
        AutomationProperties.SetName(Counter, Progress(queue));
        Show(Counter, state != PasteQueueState.Empty);
        Show(EmptyPanel, state == PasteQueueState.Empty);
        Show(NotAddedText, queue.LeftOutFiles);
        Show(PausedBar, state == PasteQueueState.Paused);
        PausedText.Text = Loc.S("QueuePaused") + (queue.LeftOutFiles ? " " + Loc.S("QueueNotAdded") : "");
        Show(RowScroll, state != PasteQueueState.Empty);
        Show(ReaderHint, queue.NeedsSkip && state == PasteQueueState.Ready);
        Show(Footer, state is PasteQueueState.Ready or PasteQueueState.Paused);
        Show(DonePanel, state == PasteQueueState.Done);
        if (Footer.ActualHeight > 0) DonePanel.MinHeight = Footer.ActualHeight;
        BackButton.IsEnabled = queue.CanStepBack;
        // The way on when pastes cannot be noticed.
        SkipButton.Style = (Style)Application.Current.Resources[queue.NeedsSkip ? "AccentButtonStyle" : "DefaultButtonStyle"];
        ShowRows(queue, locked);

        var opens = !AppWindow.IsVisible;
        if (opens)
        {
            _screen = Pointer();
            WindowHelper.MoveToScreen(this, Native.MonitorInfoFor(_screen).rcWork);
        }
        Fit();
        if (opens) Appear();
        if (queue.Next != _shownNext)
        {
            _shownNext = queue.Next;
            Rows.UpdateLayout();
            RowOf(queue.Next)?.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.4, AnimationDesired = !opens && Animates });
        }
        Announce(queue, locked);
        Host.QueueMoved();

        static void Show(UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    static bool Animates => new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    static string Progress(PasteQueue queue) => Loc.Plain(Loc.F("QueueProgress", queue.DoneCount, queue.Items.Count));

    QueueRowView? RowOf(PasteItem? item) => Rows.Children.OfType<QueueRowView>().FirstOrDefault(r => r.Item == item);

    /// <summary>Rows stay with their items, so that the one under the pointer or with the focus is not built anew.</summary>
    void ShowRows(PasteQueue queue, bool locked)
    {
        for (var i = 0; i < queue.Items.Count; i++)
        {
            var item = (QueuedClip)queue.Items[i];
            var row = RowOf(item);
            if (row is null) Rows.Children.Insert(i, row = NewRow(item));
            else if (Rows.Children.IndexOf(row) is var at && at != i) Rows.Children.Move((uint)at, (uint)i);
            row.Show(i, queue.Items.Count, item == queue.Next, queue.State == PasteQueueState.Paused, locked);
        }
        while (Rows.Children.Count > queue.Items.Count) Rows.Children.RemoveAt(Rows.Children.Count - 1);
    }

    QueueRowView NewRow(QueuedClip item)
    {
        var row = new QueueRowView(item);
        row.Chosen += () =>
        {
            // Letting go of a row that was dragged is a click as well.
            if (_drag is not { Moving: true } && Environment.TickCount64 - _droppedAt > 200) List.Do((queue, now) => queue.Jump(item, now));
        };
        row.Removed += () => List.Do((queue, now) => queue.Remove(item, now));
        _pointer.Attach(row.Button, e => TakeRow(row, e), (_, down) => MoveRow(down / Scale), DropRow);
        return row;
    }

    /// <summary>For screen readers, as the focus is in another app: how far the list is, and what the next paste takes.</summary>
    void Announce(PasteQueue queue, bool locked)
    {
        var next = queue.Next is QueuedClip item ? ". " + Loc.S("QueueNext") + ": " + QueueRowView.TitleOf(item, locked) : "";
        var text = queue.State switch
        {
            PasteQueueState.Empty => TitleText.Text + ". " + Loc.S("QueueEmpty") + (queue.LeftOutFiles ? " " + Loc.S("QueueNotAdded") : ""),
            PasteQueueState.Paused => PausedText.Text,
            PasteQueueState.Done => Loc.S("QueueDone"),
            _ => Progress(queue) + next + (queue.NeedsSkip ? ". " + ReaderHint.Text : ""),
        };
        if (text == _said) return;
        _said = text;
        AutomationProperties.SetName(Root, Loc.Plain(text));
        Narration.Say(TitleText, text);
    }

    void Continue_Click(object sender, RoutedEventArgs e) => List.Do((queue, now) => queue.Continue(now));

    void Back_Click(object sender, RoutedEventArgs e) => List.Do((queue, now) => queue.StepBack(now));

    void Skip_Click(object sender, RoutedEventArgs e) => List.Do((queue, now) => queue.Skip(now));

    void End_Click(object sender, RoutedEventArgs e) => List.End();

    // ------------------------------------------------------------------ place and size

    static Native.POINT Pointer()
    {
        Native.GetCursorPos(out var pointer);
        return pointer;
    }

    double Scale => WindowHelper.Scale(this);

    /// <summary>As high as its content, with six rows at most.</summary>
    void Fit()
    {
        var frame = WindowHelper.Frame(this);
        var width = LogicalWidth * WindowHelper.Growth;
        var area = Native.MonitorInfoFor(_screen).rcWork;
        ShareFooter((width - Root.Padding.Left - Root.Padding.Right - 2 * Footer.ColumnSpacing) / 3);
        RowScroll.MaxHeight = double.PositiveInfinity;
        Root.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        if (Rows.Children.Count > 0)
        {
            var row = Rows.DesiredSize.Height / Rows.Children.Count;
            var others = Root.DesiredSize.Height - Rows.DesiredSize.Height;
            RowScroll.MaxHeight = Math.Max(row, Math.Min(VisibleRows * row, area.Height / Scale * 0.9 - others));
            Root.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        }
        _width = (int)Math.Ceiling((width + frame.Width) * Scale);
        _height = (int)Math.Ceiling((Math.Ceiling(Root.DesiredSize.Height) + frame.Height) * Scale);
        Root.InvalidateMeasure();
        Place();
    }

    /// <summary>The three buttons are equal, unless one of them needs more room for its text.</summary>
    void ShareFooter(double equal)
    {
        var widths = new[] { BackButton, SkipButton, EndButton }.Select(button =>
        {
            button.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return button.DesiredSize.Width;
        }).ToList();
        var fits = widths.Max() <= equal;
        for (var i = 0; i < widths.Count; i++) Footer.ColumnDefinitions[i].Width = new GridLength(fits ? 1 : widths[i], GridUnitType.Star);
    }

    /// <summary>Where the user left it, else in the corner above the tray, and beside the history when that is open there.</summary>
    void Place()
    {
        if (_grab is not null) return;
        var area = Native.MonitorInfoFor(_screen).rcWork;
        var place = Model.Settings.QueuePlace ?? new CardPlace(false, false, Gap, Gap);
        int dx = (int)(place.X * Scale), dy = (int)(place.Y * Scale);
        var x = Math.Clamp(place.Left ? area.Left + dx : area.Right - _width - dx, area.Left, Math.Max(area.Left, area.Right - _width));
        var y = Math.Clamp(place.Top ? area.Top + dy : area.Bottom - _height - dy, area.Top, Math.Max(area.Top, area.Bottom - _height));
        if (Host.Flyout is { IsOpen: true, AppWindow: { } history } && Overlaps(history.Position, history.Size, x, y))
        {
            var gap = (int)(Gap * Scale);
            var left = history.Position.X - gap - _width;
            var right = history.Position.X + history.Size.Width + gap;
            if (left >= area.Left) x = left;
            else if (right + _width <= area.Right) x = right;
        }
        AppWindow.MoveAndResize(new RectInt32(x, y, _width, _height));
        // Another window may have come to the top meanwhile.
        Native.SetWindowPos(WindowHelper.Hwnd(this), Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    bool Overlaps(PointInt32 position, SizeInt32 size, int x, int y) =>
        x < position.X + size.Width && x + _width > position.X && y < position.Y + size.Height && y + _height > position.Y;

    /// <summary>The history opened or closed.</summary>
    internal void HistoryMoved()
    {
        if (AppWindow.IsVisible) Place();
    }

    void Appear()
    {
        AppWindow.Show(false);
        if (!Animates) return;
        var visual = ElementCompositionPreview.GetElementVisual(Root);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1);
        fade.Duration = TimeSpan.FromMilliseconds(180);
        var slide = visual.Compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0, new Vector3(0, 10, 0));
        slide.InsertKeyFrame(1, Vector3.Zero);
        slide.Duration = TimeSpan.FromMilliseconds(200);
        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", slide);
    }

    /// <summary>Where the card was when the user took it by its header, and whether it has left that place.</summary>
    PointInt32? _grab;
    bool _moving;

    bool TakeCard(PointerRoutedEventArgs e)
    {
        if (e.Handled) return false; // by the button in the header
        (_grab, _moving) = (AppWindow.Position, false);
        return true;
    }

    void MoveCard(int right, int down)
    {
        if (_grab is not { } from) return;
        _moving |= Math.Max(Math.Abs(right), Math.Abs(down)) >= DragStart * Scale;
        if (_moving) AppWindow.Move(new PointInt32(from.X + right, from.Y + down));
    }

    /// <summary>The card stays where it is now. Its place counts from the nearest corner, so that it fits any screen and grows away from the
    /// edge.</summary>
    void DropCard(bool letGo)
    {
        if (_grab is null) return;
        _grab = null;
        if (!_moving) return;
        var (at, size) = (AppWindow.Position, AppWindow.Size);
        _screen = new Native.POINT { X = at.X + size.Width / 2, Y = at.Y + size.Height / 2 };
        var area = Native.MonitorInfoFor(_screen).rcWork;
        bool left = _screen.X < (area.Left + area.Right) / 2, top = _screen.Y < (area.Top + area.Bottom) / 2;
        Model.Settings.QueuePlace = new CardPlace(left, top, Math.Max(0, left ? at.X - area.Left : area.Right - at.X - size.Width) / Scale,
            Math.Max(0, top ? at.Y - area.Top : area.Bottom - at.Y - size.Height) / Scale);
        Model.Settings.Save();
        Fit();
        Host.QueueMoved();
    }

    // ------------------------------------------------------------------ moving a row

    /// <param name="y">Where the row was taken, in the part of the list that shows.</param>
    /// <param name="offset">How far the list was scrolled then.</param>
    sealed class RowDrag(QueueRowView row, double y, double offset)
    {
        public QueueRowView Row { get; } = row;
        public double Y { get; } = y;
        public double Offset { get; } = offset;
        public bool Moving { get; set; }
        public int To { get; set; }
    }

    RowDrag? _drag;
    long _droppedAt;

    bool TakeRow(QueueRowView row, PointerRoutedEventArgs e)
    {
        if (row.Item.IsDone) return false;
        _drag = new RowDrag(row, e.GetCurrentPoint(RowScroll).Position.Y, RowScroll.VerticalOffset);
        return true;
    }

    /// <summary>The row follows the pointer, and the others make room for it.</summary>
    void MoveRow(double down)
    {
        if (_drag is not { } drag || (!drag.Moving && Math.Abs(down) < DragStart)) return;
        var from = Rows.Children.IndexOf(drag.Row);
        if (from < 0) return; // its item is gone
        drag.Moving = true;
        // Above or below the rows the pointer scrolls them.
        var pointer = drag.Y + down;
        if (pointer < 0 || pointer > RowScroll.ViewportHeight)
            RowScroll.ChangeView(null, RowScroll.VerticalOffset + (pointer < 0 ? -4 : 4), null, disableAnimation: true);
        var height = drag.Row.ActualHeight + drag.Row.Margin.Top + drag.Row.Margin.Bottom;
        var last = Rows.Children.Count - 1;
        var by = Math.Clamp(down + RowScroll.VerticalOffset - drag.Offset, -from * height, (last - from) * height);
        drag.To = Math.Clamp(from + (int)Math.Round(by / height), 0, last);
        Canvas.SetZIndex(drag.Row, 1);
        drag.Row.Translation = new Vector3(0, (float)by, 0);
        for (var i = 0; i <= last; i++)
        {
            if (i == from) continue;
            var shift = i > from && i <= drag.To ? -height : i < from && i >= drag.To ? height : 0;
            var other = Rows.Children[i];
            other.TranslationTransition ??= new Vector3Transition();
            other.Translation = new Vector3(0, (float)shift, 0);
        }
    }

    /// <param name="moves">False: something else took the pointer, and the row goes back to where it was.</param>
    void DropRow(bool moves)
    {
        if (_drag is not { } drag) return;
        _drag = null;
        if (!drag.Moving) return;
        _droppedAt = Environment.TickCount64;
        foreach (var row in Rows.Children)
        {
            row.TranslationTransition = null;
            row.Translation = Vector3.Zero;
        }
        Canvas.SetZIndex(drag.Row, 0);
        if (moves) List.Do((queue, now) => queue.Move(drag.Row.Item, drag.To, now));
    }

    // ------------------------------------------------------------------ the keyboard

    /// <summary>For the keyboard and screen readers: the only way the card gets the focus. Esc gives it back.</summary>
    public void TakeFocus()
    {
        Activate();
        Native.SetForegroundWindow(WindowHelper.Hwnd(this));
        if (RowOf(List.Queue?.Next) is { } row) row.Button.Focus(FocusState.Keyboard);
        else CloseButton.Focus(FocusState.Keyboard);
    }

    void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        static bool Down(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
        var row = Rows.Children.OfType<QueueRowView>().FirstOrDefault(r => ReferenceEquals(r.Button, FocusManager.GetFocusedElement(Root.XamlRoot)));
        switch (e.Key)
        {
            case VirtualKey.Escape:
                Native.SetForegroundWindow(List.LastApp);
                break;
            case VirtualKey.Delete when row is not null:
                var at = Rows.Children.IndexOf(row);
                List.Do((queue, now) => queue.Remove(row.Item, now));
                if (Rows.Children.Count > 0) ((QueueRowView)Rows.Children[Math.Min(at, Rows.Children.Count - 1)]).Button.Focus(FocusState.Keyboard);
                else CloseButton.Focus(FocusState.Keyboard);
                break;
            // Like dragging it.
            case VirtualKey.Up or VirtualKey.Down when row is not null && (Down(VirtualKey.Menu) || Down(VirtualKey.Control)):
                List.Do((queue, now) => queue.Move(row.Item, Rows.Children.IndexOf(row) + (e.Key == VirtualKey.Up ? -1 : 1), now));
                row.Button.Focus(FocusState.Keyboard);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
