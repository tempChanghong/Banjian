using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;

namespace Banjian.Views;

// Only display a complete single line. A clipped condition can reverse a teacher's instruction.
internal sealed class PreparationSummaryPanel : Panel
{
    private Control? _selected;

    protected override Size MeasureOverride(Size availableSize)
    {
        _selected = null;
        foreach (var child in Children)
        {
            if (child is not TextBlock { IsVisible: true } text) continue;
            text.Measure(Size.Infinity);
            if (text.DesiredSize.Width <= 0 || text.DesiredSize.Width > availableSize.Width ||
                text.DesiredSize.Height > availableSize.Height || text.TextLayout.TextLines.Count != 1) continue;
            _selected = text;
            return text.DesiredSize;
        }
        return default;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in Children)
        {
            bool show = child == _selected && child.DesiredSize.Width <= finalSize.Width &&
                child.DesiredSize.Height <= finalSize.Height;
            AutomationProperties.SetAccessibilityView(child, show ? AccessibilityView.Default : AccessibilityView.Raw);
            child.Arrange(show ? new Rect(finalSize) : default);
        }
        return finalSize;
    }
}
