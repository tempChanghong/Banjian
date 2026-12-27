using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Banjian.Views;

internal sealed class ClassroomIcon : Control
{
    private const double ViewBoxSize = 24;
    private const double LineWidth = 2.1;

    public static Geometry Previous { get; } = Geometry.Parse("M14.5 5.5 L8 12 L14.5 18.5");
    public static Geometry Next { get; } = Geometry.Parse("M9.5 5.5 L16 12 L9.5 18.5");
    public static Geometry Calendar { get; } = Geometry.Parse(
        "M6 5.5 H18 A2.5 2.5 0 0 1 20.5 8 V18 A2.5 2.5 0 0 1 18 20.5 H6 A2.5 2.5 0 0 1 3.5 18 V8 " +
        "A2.5 2.5 0 0 1 6 5.5 Z M8 3.2 V6.8 M16 3.2 V6.8 M3.5 10.2 H20.5");
    public static Geometry Bell { get; } = Geometry.Parse(
        "M18 10 A6 6 0 0 0 6 10 C6 14.5 4.2 16.5 3.5 17.5 H20.5 C19.8 16.5 18 14.5 18 10 Z " +
        "M9.8 20.3 A2.4 2.4 0 0 0 14.2 20.3");
    public static Geometry More { get; } = Geometry.Parse("M5 12 h.3 M12 12 h.3 M19 12 h.3");
    public static Geometry Add { get; } = Geometry.Parse("M4 12 H20 M12 4 V20");
    public static Geometry Sliders { get; } = Geometry.Parse(
        "M3 7 H7 M12 7 H21 M3 17 H12 M17 17 H21 M7 7 a2.5 2.5 0 1 0 5 0 a2.5 2.5 0 1 0 -5 0 " +
        "M12 17 a2.5 2.5 0 1 0 5 0 a2.5 2.5 0 1 0 -5 0");
    public static Geometry Clock { get; } = Geometry.Parse(
        "M3 12 a9 9 0 1 0 18 0 a9 9 0 1 0 -18 0 M12 6.5 V12 L16 14");
    public static Geometry Backpack { get; } = Geometry.Parse(
        "M9 5 V3 H15 V5 M4 19 V11 Q4 5 10 5 H14 Q20 5 20 11 V19 Q20 21 18 21 H6 Q4 21 4 19 Z " +
        "M8 21 V15 Q8 13 10 13 H14 Q16 13 16 15 V21 M10 9 H14");
    private const string PageOutline = "M5 3 H15 L20 8 V21 H5 Z M15 3 V8 H20 ";
    public static Geometry PreviousPage { get; } = Geometry.Parse(PageOutline + "M16 14 H9 M12 11 L9 14 L12 17");
    public static Geometry NextPage { get; } = Geometry.Parse(PageOutline + "M9 14 H16 M13 11 L16 14 L13 17");
    public static Geometry Toolbox { get; } = Geometry.Parse(
        "M5.5 7.5 H18.5 A2 2 0 0 1 20.5 9.5 V18 A2 2 0 0 1 18.5 20 H5.5 A2 2 0 0 1 3.5 18 V9.5 " +
        "A2 2 0 0 1 5.5 7.5 Z M9 7.5 V5.5 A1.5 1.5 0 0 1 10.5 4 H13.5 A1.5 1.5 0 0 1 15 5.5 V7.5 " +
        "M3.5 13 H20.5 M10.5 13 V15 H13.5 V13");
    public static Geometry Display { get; } = Geometry.Parse(
        "M5 4.5 H19 A2 2 0 0 1 21 6.5 V14.5 A2 2 0 0 1 19 16.5 H5 A2 2 0 0 1 3 14.5 V6.5 " +
        "A2 2 0 0 1 5 4.5 Z M12 16.5 V20 M8 20 H16");
    public static Geometry Refresh { get; } = Geometry.Parse("M19.8 10 A8 8 0 1 0 19.5 15 M19.8 5 V10 H14.8");
    public static Geometry EditAssignment { get; } = Geometry.Parse(
        "M13 4.5 H6 A2 2 0 0 0 4 6.5 V18 A2 2 0 0 0 6 20 H17.5 A2 2 0 0 0 19.5 18 V11 " +
        "M17.2 4.2 L19.8 6.8 L11.8 14.8 L8.5 15.5 L9.2 12.2 Z");
    public static Geometry HomeworkHistory { get; } = Geometry.Parse(
        "M4 11 A8 8 0 1 1 5.8 17.3 M4 6.2 V11 H8.8 M12 7.7 V12.2 L15.4 14.1");
    public static Geometry SaveAssignment { get; } = Geometry.Parse(
        "M6.5 3.5 H14 L19 8.5 V18.5 A2 2 0 0 1 17 20.5 H6.5 A2 2 0 0 1 4.5 18.5 V5.5 " +
        "A2 2 0 0 1 6.5 3.5 Z M14 3.5 V8.5 H19 M8.5 14 L11 16.5 L15.5 12");
    public static Geometry Bolt { get; } = Geometry.Parse("M13.5 3.5 L5.5 13.5 H12 L10.5 20.5 L18.5 10.5 H12 Z");

    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<ClassroomIcon, Geometry?>(nameof(Data));
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        TextBlock.ForegroundProperty.AddOwner<ClassroomIcon>();

    static ClassroomIcon() => AffectsRender<ClassroomIcon>(DataProperty, ForegroundProperty);

    public ClassroomIcon()
    {
        Width = Height = 20;
        IsHitTestVisible = false;
    }

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        double side = Math.Min(Bounds.Width, Bounds.Height);
        if (side <= 0 || Data is not { } geometry || Foreground is not { } ink) return;

        var transform = Matrix.CreateScale(side / ViewBoxSize, side / ViewBoxSize) *
            Matrix.CreateTranslation((Bounds.Width - side) / 2, (Bounds.Height - side) / 2);
        using (context.PushTransform(transform))
            context.DrawGeometry(null, new Pen(ink, geometry == More ? 3.5 : LineWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geometry);
    }
}
