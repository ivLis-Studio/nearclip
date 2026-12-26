using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nearclip.App.Model;

namespace Nearclip.App.Views;

/// <summary>"Folder" in an editor: one of the folders, or a new one with a box for its name (DESIGN.md §9.5).</summary>
internal sealed partial class FolderChoice : StackPanel
{
    readonly ComboBox _choice = new() { Header = Loc.S("FolderLabel"), PlaceholderText = Loc.S("FolderNone"), HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBox _name = new() { PlaceholderText = Loc.S("FolderName"), MaxLength = 40, IsSpellCheckEnabled = false };
    /// <summary>In the order of the choices. "": none.</summary>
    readonly List<string> _folders;

    /// <summary>Another one was chosen, or its name is being typed.</summary>
    public event Action? Changed;

    /// <param name="canBeNone">"No folder" is a choice as well.</param>
    public FolderChoice(string current, bool canBeNone)
    {
        Spacing = 6;
        _folders = [.. canBeNone ? [""] : Array.Empty<string>(), .. AppHost.Current.Model.Folders];
        if (current.Length > 0 && !_folders.Contains(current)) _folders.Add(current);
        foreach (var folder in _folders) _choice.Items.Add(folder.Length > 0 ? folder : Loc.S("FolderNone"));
        _choice.Items.Add(Loc.S("FolderNew"));
        _choice.SelectedIndex = _folders.IndexOf(current);
        AutomationProperties.SetName(_name, Loc.S("FolderName"));
        if (_folders.Count == 0)
        {
            // The first folder needs a name right away.
            _choice.SelectedIndex = 0;
            _choice.Visibility = Visibility.Collapsed;
            _name.Header = Loc.S("FolderLabel");
        }
        _name.Visibility = IsNew ? Visibility.Visible : Visibility.Collapsed;
        _choice.SelectionChanged += (_, _) =>
        {
            _name.Visibility = IsNew ? Visibility.Visible : Visibility.Collapsed;
            if (IsNew) _name.Focus(FocusState.Programmatic);
            Changed?.Invoke();
        };
        _name.TextChanged += (_, _) => Changed?.Invoke();
        Children.Add(_choice);
        Children.Add(_name);
    }

    bool IsNew => _choice.SelectedIndex == _folders.Count;

    /// <summary>"": none, or no name for a new one yet.</summary>
    public string Chosen => IsNew ? _name.Text : _choice.SelectedIndex >= 0 ? _folders[_choice.SelectedIndex] : "";
}
