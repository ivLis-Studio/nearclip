using Microsoft.UI.Input;
using Windows.System;
using Windows.UI.Core;

namespace Nearclip.App.Controls;

internal static class Keyboard
{
    /// <summary>Whether a key was down when what is being handled happened.</summary>
    public static bool IsDown(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) == CoreVirtualKeyStates.Down;
}
