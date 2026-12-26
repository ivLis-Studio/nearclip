using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Nearclip.App.Model;

namespace Nearclip.App.Controls;

/// <summary>Words that stand out, with the weight that the language of the app has for it (<see cref="Loc.Strong"/>).</summary>
public static class Emphasis
{
    public static readonly DependencyProperty IsStrongProperty =
        DependencyProperty.RegisterAttached("IsStrong", typeof(bool), typeof(Emphasis), new PropertyMetadata(false, (d, _) => ((TextBlock)d).FontWeight = Loc.Strong));

    public static bool GetIsStrong(DependencyObject text) => (bool)text.GetValue(IsStrongProperty);
    public static void SetIsStrong(DependencyObject text, bool value) => text.SetValue(IsStrongProperty, value);

    /// <summary>For a dialog, which would give a plain text a weight of its own.</summary>
    internal static TextBlock Title(string text) => new() { Text = text, FontWeight = Loc.Strong, TextWrapping = TextWrapping.Wrap };

    /// <summary>Words after a check mark. In Chinese and Japanese that would come from a font where it is thin.</summary>
    internal static void Check(TextBlock block, string words)
    {
        block.Inlines.Clear();
        block.Inlines.Add(new Run { Text = "✓ ", Language = "en-US" });
        block.Inlines.Add(new Run { Text = words });
    }
}
