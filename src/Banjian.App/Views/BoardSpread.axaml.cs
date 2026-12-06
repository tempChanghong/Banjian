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

    private void OpenSchoolConnectionFromTools(object? sender, RoutedEventArgs args) =>
        OpenSchoolConnection(ToolsDockButton, hideToolsFlyout: true);

    private void OpenSchoolConnectionFromBoard(object? sender, RoutedEventArgs args)
    {
        if (sender is Button opener) OpenSchoolConnection(opener, hideToolsFlyout: false);
    }

    private void OpenSchoolConnection(Button opener, bool hideToolsFlyout)
    {
        if (DataContext is not BoardViewModel model || !model.CanOpenBoardSchoolConnection ||
            TopLevel.GetTopLevel(this) is not MainWindow window) return;
        window.RememberBoardOverlayOpener(opener);
        if (hideToolsFlyout) ToolsDockButton.Flyout?.Hide();
        model.OpenBoardSchoolConnectionCommand.Execute(null);
    }

    private void CloseToolsAfterCommand(object? sender, RoutedEventArgs args) =>
        (ToolsDockButton.Flyout as DockFlyout)?.HideAfterCommand();

    private void CloseDisplayAfterCommand(object? sender, RoutedEventArgs args) =>
        (DisplayDockButton.Flyout as DockFlyout)?.HideAfterCommand();

    private void OpenSchoolEditEntries(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BoardViewModel { CanOpenSchoolEditEntries: true } model) return;
        if (model.SchoolEditEntries is [var only] && !model.HasUnreadableSchoolEditWorkspaces) OpenSchoolEditEntry(model, only);
        else FlyoutBase.ShowAttachedFlyout(SchoolEditDockButton);
    }

    private void ChooseSchoolEditEntry(object? sender, RoutedEventArgs args)
    {
        if (DataContext is BoardViewModel model && sender is Button { DataContext: BoardViewModel.SchoolEditEntry item })
            OpenSchoolEditEntry(model, item);
    }

    private void OpenSchoolEditEntry(BoardViewModel model, BoardViewModel.SchoolEditEntry item)
    {
        if (!model.OpenSchoolEditEntryCommand.CanExecute(item) || TopLevel.GetTopLevel(this) is not MainWindow window) return;
        FlyoutBase.GetAttachedFlyout(SchoolEditDockButton)?.Hide();
        model.OpenSchoolEditEntryCommand.Execute(item);
        if (model.EntryOpen) window.RememberQuickEntryOpener(SchoolEditDockButton);
    }
}
