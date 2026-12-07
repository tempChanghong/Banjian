using Banjian.Core;

internal static class WindowBoundsFitChecks
{
    internal static void Run()
    {
        const double requestedWidth = 1500;
        const double requestedHeight = 900;
        const double defaultMinWidth = 820;
        const double defaultMinHeight = 540;

        var large = WindowBoundsFit.Fit(requestedWidth, requestedHeight, defaultMinWidth, defaultMinHeight, 1920, 1040);
        Require(large.Width == 1500 && large.Height == 900 &&
            large.MinWidth == 820 && large.MinHeight == 540,
            "a 4K work area keeps the requested 1500x900 window and its original minimums");

        var hidpi2k = WindowBoundsFit.Fit(requestedWidth, requestedHeight, defaultMinWidth, defaultMinHeight, 1280, 680);
        Require(hidpi2k.Width is <= 1280 and >= 820 && hidpi2k.Height is <= 680 and >= 540 &&
            hidpi2k.MinWidth == 820 && hidpi2k.MinHeight == 540,
            "a 2K 200% work area fits the window within the work area while keeping minimums");

        var hidpi175 = WindowBoundsFit.Fit(requestedWidth, requestedHeight, defaultMinWidth, defaultMinHeight, 1462, 782);
        Require(hidpi175.Width <= 1462 && hidpi175.Height <= 782 && hidpi175.Height >= 540 &&
            hidpi175.MinWidth == 820 && hidpi175.MinHeight == 540,
            "a 2K 175% work area caps the window without dropping below the minimum height");

        var small = WindowBoundsFit.Fit(requestedWidth, requestedHeight, defaultMinWidth, defaultMinHeight, 910, 512);
        Require(small.MinHeight == 512 && small.MinHeight <= 512 && small.Height <= 512 && small.Width <= 910 &&
            small.MinWidth == 820,
            "a small 150% work area collapses the minimum height to the available work area");

        (double Width, double Height)[] invalidWorkAreas =
        [
            (0, 1040),
            (-1, 1040),
            (double.NaN, 1040),
            (1920, 0),
            (1920, -1),
            (1920, double.NaN)
        ];
        foreach ((double width, double height) in invalidWorkAreas)
        {
            var fallback = WindowBoundsFit.Fit(requestedWidth, requestedHeight, defaultMinWidth, defaultMinHeight,
                width, height);
            Require(fallback.Width == requestedWidth && fallback.Height == requestedHeight &&
                fallback.MinWidth == defaultMinWidth && fallback.MinHeight == defaultMinHeight,
                $"an invalid work area ({width}x{height}) falls back to the requested size and minimums");
        }

        var zeroMinimums = WindowBoundsFit.Fit(requestedWidth, requestedHeight, 0, 0, 1280, 680);
        Require(double.IsFinite(zeroMinimums.MinWidth) && zeroMinimums.MinWidth >= 0 &&
            double.IsFinite(zeroMinimums.MinHeight) && zeroMinimums.MinHeight >= 0 &&
            zeroMinimums.Width <= 1280 && zeroMinimums.Height <= 680,
            "zero minimums stay finite and still fit the work area");

        var missingMinimums = WindowBoundsFit.Fit(requestedWidth, requestedHeight, double.NaN, double.PositiveInfinity,
            1280, 680);
        Require(double.IsFinite(missingMinimums.MinWidth) && missingMinimums.MinWidth >= 0 &&
            double.IsFinite(missingMinimums.MinHeight) && missingMinimums.MinHeight >= 0 &&
            double.IsFinite(missingMinimums.Width) && missingMinimums.Width <= 1280 &&
            double.IsFinite(missingMinimums.Height) && missingMinimums.Height <= 680,
            "non-finite minimums never leak into the fitted window bounds");
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }
}
