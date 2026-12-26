using System.Text.Json.Serialization;

namespace Nearclip.App.Platform;

/// <summary>A key with its modifiers (MOD_WIN …), as it is kept in the settings.</summary>
internal readonly record struct HotKey(uint Modifiers, uint Key)
{
    [JsonIgnore] public bool IsSet => Key != 0;

    /// <summary>"Win + Alt + V"</summary>
    public override string ToString() => HotKeyService.Describe(Modifiers, Key);

    /// <summary>"Win+Alt+V", where there is little room.</summary>
    [JsonIgnore] public string Short => ToString().Replace(" + ", "+");
}

/// <summary>System-wide shortcuts: the history (default Win+Alt+V), pasting in order (Win+Alt+C, DESIGN.md §9.1) and pinned items
/// (§9.2), each under a number of its own.</summary>
internal sealed class HotKeyService : IDisposable
{
    public const int History = 0x4E43, Queue = 0x4E44;
    /// <summary>While the keys of the history are held: its letter with Shift, and Esc (§12.5).</summary>
    public const int Back = 0x4E46, Leave = 0x4E47;
    /// <summary>The first number of the pinned items.</summary>
    public const int Items = 0x5000;
    const int Probe = 0x4E45;
    const uint KeysAreUp = Native.WM_APP + 2;

    readonly MessageWindow _window;
    readonly Dictionary<int, HotKey> _registered = [];
    bool _suspended;
    HotKey? _held;

    public event Action<int>? Pressed;
    /// <summary>The keys that were held are up.</summary>
    public event Action? LetGo;

    public HotKeyService(MessageWindow window)
    {
        _window = window;
        _window.HotKey += id => { if (IsRegistered(id) || (IsHeld && id is Back or Leave)) Pressed?.Invoke(id); };
        _window.Message += (message, _, _) => { if (message == KeysAreUp) EndHold(); };
    }

    public bool IsRegistered(int id) => _registered.ContainsKey(id);

    public bool Register(int id, HotKey keys)
    {
        Unregister(id);
        if (!keys.IsSet) return false;
        if (!_suspended && !Take(id, keys))
        {
            Log.Write($"hotkey {keys} is taken");
            return false;
        }
        _registered[id] = keys;
        return true;
    }

    bool Take(int id, HotKey keys) => Native.RegisterHotKey(_window.Handle, id, keys.Modifiers | Native.MOD_NOREPEAT, keys.Key);

    public void Unregister(int id)
    {
        if (_registered.Remove(id) && !_suspended) Native.UnregisterHotKey(_window.Handle, id);
    }

    /// <summary>While the user presses the keys of a new shortcut, those in use have to reach the window as well.</summary>
    public void Suspend()
    {
        if (_suspended) return;
        _suspended = true;
        foreach (var id in _registered.Keys) Native.UnregisterHotKey(_window.Handle, id);
    }

    public void Resume()
    {
        if (!_suspended) return;
        _suspended = false;
        foreach (var (id, keys) in _registered.ToList())
            if (!Take(id, keys)) _registered.Remove(id);
    }

    /// <summary>Whether neither Windows nor a program uses these keys.</summary>
    public bool IsFree(HotKey keys)
    {
        if (IsReserved(keys) || !Take(Probe, keys)) return false;
        Native.UnregisterHotKey(_window.Handle, Probe);
        return true;
    }

    /// <summary>Keys that Windows would give away although every program needs them: copying and pasting (Nearclip presses Ctrl+V
    /// itself), undoing, switching and closing windows.</summary>
    static bool IsReserved(HotKey keys) => keys.Modifiers switch
    {
        Native.MOD_CONTROL => keys.Key is 'A' or 'C' or 'V' or 'X' or 'Y' or 'Z' or Native.VK_INSERT,
        Native.MOD_ALT => keys.Key is 0x09 or 0x1B or 0x20 or 0x73, // Tab, Esc, Space, F4
        _ => false,
    };

    public static string Describe(uint modifiers, uint vk)
    {
        var parts = new List<string>();
        if ((modifiers & Native.MOD_WIN) != 0) parts.Add("Win");
        if ((modifiers & Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((modifiers & Native.MOD_ALT) != 0) parts.Add("Alt");
        if ((modifiers & Native.MOD_SHIFT) != 0) parts.Add("Shift");
        parts.Add(KeyName(vk));
        return string.Join(" + ", parts);
    }

    public static string KeyName(uint vk)
    {
        if (vk is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return "F" + (vk - 0x6F);
        var scan = Native.MapVirtualKey(vk, 0);
        var buf = new char[64];
        var n = Native.GetKeyNameText((int)(scan << 16), buf, buf.Length);
        return n > 0 ? new string(buf, 0, n) : "0x" + vk.ToString("X2");
    }

    // ------------------------------------------------------------------ keys that stay down (DESIGN.md §12.5)

    /// <summary>The modifier keys of a shortcut that was pressed have not been let go of yet.</summary>
    public bool IsHeld => _held is not null;

    /// <summary>All of them are down at this moment.</summary>
    public bool IsDown => _held is { } keys && AreDown(keys.Modifiers);

    /// <summary>The shortcut was pressed. Until its modifier keys are up, its letter counts with Shift as well, and so does Esc, which goes on to the next window together with Alt.
    /// Where Windows or a program has a use for these keys already, they stay theirs.</summary>
    /// <remarks>A thread looks at the modifier keys, and only while they are down: the window that opens meanwhile keeps this one busy. A hook would hear of every key in every program, and
    /// Windows would wait for its answer each time.</remarks>
    public void Hold(HotKey keys)
    {
        if (IsHeld) return;
        _held = keys;
        if ((keys.Modifiers & Native.MOD_SHIFT) == 0) Take(Back, keys with { Modifiers = keys.Modifiers | Native.MOD_SHIFT });
        Take(Leave, keys with { Key = Native.VK_ESCAPE });
        Task.Run(() =>
        {
            // Nobody lets go of all of them at once, and the last ones would go to the program that gets the item.
            int[] all = [Native.VK_SHIFT, Native.VK_CONTROL, Native.VK_MENU, Native.VK_LWIN, Native.VK_RWIN, (int)keys.Key];
            for (var late = 0; late < 50 && all.Any(IsKeyDown); late = AreDown(keys.Modifiers) ? 0 : late + 1) Thread.Sleep(10);
            // It comes after every press of the letter that was before it.
            Native.PostMessage(_window.Handle, KeysAreUp, IntPtr.Zero, IntPtr.Zero);
        });
    }

    void EndHold()
    {
        _held = null;
        foreach (var id in new[] { Back, Leave }) Native.UnregisterHotKey(_window.Handle, id);
        LetGo?.Invoke();
    }

    static bool IsKeyDown(int key) => Native.GetAsyncKeyState(key) < 0;

    static bool AreDown(uint modifiers)
    {
        bool Fits(uint modifier, params int[] keys) => (modifiers & modifier) == 0 || keys.Any(IsKeyDown);
        return modifiers != 0 && Fits(Native.MOD_WIN, Native.VK_LWIN, Native.VK_RWIN) && Fits(Native.MOD_CONTROL, Native.VK_CONTROL) && Fits(Native.MOD_ALT, Native.VK_MENU) &&
            Fits(Native.MOD_SHIFT, Native.VK_SHIFT);
    }

    public void Dispose()
    {
        foreach (var id in _registered.Keys.ToList()) Unregister(id);
    }
}
