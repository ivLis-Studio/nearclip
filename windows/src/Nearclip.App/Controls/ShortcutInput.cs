using Microsoft.UI.Input;
using Nearclip.App.Platform;
using Windows.System;
using Windows.UI.Core;

namespace Nearclip.App.Controls;

/// <summary>Reads the keys of a new shortcut while they are being pressed.</summary>
internal static class ShortcutInput
{
    static bool Down(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;

    static bool IsModifier(VirtualKey key) =>
        key is VirtualKey.Control or VirtualKey.Menu or VirtualKey.Shift or VirtualKey.LeftWindows or VirtualKey.RightWindows or VirtualKey.LeftControl
            or VirtualKey.RightControl or VirtualKey.LeftMenu or VirtualKey.RightMenu or VirtualKey.LeftShift or VirtualKey.RightShift;

    /// <summary>The modifiers that are down and the key that was just pressed, which is missing while only modifiers are.</summary>
    public static HotKey Read(VirtualKey pressed)
    {
        uint modifiers = 0;
        if (Down(VirtualKey.Control)) modifiers |= Native.MOD_CONTROL;
        if (Down(VirtualKey.Menu)) modifiers |= Native.MOD_ALT;
        if (Down(VirtualKey.Shift)) modifiers |= Native.MOD_SHIFT;
        if (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows)) modifiers |= Native.MOD_WIN;
        return new HotKey(modifiers, IsModifier(pressed) ? 0 : (uint)pressed);
    }

    /// <summary>Shift alone would take a letter away from every program.</summary>
    public static bool HasModifier(HotKey keys) => (keys.Modifiers & (Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_WIN)) != 0;

    /// <summary>"Ctrl + Alt + …"</summary>
    public static string Incomplete(HotKey keys) => (keys with { Key = 0x41 }).ToString()[..^1] + "…";
}
