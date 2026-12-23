using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace Cloudie.App.Controls;

/// <summary>
/// One line of elements, left to right, in which each gets the room the ones before it left. A horizontal
/// StackPanel offers every child endless width, so a long song name in one never trimmed: it ran on under the
/// next column and was cut off mid-letter. Here the first text that does not fit trims itself with an ellipsis,
/// and what comes after it, having no room at all, is not drawn.
/// </summary>
public partial class LinePanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(LinePanel), new PropertyMetadata(0.0, (d, _) => ((LinePanel)d).InvalidateMeasure()));

    /// <summary>The gap between two children that are both there; a collapsed one takes none.</summary>
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        double used = 0, height = 0;
        foreach (var child in Children)
        {
            var gap = used > 0 ? Spacing : 0;
            child.Measure(new Size(Math.Max(0, availableSize.Width - used - gap), availableSize.Height));
            var width = child.DesiredSize.Width;
            if (width > 0) used += gap + width;
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(used, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double x = 0;
        foreach (var child in Children)
        {
            var gap = x > 0 ? Spacing : 0;
            var width = Math.Min(child.DesiredSize.Width, Math.Max(0, finalSize.Width - x - gap));
            // A child with no room left would still draw: a text its ellipsis, a badge its padding. Its own
            // VerticalAlignment places it in the line, as it would in a StackPanel.
            child.Opacity = width < 1 ? 0 : 1;
            child.Arrange(new Rect(width < 1 ? x : x + gap, 0, width, finalSize.Height));
            if (width >= 1) x += gap + width;
        }
        return finalSize;
    }
}
