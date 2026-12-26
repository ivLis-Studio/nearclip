using System.Runtime.InteropServices;

namespace Nearclip.App.Platform;

/// <summary>Hidden top-level window that receives clipboard updates, hotkeys, tray callbacks and shell broadcasts
/// (a message-only window would miss <c>TaskbarCreated</c>). Lives on the UI thread.</summary>
internal sealed class MessageWindow : IDisposable
{
    public const string ClassName = "NearclipMessageWindow";

    readonly Native.WndProc _proc;
    public IntPtr Handle { get; }
    public uint TaskbarCreatedMessage { get; }

    public event Action? ClipboardChanged;
    /// <summary>An app asks for a format that Nearclip promised (delayed rendering, DESIGN.md §9.1). It waits for the answer.</summary>
    public event Action<uint>? RenderFormat;
    /// <summary>This window goes away: what it promised has to be on the clipboard before.</summary>
    public event Action? RenderAllFormats;
    /// <summary>What this window put on the clipboard was replaced.</summary>
    public event Action? ClipboardTaken;
    public event Action<int>? HotKey;
    public event Action? TaskbarCreated;
    public event Action? SettingsChanged;
    /// <summary>The battery level, the power supply or battery saver changed.</summary>
    public event Action? PowerChanged;
    /// <summary>The PC woke from sleep.</summary>
    public event Action? Woke;
    /// <summary>The user is at the PC itself now, or comes from another one (Remote Desktop).</summary>
    public event Action? SessionMoved;
    /// <summary>The user logs off, or the PC shuts down. Windows ends the process soon after.</summary>
    public event Action? SessionEnds;
    public event Action<uint, IntPtr, IntPtr>? Message;
    /// <summary>Command line forwarded by a later launch (see <see cref="Program"/>).</summary>
    public event Action<IReadOnlyList<string>>? CommandLine;

    /// <param name="title">Window title; later launches find the running instance by class and title.</param>
    public MessageWindow(string title)
    {
        _proc = WndProc;
        var cls = new Native.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<Native.WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = Native.GetModuleHandle(null),
            lpszClassName = ClassName,
        };
        Native.RegisterClassEx(ref cls);
        Handle = Native.CreateWindowEx(Native.WS_EX_TOOLWINDOW, cls.lpszClassName, title, Native.WS_POPUP, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, cls.hInstance, IntPtr.Zero);
        TaskbarCreatedMessage = Native.RegisterWindowMessage("TaskbarCreated");
        Native.AddClipboardFormatListener(Handle);
        Native.WTSRegisterSessionNotification(Handle, 0); // only this session
    }

    IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            switch (msg)
            {
                case Native.WM_CLIPBOARDUPDATE:
                    ClipboardChanged?.Invoke();
                    return IntPtr.Zero;
                case Native.WM_RENDERFORMAT:
                    RenderFormat?.Invoke((uint)wParam);
                    return IntPtr.Zero;
                case Native.WM_RENDERALLFORMATS:
                    RenderAllFormats?.Invoke();
                    return IntPtr.Zero;
                case Native.WM_DESTROYCLIPBOARD:
                    ClipboardTaken?.Invoke();
                    return IntPtr.Zero;
                case Native.WM_HOTKEY:
                    HotKey?.Invoke((int)wParam);
                    return IntPtr.Zero;
                case Native.WM_SETTINGCHANGE:
                case Native.WM_THEMECHANGED:
                    SettingsChanged?.Invoke();
                    break;
                case Native.WM_POWERBROADCAST:
                    if (wParam == Native.PBT_APMPOWERSTATUSCHANGE) PowerChanged?.Invoke();
                    else if (wParam == Native.PBT_APMRESUMEAUTOMATIC) Woke?.Invoke();
                    break;
                case Native.WM_WTSSESSION_CHANGE:
                    if (wParam == Native.WTS_CONSOLE_CONNECT || wParam == Native.WTS_REMOTE_CONNECT) SessionMoved?.Invoke();
                    break;
                case Native.WM_ENDSESSION:
                    if (wParam != IntPtr.Zero) SessionEnds?.Invoke();
                    return IntPtr.Zero;
                case Native.WM_COPYDATA:
                    var data = Marshal.PtrToStructure<Native.COPYDATASTRUCT>(lParam);
                    if (data.dwData != Program.ForwardTag || data.lpData == IntPtr.Zero || data.cbData < 2) break;
                    var text = Marshal.PtrToStringUni(data.lpData, data.cbData / 2).TrimEnd('\0');
                    var args = text.Split('\0').Where(a => a.Length > 0).ToList();
                    // Handle it after SendMessage returns so the sender is not kept waiting by dialogs.
                    Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()?.TryEnqueue(() => CommandLine?.Invoke(args));
                    return (IntPtr)1;
            }
            if (msg == TaskbarCreatedMessage && msg != 0) TaskbarCreated?.Invoke();
            Message?.Invoke(msg, wParam, lParam);
        }
        catch (Exception e)
        {
            Log.Write("message window: " + e);
        }
        return Native.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        Native.RemoveClipboardFormatListener(Handle);
        Native.WTSUnRegisterSessionNotification(Handle);
        Native.DestroyWindow(Handle);
    }
}
