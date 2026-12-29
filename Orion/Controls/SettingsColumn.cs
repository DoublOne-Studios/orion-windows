using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using Windows.Foundation;

namespace Orion
{
    /// <summary>
    /// A Settings category's content: children stacked top to bottom in one
    /// centered column that is never wider than <see cref="MaxColumnWidth"/>.
    /// </summary>
    /// <remarks>
    /// This replaces a StackPanel with a MaxWidth. Directly inside a
    /// ScrollViewer, a stretched element with a MaxWidth reports its desired
    /// width as the scroll width, and the ScrollViewer centers it a second time
    /// on top of the normal layout. That pushed the column past the right edge
    /// in wide windows. This panel takes the full width and centers its
    /// children itself.
    /// </remarks>
    public sealed partial class SettingsColumn : Panel
    {
        private const double MaxColumnWidth = 780;

        // Space kept free on the right (for the scroll bar) and at the end of
        // the page. Part of the panel, not a Margin, so that nothing but the
        // panel decides where the column goes.
        private const double RightGutter = 24;
        private const double BottomGutter = 36;

        private static double ColumnWidth(double available) =>
            Math.Clamp(available - RightGutter, 0, MaxColumnWidth);

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = ColumnWidth(availableSize.Width);
            double childWidth = 0;
            double height = 0;
            foreach (UIElement child in Children)
            {
                child.Measure(new Size(width, double.PositiveInfinity));
                childWidth = Math.Max(childWidth, child.DesiredSize.Width);
                height += child.DesiredSize.Height;
            }
            return new Size(childWidth + RightGutter, height + BottomGutter);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double width = ColumnWidth(finalSize.Width);
            double x = Math.Max(0, Math.Floor((finalSize.Width - RightGutter - width) / 2));
            double y = 0;
            foreach (UIElement child in Children)
            {
                double height = child.DesiredSize.Height;
                child.Arrange(new Rect(x, y, width, height));
                y += height;
            }
            return finalSize;
        }
    }
}
