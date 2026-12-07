namespace Banjian.Core;

public readonly record struct WindowBoundsFitResult(double Width, double Height, double MinWidth, double MinHeight);

public static class WindowBoundsFit
{
    public static WindowBoundsFitResult Fit(
        double requestedWidth,
        double requestedHeight,
        double defaultMinWidth,
        double defaultMinHeight,
        double workAreaWidthDip,
        double workAreaHeightDip,
        double marginDip = 24)
    {
        if (!double.IsFinite(workAreaWidthDip) || workAreaWidthDip <= 0 ||
            !double.IsFinite(workAreaHeightDip) || workAreaHeightDip <= 0)
        {
            return new(requestedWidth, requestedHeight, defaultMinWidth, defaultMinHeight);
        }

        // A missing or invalid minimum must never leak NaN/Infinity into Window.MinWidth/MinHeight.
        double safeDefaultMinWidth = double.IsFinite(defaultMinWidth) && defaultMinWidth > 0 ? defaultMinWidth : 0;
        double safeDefaultMinHeight = double.IsFinite(defaultMinHeight) && defaultMinHeight > 0 ? defaultMinHeight : 0;
        double minWidth = Math.Min(safeDefaultMinWidth, workAreaWidthDip);
        double minHeight = Math.Min(safeDefaultMinHeight, workAreaHeightDip);
        double margin = double.IsFinite(marginDip) ? Math.Max(0, marginDip) : 0;
        double maxUsableWidth = workAreaWidthDip <= safeDefaultMinWidth
            ? workAreaWidthDip
            : Math.Min(workAreaWidthDip, Math.Max(minWidth, workAreaWidthDip - margin));
        double maxUsableHeight = workAreaHeightDip <= safeDefaultMinHeight
            ? workAreaHeightDip
            : Math.Min(workAreaHeightDip, Math.Max(minHeight, workAreaHeightDip - margin));

        double width = double.IsFinite(requestedWidth) && requestedWidth > 0
            ? Math.Clamp(requestedWidth, minWidth, maxUsableWidth)
            : maxUsableWidth;
        double height = double.IsFinite(requestedHeight) && requestedHeight > 0
            ? Math.Clamp(requestedHeight, minHeight, maxUsableHeight)
            : maxUsableHeight;
        return new(width, height, minWidth, minHeight);
    }
}
