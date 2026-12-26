using Avalonia;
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
        DataContextChanged += (_, _) => UpdateClock();
        _clock.Tick += (_, _) => UpdateClock();
        AttachedToVisualTree += (_, _) => { UpdateClock(); _clock.Start(); };
        DetachedFromVisualTree += (_, _) => _clock.Stop();
        RecoveryDockButton.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) FitActions(); };
        SchoolEditDockButton.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) FitActions(); };
        SizeChanged += (_, _) =>
        {
            double width = Bounds.Width;
            bool small = width < 800, compact = width < 1080;
            double scale = Math.Clamp(Math.Min(width / 1280, Bounds.Height / 660), .7, 1.6);
            Sheet.Margin = new Thickness(small ? 8 : compact ? 16 : Math.Round(width * .025), 4, small ? 8 : compact ? 16 : Math.Round(width * .025), 5);
            Mast.Height = small ? 44 : Math.Max(54, 65 * scale);
            BoardBrand.IsVisible = width >= 680;
            BrandMark.IsVisible = width >= 530;
            BrandMark.Width = BrandMark.Height = 30 * scale;
            Flight.IsVisible = !compact;
            Flight.Width = 265 * scale;
            BoardBrand.FontSize = 30 * scale;
            BoardClass.FontSize = Math.Max(15, 23 * scale);
            BoardMastheadDate.FontSize = Math.Max(13, 17 * scale);
            BoardClock.FontSize = 45 * scale;
            DateContext.FontSize = Math.Max(12, 14 * scale);
            FitActions();
            MoreScroll.MaxHeight = Math.Max(115, Bounds.Height - 86);
        };
    }

    private void FitActions()
    {
        double width = Bounds.Width;
        int extras = (RecoveryDockButton.IsVisible ? 1 : 0) + (SchoolEditDockButton.IsVisible ? 1 : 0);
        bool small = width < 800 + extras * 110, compact = width < 1080 + extras * 110;
        ModeAndDate.IsVisible = NoticesDockButton.IsVisible = PreparationAction.IsVisible = !small;
        CompactDates.IsVisible = small;
        QuickRefresh.IsVisible = !compact;
        CompactRefresh.IsVisible = compact;
        PreparationSummary.IsVisible = width >= 1210 + extras * 110;
        BellIcon.IsVisible = DisplayIcon.IsVisible = ToolboxIcon.IsVisible = EntryIcon.IsVisible = !compact;
        BoardActions.Spacing = compact ? 4 : 8;
    }

    private void UpdateClock()
    {
        if (DataContext is not BoardViewModel board) return;
        string time = board.ClockText;
        if (BoardClock.Text != time) BoardClock.Text = time;
    }

    private void OpenPreparationsFromTools(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BoardViewModel { PreparationDetail: { } detail } model ||
            TopLevel.GetTopLevel(this) is not MainWindow window) return;
        window.RememberBoardOverlayOpener(ToolsDockButton);
        ToolsDockButton.Flyout?.Hide();
        model.OpenDetailCommand.Execute(detail);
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
