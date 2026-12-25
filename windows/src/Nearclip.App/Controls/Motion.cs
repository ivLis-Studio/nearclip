using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;

namespace Nearclip.App.Controls;

/// <summary>How things come up, unless animations are turned off in Windows.</summary>
internal static class Motion
{
    public static bool IsOn => new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    /// <summary>The element fades in on its way to its place.</summary>
    /// <param name="from">Where it comes from: so far below its place, or above it when this is negative.</param>
    public static void Appear(UIElement element, float from)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        if (!IsOn)
        {
            visual.Opacity = 1;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            return;
        }
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f, ease);
        fade.Duration = TimeSpan.FromMilliseconds(180);
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0f, new Vector3(0, from, 0));
        slide.InsertKeyFrame(1f, Vector3.Zero, ease);
        slide.Duration = TimeSpan.FromMilliseconds(220);
        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", slide);
    }
}
