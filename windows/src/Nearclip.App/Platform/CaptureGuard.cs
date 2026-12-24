namespace Nearclip.App.Platform;

/// <summary>"Hide Nearclip in screen sharing" (DESIGN.md §8.8): keeps the windows of this process, menus and tooltips
/// included, out of screen sharing, recordings and screenshots.</summary>
internal static class CaptureGuard
{
    /// <summary>Windows calls it for as long as the hook is set, so it has to stay alive.</summary>
    static readonly Native.WinEventProc s_shown = OnShown;
    static IntPtr s_hook;
    static IntPtr s_messageWindow;
    static bool s_on;

    /// <param name="messageWindow">Never visible, so it is left alone.</param>
    public static void Set(bool on, IntPtr messageWindow)
    {
        if (on == s_on) return;
        s_on = on;
        s_messageWindow = messageWindow;
        if (s_hook != IntPtr.Zero) Native.UnhookWinEvent(s_hook);
        s_hook = on ? Native.SetWinEventHook(Native.EVENT_OBJECT_SHOW, Native.EVENT_OBJECT_SHOW, IntPtr.Zero, s_shown,
            (uint)Environment.ProcessId, 0, Native.WINEVENT_OUTOFCONTEXT) : IntPtr.Zero;
        Native.EnumWindows((hWnd, _) =>
        {
            Native.GetWindowThreadProcessId(hWnd, out var process);
            if (process == Environment.ProcessId) Apply(hWnd);
            return true;
        }, IntPtr.Zero);
    }

    /// <summary>For a window that is about to show: the hook hears of it only afterwards.</summary>
    public static void Cover(IntPtr hWnd)
    {
        if (s_on) Apply(hWnd);
    }

    static void OnShown(IntPtr hook, uint ev, IntPtr hWnd, int idObject, int idChild, uint thread, uint time)
    {
        if (s_on && idObject == 0 && hWnd != IntPtr.Zero && Native.GetAncestor(hWnd, Native.GA_ROOT) == hWnd) Apply(hWnd);
    }

    static void Apply(IntPtr hWnd)
    {
        if (hWnd == s_messageWindow) return;
        // Before Windows 10 2004 the window can only be shown as a black area.
        var hidden = Environment.OSVersion.Version.Build >= 19041 ? Native.WDA_EXCLUDEFROMCAPTURE : Native.WDA_MONITOR;
        Native.SetWindowDisplayAffinity(hWnd, s_on ? hidden : Native.WDA_NONE);
    }
}
