using Avalonia.Controls;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;

namespace Banjian.Views;

// Shared with the offline sample. The paths use the 46 × 44 drawing area from the 04.1 board.
internal static class SubjectSketch
{
    internal static Control Create(string name, double size)
    {
        var canvas = new Canvas { Width = 46, Height = 44 };
        var (ink, path) = name switch
        {
            "数学" => (Brush.Parse("#F4C37D"), "M6 35L16 8 41 32 6 35Z M14 16l7 2-2 5-7-2 M16 8l12 26M29 8l3-5m1 10 6-3 M11 32l3-7m0 7 3-6m0 6 2-4"),
            "语文" => (Brush.Parse("#EFB195"), "M8 7q12 1 16 6 6-6 16-6l2 25q-13 0-17 5-9-5-19-4L4 13M8 7l1 22q10 0 16 8l-1-24M40 7l-2 22q-9 1-13 8 M13 14l6 2m-6 4 6 2m10-5 5-2m-5 8 5-2"),
            "化学" => (Brush.Parse("#D1B6DF"), "M14 6l14-1m-11 2 1 11-10 17q-2 4 6 4l22-2q5-1 0-7L25 17l-1-10 M14 25q4-3 9-1t8-1 M15 34l4-6m1 6 4-6m1 6 2-3"),
            "英语" => (Brush.Parse("#A9CDDC"), "M9 30Q3 26 4 18C7 2 38 0 42 16c3 13-13 17-22 16L8 39l2-9Z M12 24l6-13 5 13m-9-4 7-1m12-2v7m-.2-4c0-6-8-3-7 2 1 4 7 0 7-3"),
            "生物" => (Brush.Parse("#B7D7A1"), "M9 40Q19 19 33 12 M12 34C1 10 24 14 39 4q5 37-27 30ZM17 27l1-9m5 2 1-6m-7 13 12-2m-4-7 8-1"),
            "历史" => (Brush.Parse("#E4BC91"), "M9 5h28M9 39h28M13 5c0 12 8 13 9 17-1 4-9 6-9 17m20-34c0 12-7 13-9 17 1 4 9 6 9 17M16 13h14M17 35l6-6 6 6"),
            "地理" => (Brush.Parse("#A0CFD2"), "M5 22a18 18 0 1 0 36 0a18 18 0 1 0 -36 0 M5 22h36M9 12q14 6 28 0M9 32q14-6 28 0M23 4q-18 18 0 36 18-18 0-36Z"),
            "政治" => (Brush.Parse("#EFB195"), "M23 5v32M13 39h20M5 13l35-4m-30 4L4 27h13L10 13M35 10l-7 14h14L35 10M4 27q6 9 13 0m11-3q7 10 14 0"),
            "物理" => (Brush.Parse("#A0CFD2"), ""),
            _ => (Brush.Parse("#C8D2B9"), "M7 7q8-1 16 4 8-5 16-4v29q-9-1-16 3-7-4-16-3ZM23 11v28M12 16l6 1m-6 5 6 1m11-6 5-1m-5 7 5-1")
        };
        if (path.Length > 0)
            canvas.Children.Add(new Path { Data = Geometry.Parse(path), Stroke = ink, StrokeThickness = 2.2 });
        else foreach (int angle in new[] { -32, 32, 87 })
        {
            var orbit = new Avalonia.Controls.Shapes.Ellipse
            {
                Stroke = ink, StrokeThickness = 2.2, Width = 40, Height = 15, RenderTransform = new RotateTransform(angle)
            };
            Canvas.SetLeft(orbit, 3);
            Canvas.SetTop(orbit, 14.5);
            canvas.Children.Add(orbit);
        }
        if (name == "物理")
        {
            var nucleus = new Avalonia.Controls.Shapes.Ellipse { Fill = ink, Width = 5, Height = 5 };
            Canvas.SetLeft(nucleus, 20.5);
            Canvas.SetTop(nucleus, 19.5);
            canvas.Children.Add(nucleus);
        }
        return new Viewbox { Width = size * 1.1, Height = size * 1.1, Child = canvas };
    }
}
