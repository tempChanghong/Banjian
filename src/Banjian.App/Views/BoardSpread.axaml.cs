using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Banjian.Views;

internal sealed partial class BoardSpread : UserControl
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    public BoardSpread()
    {
        InitializeComponent();
        _clock.Tick += (_, _) => UpdateClock();
        AttachedToVisualTree += (_, _) => { UpdateClock(); _clock.Start(); };
        DetachedFromVisualTree += (_, _) => _clock.Stop();
        SizeChanged += (_, _) =>
        {
            double scale = Math.Clamp(Bounds.Width / 1280, .65, 1);
            BoardBrand.FontSize = 30.5 * scale;
            BoardClass.FontSize = 22 * scale;
            BoardMastheadDate.FontSize = 19 * scale;
            BoardClock.FontSize = 41 * scale;
        };
    }

    private void UpdateClock()
    {
        string time = DateTime.Now.ToString("HH:mm");
        if (BoardClock.Text != time) BoardClock.Text = time;
    }

    private void CloseDockFlyouts(object? sender, RoutedEventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        (ToolsDockButton.Flyout as PopupFlyoutBase)?.Hide();
        (DisplayDockButton.Flyout as PopupFlyoutBase)?.Hide();
    });
}
