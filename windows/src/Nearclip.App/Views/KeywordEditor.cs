using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nearclip.App.Controls;
using Nearclip.App.Model;
using Nearclip.App.Platform;
using Nearclip.Core;
using Windows.System;

namespace Nearclip.App.Views;

/// <summary>The keywords of an item (DESIGN.md §10.1): those it has, each with a button that takes it away, and a field for the next one. Every change is
/// saved at once.</summary>
internal sealed class KeywordEditor
{
    /// <summary>More than all of them together can have.</summary>
    public const int MaxInput = 400;
    static readonly char[] Commas = [',', '，', '、'];

    readonly ClipItem _item;
    readonly Panel _chips;
    readonly TextBox _field = new() { MaxLength = MaxInput, TextWrapping = TextWrapping.Wrap };
    readonly Composition _typing;
    string[] _keywords;
    /// <summary>What is in the field was added while an input method was still at it, which would write it once more into an empty field.</summary>
    bool _isAdded;

    /// <summary>The user is through with it: Enter in the empty field, Ctrl+K, or the button.</summary>
    public event Action? Done;
    public FrameworkElement Content { get; }
    /// <summary>What the keys are for.</summary>
    public Control Field => _field;

    public static string[] Split(string text) => text.Split(Commas);

    /// <summary>As the snippet editor shows them.</summary>
    public static string Joined(IEnumerable<string> keywords) => string.Join(", ", keywords);

    /// <param name="isLine">All of it stands in one line, with a button at its end (DESIGN.md §10.4). Else a dialog is around it.</param>
    public KeywordEditor(ClipItem item, bool isLine)
    {
        (_item, _keywords) = (item, item.Keywords);
        _chips = isLine ? new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 } : new WrapPanel { Spacing = 6 };
        AutomationProperties.SetName(_field, Loc.S("KeywordsNew"));
        _field.TextChanged += (_, _) => TakeCommas();
        _field.PreviewKeyDown += Field_PreviewKeyDown;
        _typing = new Composition(_field);
        _typing.Ended += () =>
        {
            if (_isAdded) _field.Text = "";
            else TakeCommas();
            _isAdded = false;
        };
        var title = new TextBlock
        {
            Text = Format.ShortTitle(item), Style = Themed.Style("TextSecondary"), MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        var info = new TextBlock { Text = Loc.S("KeywordsInfo"), FontSize = 12, Style = Themed.Style("TextSecondary"), TextWrapping = TextWrapping.Wrap };
        Content = isLine ? Line(title, info) : new StackPanel { Spacing = 10, Children = { title, _chips, _field, info } };
        Show();
    }

    Grid Line(TextBlock title, TextBlock info)
    {
        var growth = WindowHelper.Growth;
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        heading.Children.Add(new FontIcon { Glyph = "\uE8EC", FontSize = 14, Style = Themed.Style("IconIris") });
        heading.Children.Add(new TextBlock { Text = Loc.S("KeywordsTitle"), FontWeight = FontWeights.SemiBold });
        title.MaxWidth = 220 * growth;
        heading.Children.Add(title);
        _field.TextWrapping = TextWrapping.NoWrap;
        _field.Width = 240 * growth;
        _field.VerticalAlignment = VerticalAlignment.Center;
        // Only as wide as they are, and not as the room for them.
        (_chips.HorizontalAlignment, _chips.VerticalAlignment) = (HorizontalAlignment.Left, VerticalAlignment.Center);
        // Many long keywords take the place of the explanation.
        (info.MaxLines, info.Width, info.TextAlignment) = (2, 440 * growth, TextAlignment.Right);
        (info.HorizontalAlignment, info.VerticalAlignment) = (HorizontalAlignment.Right, VerticalAlignment.Center);
        var middle = new Grid();
        middle.Children.Add(new ScrollViewer
        {
            Content = _chips, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });
        middle.Children.Add(info);
        void MakeRoom() => info.Visibility = _chips.ActualWidth + 12 + info.Width <= middle.ActualWidth ? Visibility.Visible : Visibility.Collapsed;
        middle.SizeChanged += (_, _) => MakeRoom();
        _chips.SizeChanged += (_, _) => MakeRoom();
        var done = new Button { Content = Loc.S("Done"), Style = Themed.Style("AccentButtonStyle"), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(done, "KeywordsDone");
        done.Click += (_, _) => Done?.Invoke();

        var line = new Grid { ColumnSpacing = 12 };
        foreach (var (part, column) in new FrameworkElement[] { heading, _field, middle, done }.Select((part, i) => (part, i)))
        {
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = part == middle ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetColumn(part, column);
            line.Children.Add(part);
        }
        return line;
    }

    /// <summary>What is in the field becomes a keyword, or several with commas between them.</summary>
    public void Add()
    {
        Take(_field.Text);
        if (_typing.IsOn) _isAdded = true;
        else _field.Text = "";
    }

    /// <summary>A comma ends a keyword like Enter, unless an input method still has it. The box tells of it a moment later: what was typed after it by then
    /// is the beginning of the next one.</summary>
    void TakeCommas()
    {
        var text = _field.Text;
        if (_typing.IsOn || text.LastIndexOfAny(Commas) is not (>= 0 and var comma)) return;
        Take(text[..comma]);
        _field.Text = _field.IsReadOnly ? "" : text[(comma + 1)..];
        _field.SelectionStart = _field.Text.Length;
    }

    void Take(string text) => Keep(Search.CleanKeywords([.. _keywords, .. Split(text)]));

    void Field_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_typing.NeedsKeys) return;
        // The keys that opened the editor close it, too. AltGr types a character, and comes as Ctrl and Alt.
        var closes = e.Key == VirtualKey.K && Keyboard.IsDown(VirtualKey.Control) && !Keyboard.IsDown(VirtualKey.Menu);
        switch (e.Key)
        {
            // Held down, neither of them goes on to close it.
            case VirtualKey.Enter when e.KeyStatus.WasKeyDown:
            case VirtualKey.K when closes && e.KeyStatus.WasKeyDown:
                break;
            case VirtualKey.Enter when string.IsNullOrWhiteSpace(_field.Text):
            case VirtualKey.K when closes:
                Done?.Invoke();
                break;
            case VirtualKey.Enter:
                Add();
                break;
            // Held down, it only empties the field.
            case VirtualKey.Back when _field.Text.Length == 0 && _keywords.Length > 0 && !e.KeyStatus.WasKeyDown:
                Keep(_keywords[..^1]);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void Keep(string[] keywords)
    {
        if (keywords.SequenceEqual(_keywords)) return;
        _keywords = keywords;
        AppHost.Current.Model.SetKeywords(_item, keywords);
        Show();
        Narration.Say(_field, Joined(keywords));
    }

    void Show()
    {
        _chips.Children.Clear();
        foreach (var keyword in _keywords) _chips.Children.Add(Chip(keyword));
        _chips.Visibility = _keywords.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // It keeps the cursor when it takes no more, so that Backspace and Enter still work in it.
        _field.IsReadOnly = _keywords.Length == Search.MostKeywords;
        _field.PlaceholderText = _field.IsReadOnly ? Loc.F("KeywordsFull", Search.MostKeywords) : Loc.S("KeywordsHint");
    }

    Border Chip(string keyword)
    {
        var remove = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 9 }, MinWidth = 22, MinHeight = 22, Padding = new Thickness(4),
            Style = (Style)Application.Current.Resources["SubtleIconButton"],
        };
        var label = Loc.F("KeywordsRemove", keyword);
        AutomationProperties.SetName(remove, Loc.Plain(label));
        ToolTipService.SetToolTip(remove, label);
        remove.Click += (_, _) =>
        {
            Keep([.. _keywords.Where(k => k != keyword)]);
            _field.Focus(FocusState.Programmatic); // The button is gone.
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        content.Children.Add(KeywordPanel.Label(keyword, isFound: false, size: 13));
        content.Children.Add(remove);
        return new Border { Child = content, Padding = new Thickness(9, 0, 2, 0), CornerRadius = new CornerRadius(12), Style = Themed.Style("ChipKeyword") };
    }
}
