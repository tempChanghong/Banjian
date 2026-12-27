using Avalonia.Media;

namespace Banjian.Views;

// Use the family name, not the name of a single light cut (MiSans Normal).
// The latter can silently select the system fallback when asked for a heavier face.
internal static class BoardTypography
{
    public static FontFamily Body { get; } = new("MiSans, MiSans VF, MiSans Normal, Microsoft YaHei UI, Noto Sans CJK SC, sans-serif");

    public static FontFamily Numbers { get; } = new("Century Gothic, Segoe UI, MiSans, MiSans VF, Microsoft YaHei UI");
    public static FontWeight Reading => Cuts.Reading;
    public static FontWeight Emphasis => Cuts.Emphasis;
    public static FontWeight Heading => Cuts.Heading;

    // Only resolve glyphs once a view asks for a weight. Windows publishes the static MiSans
    // Medium, Demibold and Semibold cuts at 380/450/520. Asking for 400 can resolve to Bold (630).
    private static class Cuts
    {
        internal static readonly FontWeight Reading = Face(380, Face(330, FontWeight.Normal));
        internal static readonly FontWeight Emphasis = Face(450, FontWeight.Medium);
        internal static readonly FontWeight Heading = Face(520, FontWeight.SemiBold);
    }

    private static FontWeight Face(int value, FontWeight fallback)
    {
        var face = new Typeface(Body, weight: (FontWeight)value).GlyphTypeface;
        return face.FamilyName.StartsWith("MiSans", StringComparison.OrdinalIgnoreCase) && (int)face.Weight == value
            ? (FontWeight)value : fallback;
    }

    public static FontWeight TextWeight(FontWeight weight) => weight switch
    {
        FontWeight.Normal => Reading,
        FontWeight.Medium => Emphasis,
        FontWeight.SemiBold => Heading,
        _ => weight
    };
}
