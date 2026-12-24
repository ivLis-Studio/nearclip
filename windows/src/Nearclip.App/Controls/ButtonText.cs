using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Nearclip.App.Model;

namespace Nearclip.App.Controls;

internal static class ButtonText
{
    /// <summary>A label that goes on in a second line where there is no room for it (long words, large text). Plain text as the
    /// content of a button is cut off instead.</summary>
    public static void SetWrappingText(this ButtonBase button, string text)
    {
        button.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetName(button, Loc.Plain(text));
    }
}
