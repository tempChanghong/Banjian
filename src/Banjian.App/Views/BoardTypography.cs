using Avalonia.Media;

namespace Banjian.Views;

internal static class BoardTypography
{
    // An asset collection keeps measurement and rendering independent of installed MiSans/VF versions.
    public static FontFamily Body { get; } = new("avares://Banjian.App/Assets/Fonts/MiSans#MiSans");
    public static FontFamily Numbers { get; } = new("Century Gothic, Segoe UI");

    // Mixed dates and deadlines shape Han characters separately from the Latin face.
    // A comma-separated family list alone can still resolve those runs to a system font.
    public static FontManagerOptions FontOptions => new()
    {
        FontFallbacks = [new FontFallback { FontFamily = Body, UnicodeRange = UnicodeRange.Parse("U+4E00-9FFF") }]
    };

    // The three static MiSans 4.009 faces use non-standard OS/2 weights.
    public static FontWeight Reading => (FontWeight)380;  // Medium
    public static FontWeight Emphasis => (FontWeight)450; // Demibold
    public static FontWeight Heading => (FontWeight)520;  // Semibold

    public static FontWeight TextWeight(FontWeight weight) => weight switch
    {
        FontWeight.Normal => Reading,
        FontWeight.Medium => Emphasis,
        FontWeight.SemiBold => Heading,
        _ => weight
    };
}
