using Avalonia.Controls;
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
            BoardClass.FontSize = Math.Max(15, 22 * scale);
            BoardMastheadDate.FontSize = Math.Max(14, 19 * scale);
            BoardClock.FontSize = 41 * scale;
        };
    }

    private void UpdateClock()
    {
        string time = DateTime.Now.ToString("HH:mm");
        if (BoardClock.Text != time) BoardClock.Text = time;
    }

    private void OpenSchoolConnectionFromTools(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BoardViewModel model || TopLevel.GetTopLevel(this) is not MainWindow window) return;
        window.RememberBoardOverlayOpener(ToolsDockButton);
        ToolsDockButton.Flyout?.Hide();
        model.OpenBoardSchoolConnectionCommand.Execute(null);
    }

    private void CloseToolsAfterCommand(object? sender, RoutedEventArgs args) =>
        (ToolsDockButton.Flyout as DockFlyout)?.HideAfterCommand();

    private void CloseDisplayAfterCommand(object? sender, RoutedEventArgs args) =>
        (DisplayDockButton.Flyout as DockFlyout)?.HideAfterCommand();
}
