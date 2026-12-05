using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Banjian.Core;

namespace Banjian.Views;

internal sealed class NoticeBandPanel : Panel
{
    private const double MinimumSlotWidth = 44;
    private double[] naturalWidths = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count == 0) return default;

        naturalWidths = new double[Children.Count];
        var naturalSize = new Size(double.PositiveInfinity, availableSize.Height);
        for (var i = 0; i < Children.Count; i++)
        {
            Children[i].Measure(naturalSize);
            naturalWidths[i] = Children[i].DesiredSize.Width;
        }

        double width = double.IsPositiveInfinity(availableSize.Width) ? naturalWidths.Sum() : availableSize.Width;
        var widths = AllocateWidths(width);
        double height = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            Children[i].Measure(new Size(widths[i], availableSize.Height));
            height = Math.Max(height, Children[i].DesiredSize.Height);
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var widths = AllocateWidths(finalSize.Width);
        double left = 0;
        for (var i = 0; i < widths.Length; i++)
        {
            double right = i == widths.Length - 1 ? finalSize.Width : left + widths[i];
            Children[i].Arrange(new Rect(left, 0, Math.Max(0, right - left), finalSize.Height));
            left = right;
        }
        return finalSize;
    }

    private double[] AllocateWidths(double width)
    {
        int count = Children.Count;
        if (count == 0) return [];

        double equalWidth = width / count;
        var widths = Enumerable.Repeat(equalWidth, count).ToArray();
        if (count == 1 || equalWidth <= MinimumSlotWidth || naturalWidths.Length != count) return widths;

        var notices = Children.Select(child => (child as ContentPresenter)?.Content as SchoolNotice ?? child.DataContext as SchoolNotice)
            .ToArray();
        int urgentCount = notices.Count(notice => notice?.IsUrgent == true);
        if (urgentCount == 0 || urgentCount == count) return widths;

        double wide = Math.Clamp((width - 600) / 440, 0, 1);
        double urgentShare = count == 2 ? .62 : urgentCount == 2 ? .40 - .02 * wide : .50 - .04 * wide;
        var adjustments = new double[count];
        double demand = 0, available = 0;
        for (var i = 0; i < count; i++)
        {
            if (notices[i]?.IsUrgent == true)
            {
                adjustments[i] = Math.Clamp(naturalWidths[i] - equalWidth, 0, width * urgentShare - equalWidth);
                demand += adjustments[i];
            }
            else
            {
                double retainedShare = notices[i]?.IsImportant == true ? .82 : .66;
                double minimum = Math.Max(MinimumSlotWidth, equalWidth * retainedShare);
                adjustments[i] = minimum - equalWidth;
                available -= adjustments[i];
            }
        }

        if (demand == 0 || available == 0) return widths;

        // Share borrowed space among the headlines that need it. Short urgent titles stay at the baseline.
        double borrowed = Math.Min(demand, available);
        for (var i = 0; i < count; i++)
        {
            widths[i] += adjustments[i] * (borrowed / (adjustments[i] > 0 ? demand : available));
        }
        return widths;
    }
}
