using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Windows.System;

namespace Nearclip.App.Views;

/// <summary>Something to fill in over the history: a snippet, the name of a folder, the keys for an item. The dialogs of Windows only take the keys once they
/// have faded in, and what is typed until then goes to whatever stands first in them. This one has the cursor in its field before the next key comes.</summary>
public sealed partial class HistoryDialog : UserControl
{
    readonly TaskCompletionSource<bool> _answer = new();
    readonly Control _first;

    /// <param name="first">What the keys are for at the beginning.</param>
    /// <param name="cancel">The button that leaves everything as it was. Null: there is none.</param>
    internal HistoryDialog(string title, FrameworkElement content, Control first, string primary, string? cancel)
    {
        InitializeComponent();
        _first = first;
        AutomationProperties.SetName(this, Loc.Plain(title));
        TitleText.Text = title;
        Body.Children.Add(content);
        Body.SizeChanged += (_, _) => Resized?.Invoke();
        PrimaryButton.SetWrappingText(primary);
        if (cancel is not null) CloseButton.SetWrappingText(cancel);
        else
        {
            CloseButton.Visibility = Visibility.Collapsed;
            Grid.SetColumn(PrimaryButton, 1);
        }
        // In a window that shows for the first time nothing can take the focus before.
        first.Loaded += (_, _) => first.Focus(FocusState.Programmatic);
    }

    /// <summary>What was typed into it is still there when the history opens the next time.</summary>
    internal bool IsDraft { get; init; }

    /// <summary>Its first button can be pressed.</summary>
    internal bool CanAgree { get => PrimaryButton.IsEnabled; set => PrimaryButton.IsEnabled = value; }

    /// <summary>True: the user agreed.</summary>
    internal Task<bool> Answer => _answer.Task;

    /// <summary>It needs more room now, or less.</summary>
    internal event Action? Resized;

    internal void TakeFocus()
    {
        UpdateLayout();
        _first.Focus(FocusState.Programmatic);
    }

    internal void Close(bool agrees = false) => _answer.TrySetResult(agrees);

    void Primary_Click(object sender, RoutedEventArgs e) => Close(agrees: true);

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Dialog_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Escape:
                Close();
                break;
            // In a text of several lines it begins the next one. Held down, it is still the key that opened the dialog.
            case VirtualKey.Enter when CanAgree && !e.KeyStatus.WasKeyDown && e.OriginalSource is not TextBox { AcceptsReturn: true }:
                Close(agrees: true);
                break;
            default:
                return;
        }
        e.Handled = true;
    }
}
