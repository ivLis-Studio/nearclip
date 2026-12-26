using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace Nearclip.App.Controls;

/// <summary>How things come up, unless animations are turned off in Windows.</summary>
internal static class Motion
{
    public static bool IsOn => new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    /// <summary>Ends when everything has been drawn as it is now. In a window that Windows does not draw that never happens, so it does not wait for long.</summary>
    public static async Task DrawnAsync()
    {
        var drawn = new TaskCompletionSource();
        void Drawn(object? sender, RenderedEventArgs e) => drawn.TrySetResult();
        CompositionTarget.Rendered += Drawn;
        await Task.WhenAny(drawn.Task, Task.Delay(120));
        CompositionTarget.Rendered -= Drawn;
    }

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

    /// <summary>The element shows for a moment and then fades away.</summary>
    /// <param name="seconds">All of that.</param>
    public static void Flash(UIElement element, double seconds = 1.7)
    {
        element.Visibility = Visibility.Visible;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 1f);
        fade.InsertKeyFrame(0.7f, 1f);
        if (IsOn) fade.InsertKeyFrame(1f, 0f);
        else fade.InsertKeyFrame(1f, 0f, visual.Compositor.CreateStepEasingFunction());
        fade.Duration = TimeSpan.FromSeconds(seconds);
        visual.StartAnimation("Opacity", fade);
    }
}
