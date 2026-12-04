using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Banjian.Views;

internal sealed class BoardEmptyState : Grid
{
    private static readonly FontFamily Sans = new("Source Han Sans SC, Microsoft YaHei UI, Segoe UI");

    public BoardEmptyState(string text, bool distance)
    {
        RowDefinitions = new("4*,Auto,6*");
        IsHitTestVisible = false;
        var headline = new TextBlock
        {
            Name = "BoardEmptyHeadline",
            Text = text,
            FontFamily = Sans,
            FontSize = distance ? 32 : 27,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Foreground = Brush.Parse("#EAE0CE")
        };
        var accent = new Border
        {
            Width = 28,
            Height = 2,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Brush.Parse("#99D9B46C")
        };
        var message = new StackPanel
        {
            Margin = new Thickness(24, 12),
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 640,
            Spacing = 14,
            Children = { accent, headline }
        };
        SetRow(message, 1);
        Children.Add(message);
    }
}
