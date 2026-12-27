using Avalonia;
using Avalonia.Controls;

namespace Banjian.Views;

// The first action stays in the lower corner. Wrap less frequent actions above it
// without reversing the chronological controls or rebuilding focused buttons.
internal sealed class ReaderDock : Panel
{
    public static readonly StyledProperty<bool> DockLeftProperty =
        AvaloniaProperty.Register<ReaderDock, bool>(nameof(DockLeft));
    public bool DockLeft
    {
        get => GetValue(DockLeftProperty);
        set => SetValue(DockLeftProperty, value);
    }

    static ReaderDock() => AffectsArrange<ReaderDock>(DockLeftProperty);

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return Pack(availableSize.Width, null);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Pack(finalSize.Width, finalSize.Height);
        return finalSize;
    }

    private Size Pack(double width, double? bottom)
    {
        const double gap = 6;
        double used = 0, height = 0, row = 0, widest = 0;
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            var size = child.DesiredSize.WithWidth(Math.Min(width, child.DesiredSize.Width));
            if (used > 0 && used + gap + size.Width > width)
            {
                height += row + gap;
                row = used = 0;
            }
            if (used > 0) used += gap;
            if (bottom is { } edge)
                child.Arrange(new Rect(DockLeft ? used : width - used - size.Width,
                    edge - height - size.Height, size.Width, size.Height));
            used += size.Width;
            row = Math.Max(row, size.Height);
            widest = Math.Max(widest, used);
        }
        return new Size(widest, height + row);
    }

    // Even on a large display, the reader should end just above the chosen lower corner.
    internal static Thickness Insets(Size host, double width, double height, double gap, bool left)
    {
        double away = Math.Max(gap, host.Width - width - gap);
        return new Thickness(left ? gap : away, Math.Max(gap, host.Height - height - gap),
            left ? away : gap, gap);
    }
}
