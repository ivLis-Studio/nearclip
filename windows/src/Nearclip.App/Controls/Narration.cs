using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Nearclip.App.Model;

namespace Nearclip.App.Controls;

internal static class Narration
{
    /// <summary>Has screen readers say something that changed where the focus is not.</summary>
    public static void Say(UIElement element, string text) => FrameworkElementAutomationPeer.CreatePeerForElement(element)?.RaiseNotificationEvent(
        AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, Loc.Plain(text), "Nearclip");
}
