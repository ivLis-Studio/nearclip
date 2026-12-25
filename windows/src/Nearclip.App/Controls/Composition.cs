using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Controls;

/// <summary>What an input method is still putting together in a text box (DESIGN.md §10.2). The text of the box has it already and can be taken as
/// it is, but not be changed.</summary>
internal sealed class Composition
{
    readonly TextBox _box;
    (int Start, int Length)? _range;

    /// <summary>The input method is through with it.</summary>
    public event Action? Ended;

    public Composition(TextBox box)
    {
        _box = box;
        box.TextCompositionStarted += (_, e) => _range = (e.StartIndex, e.Length);
        box.TextCompositionChanged += (_, e) => _range = (e.StartIndex, e.Length);
        box.TextCompositionEnded += (_, _) => End();
        // It does not go on without the cursor.
        box.LostFocus += (_, _) => End();
    }

    public bool IsOn => _range is not null;

    /// <summary>Enter and the arrow keys are for the input method, to choose what was meant. Korean needs no choice: it stays as it is when a key does
    /// something else.</summary>
    public bool NeedsKeys => _range is var (start, length) && start + length <= _box.Text.Length && !_box.Text.Substring(start, length).All(Loc.IsHangul);

    void End()
    {
        if (_range is null) return;
        _range = null;
        // At this moment it is still writing.
        _box.DispatcherQueue.TryEnqueue(() => Ended?.Invoke());
    }
}
