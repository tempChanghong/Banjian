using Avalonia;
using Avalonia.Controls;

namespace Banjian.Views;

// Keep short subjects in a common column. A long subject gets the full line above its reminder.
internal sealed class PreparationRowPanel : Panel
{
    private const double Gap = 16;
    private bool _stack;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 2) return default;
        var course = Children[0];
        var reminder = Children[1];
        course.Measure(Size.Infinity);
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : course.DesiredSize.Width * 5 + Gap;
        double column = Math.Floor((width - Gap) / 5);
        _stack = course.DesiredSize.Width > column;
        if (_stack) course.Measure(new Size(width, double.PositiveInfinity));
        reminder.Measure(new Size(_stack ? width : width - column - Gap, double.PositiveInfinity));
        return new Size(width, _stack ? course.DesiredSize.Height + 4 + reminder.DesiredSize.Height
            : Math.Max(course.DesiredSize.Height, reminder.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count != 2) return finalSize;
        double width = finalSize.Width;
        double column = _stack ? width : Math.Max(0, Math.Floor((width - Gap) / 5));
        double x = _stack ? 0 : column + Gap;
        double y = _stack ? Children[0].DesiredSize.Height + 4 : 0;
        Children[0].Arrange(new Rect(0, 0, column, Children[0].DesiredSize.Height));
        Children[1].Arrange(new Rect(x, y, Math.Max(0, width - x), Math.Max(0, finalSize.Height - y)));
        return finalSize;
    }
}
