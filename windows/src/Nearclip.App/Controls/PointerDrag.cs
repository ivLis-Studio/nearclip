using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Nearclip.App.Platform;

namespace Nearclip.App.Controls;

/// <summary>Drags something in a window that never becomes the active one, like the card for pasting in order (DESIGN.md §9.1). Windows only
/// lets the active window keep the mouse while a button is down. So this looks where the mouse is, 60 times a second, until the button is
/// up. A finger or a pen stays with what it touched, and its events say where it is.</summary>
internal sealed class PointerDrag
{
    readonly Window _window;
    readonly DispatcherTimer _look = new() { Interval = TimeSpan.FromMilliseconds(16) };
    bool _mouse;
    uint _pointer;
    Native.POINT _from, _at;
    Action<int, int>? _move;
    Action<bool>? _drop;

    public PointerDrag(Window window)
    {
        _window = window;
        _look.Tick += (_, _) => Look();
    }

    /// <param name="start">The element is pressed. False: there is nothing to drag.</param>
    /// <param name="move">How far the pointer is from there, in pixels of the screen. Called again and again, also while it rests.</param>
    /// <param name="drop">True: the user let go. False: something else took the pointer, scrolling for example.</param>
    public void Attach(UIElement element, Func<PointerRoutedEventArgs, bool> start, Action<int, int> move, Action<bool> drop)
    {
        On(UIElement.PointerPressedEvent, e =>
        {
            if (_look.IsEnabled || !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed || !start(e)) return;
            // A button has it already.
            if (element.PointerCaptures is not { Count: > 0 }) element.CapturePointer(e.Pointer);
            (_pointer, _mouse) = (e.Pointer.PointerId, e.Pointer.PointerDeviceType == PointerDeviceType.Mouse);
            (_move, _drop) = (move, drop);
            _from = _at = PointOf(e);
            _look.Start();
        });
        On(UIElement.PointerMovedEvent, e => { if (Follows(e)) _at = PointOf(e); });
        On(UIElement.PointerReleasedEvent, e => { if (Follows(e)) End(letGo: true); });
        // A button loses the pointer when it is let go of, just before the release comes by here.
        On(UIElement.PointerCaptureLostEvent, e => { if (Follows(e)) _window.DispatcherQueue.TryEnqueue(() => End(letGo: false)); });

        // A button has handled these events already.
        void On(RoutedEvent what, Action<PointerRoutedEventArgs> then) => element.AddHandler(what, new PointerEventHandler((_, e) => then(e)), handledEventsToo: true);
    }

    /// <summary>For a finger or a pen.</summary>
    bool Follows(PointerRoutedEventArgs e) => _look.IsEnabled && !_mouse && e.Pointer.PointerId == _pointer;

    /// <summary>On the screen, as the window itself can be what is dragged.</summary>
    Native.POINT PointOf(PointerRoutedEventArgs e)
    {
        if (_mouse)
        {
            Native.GetCursorPos(out var mouse);
            return mouse;
        }
        var (at, corner, scale) = (e.GetCurrentPoint(null).Position, _window.AppWindow.Position, WindowHelper.Scale(_window));
        return new Native.POINT { X = corner.X + (int)(at.X * scale), Y = corner.Y + (int)(at.Y * scale) };
    }

    void Look()
    {
        if (_mouse)
        {
            if (!Native.MouseButtonDown())
            {
                End(letGo: true);
                return;
            }
            Native.GetCursorPos(out _at);
        }
        _move?.Invoke(_at.X - _from.X, _at.Y - _from.Y);
    }

    void End(bool letGo)
    {
        if (!_look.IsEnabled) return;
        _look.Stop();
        var drop = _drop;
        (_move, _drop) = (null, null);
        drop?.Invoke(letGo);
    }
}
