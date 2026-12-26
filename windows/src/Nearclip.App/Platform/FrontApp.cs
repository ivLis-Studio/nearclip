namespace Nearclip.App.Platform;

/// <summary>The window that the user worked in last. It gets the keys back when the history or the card for pasting in order is through with them
/// (DESIGN.md §10.5), also when that was opened with a click in the taskbar.</summary>
internal static class FrontApp
{
    /// <summary>Windows calls it for as long as Nearclip runs, so it has to stay alive.</summary>
    static readonly Native.WinEventProc s_changed = (_, _, _, _, _, _, _) =>
    {
        Look();
        Changed?.Invoke();
    };
    static Func<IntPtr, bool> s_isVisit = _ => false;
    static IntPtr s_window;

    /// <summary>Another window is in front, whatever it is.</summary>
    public static event Action? Changed;

    public static IntPtr Window
    {
        get
        {
            Look();
            return s_window;
        }
    }

    /// <param name="isVisit">Windows of Nearclip that the user only comes by.</param>
    public static void Follow(Func<IntPtr, bool> isVisit)
    {
        s_isVisit = isVisit;
        // A window that was minimized only tells of the second one when it comes back with Alt+Tab.
        foreach (var change in new[] { Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_MINIMIZEEND })
            Native.SetWinEventHook(change, change, IntPtr.Zero, s_changed, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
    }

    static void Look()
    {
        var front = Native.GetForegroundWindow();
        // Neither the hidden window behind the menu of the icon, nor the taskbar, nor the Start menu, which is gone as soon as something else is in front.
        if (Native.IsWindowVisible(front) && !s_isVisit(front) && Native.ClassOf(front) is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or
            "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland" or "Windows.UI.Core.CoreWindow")) s_window = front;
    }
}
