using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Nearclip.App.Controls;

/// <summary>What is typed into a search box (DESIGN.md §10.2): it tells of every letter at once, and also of a syllable that an input method is still putting together.</summary>
internal sealed class SearchTyping
{
    readonly AutoSuggestBox _search;
    readonly TextBox _box;
    readonly Composition _composition;
    readonly Control _aside;

    /// <param name="aside">Something that can have the focus for a moment.</param>
    SearchTyping(AutoSuggestBox search, TextBox box, Action<string> changed, Control aside)
    {
        (_search, _box, _aside) = (search, box, aside);
        // What people look for is mostly in no dictionary.
        box.IsSpellCheckEnabled = false;
        box.TextChanged += (_, _) => changed(box.Text);
        _composition = new Composition(box);
        box.ApplyTemplate();
        if (Tree.In(box).OfType<Button>().FirstOrDefault(b => b.Name == "DeleteButton") is not { } cross) return;
        cross.Click += (_, _) => { if (_composition.IsOn) Empty(); };
    }

    /// <summary>Once the box is loaded. Null: it has no text box yet.</summary>
    public static SearchTyping? Follow(AutoSuggestBox search, Action<string> changed, Control aside)
    {
        search.ApplyTemplate();
        return Tree.In(search).OfType<TextBox>().FirstOrDefault() is { } box ? new(search, box, changed, aside) : null;
    }

    /// <summary>What can be read in the box.</summary>
    public string Text => _box.Text;

    /// <summary>Enter and the arrow keys are for the input method.</summary>
    public bool NeedsKeys => _composition.NeedsKeys;

    /// <summary>What the box still says does not count any more.</summary>
    public bool IsEmptying { get; private set; }

    /// <summary>Takes away what is in the box. An input method would write its syllable into the empty one all the same. Without the cursor it is through with it.</summary>
    /// <param name="comesBack">The cursor is in the box again after that.</param>
    public void Empty(bool comesBack = true)
    {
        if (!_composition.IsOn)
        {
            _box.Text = "";
            return;
        }
        IsEmptying = true;
        _composition.Ended += Finish;
        _aside.Focus(FocusState.Programmatic);

        void Finish()
        {
            _composition.Ended -= Finish;
            IsEmptying = false;
            _box.Text = "";
            if (comesBack) _search.Focus(FocusState.Programmatic);
        }
    }
}
