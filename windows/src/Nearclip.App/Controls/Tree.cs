using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Nearclip.App.Controls;

/// <summary>What is around an element and in it.</summary>
internal static class Tree
{
    /// <summary>The element itself, what it is in, and so on.</summary>
    public static IEnumerable<DependencyObject> Around(object? element)
    {
        for (var node = element as DependencyObject; node is not null; node = VisualTreeHelper.GetParent(node)) yield return node;
    }

    public static bool IsWithin(object? element, DependencyObject part) => Around(element).Contains(part);

    /// <summary>Everything in it, from the top down.</summary>
    public static IEnumerable<DependencyObject> In(DependencyObject element) => Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(element))
        .Select(i => VisualTreeHelper.GetChild(element, i)).SelectMany(child => In(child).Prepend(child));
}
