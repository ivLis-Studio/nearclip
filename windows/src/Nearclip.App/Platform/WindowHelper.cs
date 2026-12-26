using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace Nearclip.App.Platform;

/// <summary>Window plumbing shared by all Nearclip windows: DPI, placement, backdrop, theme, icon.</summary>
internal static class WindowHelper
{
    public static IntPtr Hwnd(Window w) => WinRT.Interop.WindowNative.GetWindowHandle(w);

    public static double Scale(Window w) => Native.Dpi(Hwnd(w)) / 96.0;

    /// <summary>Where it is, in pixels of the screen.</summary>
    public static RectInt32 AreaOf(Window w) => new(w.AppWindow.Position.X, w.AppWindow.Position.Y, w.AppWindow.Size.Width, w.AppWindow.Size.Height);

    /// <summary>"Text size" in the accessibility settings of Windows: 1 to 2.25.</summary>
    public static double TextScale => new Windows.UI.ViewManagement.UISettings().TextScaleFactor;

    /// <summary>Windows get larger with the text size, up to a point.</summary>
    public static double Growth => Math.Min(TextScale, 1.5);

    public static void SetIcon(Window w) =>
        w.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearclip.ico"));

    /// <summary>A window without a title bar that stays on top, has one size, and is neither in the taskbar nor among those of Alt+Tab.</summary>
    /// <param name="hasFrame">With round corners and a shadow around it.</param>
    public static void MakePopup(Window w, bool hasFrame = true)
    {
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(hasFrame, false);
        w.AppWindow.SetPresenter(presenter);
        w.AppWindow.IsShownInSwitchers = false;
        SetCorner(w, hasFrame ? Native.DWMWCP_ROUND : Native.DWMWCP_DONOTROUND);
        if (!hasFrame) RemoveFrame(Hwnd(w));
    }

    /// <summary>A presenter without a border and a title bar still leaves the frame of a dialog, and puts that back when it is taken away: three pixels at every
    /// side, where the desktop shows around a thin line. So the content becomes as large as the window, whatever frame that has.</summary>
    static void RemoveFrame(IntPtr window)
    {
        Native.SetWindowSubclass(window, WithoutFrame, 1, 0);
        // Windows only asks for the size of the content again when it is told to.
        Native.SetWindowPos(window, IntPtr.Zero, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
        var none = Native.DWMWA_COLOR_NONE;
        Native.DwmSetWindowAttribute(window, Native.DWMWA_BORDER_COLOR, ref none, sizeof(int));
    }

    /// <summary>What Windows does to every window with a frame, and this one does not want. Kept here, as Windows only knows its address.</summary>
    static readonly Native.SubclassProc WithoutFrame = (window, message, wParam, lParam, id, _) =>
    {
        switch (message)
        {
            // The answer is the size of the content. Left as it is, that is the one of the window.
            case Native.WM_NCCALCSIZE: return IntPtr.Zero;
            // It can be as small as it likes: a line at the edge of the screen, while it waits there. The smallest size is the fourth of five pairs of numbers.
            case Native.WM_GETMINMAXINFO:
                Marshal.WriteInt64(lParam, 3 * sizeof(long), 0);
                return IntPtr.Zero;
            // On a screen with another scale it would grow or shrink. But it only goes there with the right size.
            case Native.WM_DPICHANGED:
                Native.GetWindowRect(window, out var now);
                Marshal.StructureToPtr(now, lParam, false);
                break;
            case Native.WM_NCDESTROY:
                Native.RemoveWindowSubclass(window, WithoutFrame!, id);
                break;
        }
        return Native.DefSubclassProc(window, message, wParam, lParam);
    };

    static SystemBackdrop? NewBackdrop() => MicaController.IsSupported() ? new MicaBackdrop { Kind = MicaKind.Base }
        : DesktopAcrylicController.IsSupported() ? new DesktopAcrylicBackdrop() : null;

    /// <summary>What is behind the window shines through (DESIGN.md §11.13). Where Windows cannot do that, the window has a solid color.</summary>
    public static void SeeThrough(Window w)
    {
        if (DesktopAcrylicController.IsSupported()) w.SystemBackdrop = new Nearclip.App.Controls.ActiveBackdrop(isSeeThrough: true);
        else if (w.Content is Microsoft.UI.Xaml.Controls.Grid root)
        {
            root.ClearValue(Microsoft.UI.Xaml.Controls.Panel.BackgroundProperty);
            root.Style = Nearclip.App.Controls.Themed.Style("SolidWindow");
        }
    }

    /// <summary>For a window without a frame, which would have none.</summary>
    public static void AddShadow(Window w)
    {
        var policy = Native.DWMNCRP_ENABLED;
        Native.DwmSetWindowAttribute(Hwnd(w), Native.DWMWA_NCRENDERING_POLICY, ref policy, sizeof(int));
        // Windows only draws one around a frame. This one is covered by the content.
        var frame = new Native.RECT { Bottom = 1 };
        Native.DwmExtendFrameIntoClientArea(Hwnd(w), ref frame);
    }

    /// <summary>Applies the app theme (system / light / dark) to the window content, backdrop, frame and caption buttons, and the language of the app to the content.</summary>
    public static void ApplyTheme(Window w, ElementTheme theme)
    {
        // Every window comes by here before it shows.
        CaptureGuard.Cover(Hwnd(w));
        if (w.Content is FrameworkElement root) (root.RequestedTheme, root.Language) = (theme, Nearclip.App.Model.Loc.FontLanguage);
        // The backdrop of a hidden window keeps its colors and fades to the new ones when the window shows, a white flash in
        // dark mode. A fresh one starts with the theme it finds when it connects.
        if (w.SystemBackdrop is Nearclip.App.Controls.ActiveBackdrop known) w.SystemBackdrop = known.Fresh();
        else if (!w.AppWindow.IsVisible) w.SystemBackdrop = NewBackdrop();
        var dark = theme == ElementTheme.Dark || (theme == ElementTheme.Default && !SystemTheme.AppsAreLight);
        var value = dark ? 1 : 0;
        Native.DwmSetWindowAttribute(Hwnd(w), Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
        if (AppWindowTitleBar.IsCustomizationSupported() && w.AppWindow.TitleBar.ExtendsContentIntoTitleBar)
        {
            var tb = w.AppWindow.TitleBar;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
            tb.ButtonForegroundColor = dark ? Colors.White : Colors.Black;
            tb.ButtonInactiveForegroundColor = dark ? ColorHelper.FromArgb(0x80, 0xFF, 0xFF, 0xFF) : ColorHelper.FromArgb(0x80, 0, 0, 0);
            tb.ButtonHoverBackgroundColor = dark ? ColorHelper.FromArgb(0x18, 0xFF, 0xFF, 0xFF) : ColorHelper.FromArgb(0x10, 0, 0, 0);
            tb.ButtonHoverForegroundColor = dark ? Colors.White : Colors.Black;
            tb.ButtonPressedBackgroundColor = dark ? ColorHelper.FromArgb(0x10, 0xFF, 0xFF, 0xFF) : ColorHelper.FromArgb(0x0A, 0, 0, 0);
        }
    }

    public static void SetCorner(Window w, int preference)
    {
        var v = preference;
        Native.DwmSetWindowAttribute(Hwnd(w), Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref v, sizeof(int));
    }

    /// <summary>Work area (physical pixels) of the monitor that contains the cursor.</summary>
    public static Native.RECT WorkAreaAtCursor()
    {
        Native.GetCursorPos(out var pt);
        return Native.MonitorInfoFor(pt).rcWork;
    }

    public static Native.RECT WorkAreaFor(Window w)
    {
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(Native.MonitorFromWindow(Hwnd(w), Native.MONITOR_DEFAULTTONEAREST), ref mi);
        return mi.rcWork;
    }

    /// <summary>Brings a window to the screen it is about to show on. Every screen has its own scaling, which a window takes over when it
    /// gets there, so its size in pixels can only be worked out after that.</summary>
    public static void MoveToScreen(Window w, Native.RECT area)
    {
        var now = WorkAreaFor(w);
        if (now.Left == area.Left && now.Top == area.Top) return;
        // As large as on another screen it could reach back to that one, and then it keeps the scaling it had there.
        var size = w.AppWindow.Size;
        w.AppWindow.MoveAndResize(new RectInt32(area.Left, area.Top, Math.Min(size.Width, area.Width), Math.Min(size.Height, area.Height)));
    }

    /// <summary>Centers a window of the given logical size on the work area of the cursor's monitor, clamped to fit.</summary>
    public static void CenterOnScreen(Window w, double width, double height)
    {
        var area = WorkAreaAtCursor();
        MoveToScreen(w, area);
        var scale = Native.Dpi(Hwnd(w)) / 96.0;
        var pw = (int)Math.Min(width * scale, area.Width * 0.96);
        var ph = (int)Math.Min(height * scale, area.Height * 0.96);
        w.AppWindow.MoveAndResize(new RectInt32(area.Left + (area.Width - pw) / 2, area.Top + (area.Height - ph) / 2, pw, ph));
    }

    /// <summary>Where a window with a frame stands, to put it back there. While it fills the screen or is out of sight, that is where it was before.</summary>
    public static Nearclip.App.Model.WindowPlace? PlaceOf(Window w, Nearclip.App.Model.WindowPlace? before)
    {
        var state = (w.AppWindow.Presenter as OverlappedPresenter)?.State;
        if (state is OverlappedPresenterState.Minimized) return before;
        if (state is OverlappedPresenterState.Maximized) return before is null ? null : before with { IsLarge = true };
        var (area, scale) = (AreaOf(w), Scale(w));
        return new(area.X, area.Y, area.Width / scale, area.Height / scale, false);
    }

    /// <summary>Puts a window with a frame back where it was. When that screen is gone, it comes up in the middle of the one with the mouse.</summary>
    public static void PutBack(Window w, Nearclip.App.Model.WindowPlace place)
    {
        // The part one moves it by.
        var grip = new Native.RECT { Left = place.X, Top = place.Y, Right = place.X + (int)place.Width, Bottom = place.Y + 48 };
        var screen = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(Native.MonitorFromRect(ref grip, Native.MONITOR_DEFAULTTONULL), ref screen))
        {
            CenterOnScreen(w, place.Width, place.Height);
            return;
        }
        var area = screen.rcWork;
        MoveToScreen(w, area);
        // At the edge of the screen the frame reaches beyond it, where nobody sees it.
        var (scale, edge) = (Scale(w), (int)(8 * Scale(w)));
        int width = Math.Min((int)Math.Round(place.Width * scale), area.Width + 2 * edge), height = Math.Min((int)Math.Round(place.Height * scale), area.Height + edge);
        w.AppWindow.MoveAndResize(new RectInt32(Math.Clamp(place.X, area.Left - edge, area.Right + edge - width), Math.Clamp(place.Y, area.Top, area.Bottom + edge - height), width, height));
    }

    /// <summary>What the frame adds to the content of a window. Most of it is invisible: the edges one can grab.</summary>
    public static Windows.Foundation.Size Frame(Window w)
    {
        var scale = Scale(w);
        return new(Math.Max(0, w.AppWindow.Size.Width - w.AppWindow.ClientSize.Width) / scale,
            Math.Max(0, w.AppWindow.Size.Height - w.AppWindow.ClientSize.Height) / scale);
    }

    /// <summary>Makes a window as wide as asked and as high as its content needs at that width, and centers it. On a screen that is
    /// too small for it, the content gets less and has to scroll.</summary>
    public static void FitToContent(Window w, double width)
    {
        if (w.Content is not FrameworkElement content) return;
        MoveToScreen(w, WorkAreaAtCursor());
        var frame = Frame(w);
        width = Math.Min(width, WorkAreaAtCursor().Width * 0.96 / Scale(w) - frame.Width);
        content.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
        // One more, as the size in pixels is rounded down.
        CenterOnScreen(w, width + frame.Width, Math.Ceiling(content.DesiredSize.Height) + frame.Height + 1);
        content.InvalidateMeasure();
    }

    public static void BringToFront(Window w)
    {
        var h = Hwnd(w);
        if (!w.AppWindow.IsVisible) w.AppWindow.Show();
        if (w.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        w.Activate();
        Native.SetForegroundWindow(h);
    }

    /// <summary>Once the content is there. Before that a window that has just opened cannot show a dialog.</summary>
    public static async Task LoadedAsync(Window w)
    {
        var root = (FrameworkElement)w.Content;
        if (root.IsLoaded) return;
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        root.Loaded += (_, _) => loaded.TrySetResult();
        await loaded.Task;
    }

    public static void SetToolWindow(Window w, bool noActivate)
    {
        var h = Hwnd(w);
        var ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        ex |= Native.WS_EX_TOOLWINDOW;
        if (noActivate) ex |= Native.WS_EX_NOACTIVATE;
        Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex));
    }
}
