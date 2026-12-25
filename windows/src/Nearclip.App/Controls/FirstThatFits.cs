using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Nearclip.App.Controls;

/// <summary>The same thing in several lengths, the longest one first: shows the first that there is room for, or else the last.</summary>
public sealed partial class FirstThatFits : Panel
{
    UIElement? _shown;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        _shown = Children.FirstOrDefault(child => child.DesiredSize.Width <= availableSize.Width) ?? Children.LastOrDefault();
        return _shown?.DesiredSize ?? default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in Children) child.Arrange(child == _shown ? new Rect(0, 0, finalSize.Width, finalSize.Height) : default);
        return finalSize;
    }
}
