using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Banjian.Views;

internal sealed partial class BoardSpread : UserControl
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    public BoardSpread()
    {
        InitializeComponent();
        PagerSlot.SizeChanged += (_, _) =>
        {
            // Both utility buttons stay between the mode controls and the page/date groups.
            double tools = ToolsDockButton.Width + DisplayDockButton.Width + 2 * UtilityActions.Spacing;
            HomeworkBoard.SetPagerHost(PagerSlot.Bounds.Width >= tools + AdaptiveHomeworkBoard.PagerWidth ? PagerHost : null);
            FitSummary();
        };
        UtilityActions.SizeChanged += (_, _) => FitSummary();
        DataContextChanged += (_, _) => UpdateClock();
        BoardActions.PropertyChanged += (_, e) =>
        {
            if (e.Property == HorizontalAlignmentProperty) AlignDock();
        };
        _clock.Tick += (_, _) => UpdateClock();
        AttachedToVisualTree += (_, _) => { UpdateClock(); _clock.Start(); };
        DetachedFromVisualTree += (_, _) => _clock.Stop();
        StudyDockReturn.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) FitActions(); };
        RecoveryDockButton.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) FitActions(); };
        SizeChanged += (_, _) =>
        {
            double width = Bounds.Width;
            bool small = width < 800, compact = width < 1080;
            double scale = Math.Clamp(Math.Min(width / 1280, Bounds.Height / 660), .7, 1.6);
            Sheet.Margin = new Thickness(small ? 8 : compact ? 16 : Math.Round(width * .025), 4, small ? 8 : compact ? 16 : Math.Round(width * .025), 5);
            CompactBulletins.IsVisible = small || Bounds.Height < 420;
            WideBulletins.IsVisible = !CompactBulletins.IsVisible;
            DemoBulletins.Height = CompactBulletins.IsVisible ? 46 : 52;
            Mast.Height = small ? 44 : Math.Max(54, 65 * scale);
            BrandSeparator.IsVisible = BoardBrand.IsVisible = width >= 680;
            BrandSeparator.Height = Math.Round(25 * scale);
            BrandMark.IsVisible = width >= 530;
            BrandMark.Width = BrandMark.Height = 34 * scale;
            BoardIdentity.ColumnSpacing = BrandMark.IsVisible ? 10 : 0;
            // Balance the plane on wide boards. Without it, reserve the measured date and clock first.
            Mast.ColumnDefinitions[2].Width = compact ? GridLength.Auto : GridLength.Star;
            Mast.ColumnSpacing = compact ? 6 : 0;
            Flight.IsVisible = !compact;
            Flight.Width = 265 * scale;
            BoardBrand.FontSize = 29 * scale;
            BoardBrand.LetterSpacing = -.032 * BoardBrand.FontSize;
            BoardClass.FontSize = Math.Max(15, 23 * scale);
            BoardMastheadDate.FontSize = Math.Max(13, 17 * scale);
            BoardClock.FontSize = 49 * scale;
            BoardClock.LetterSpacing = -.02 * BoardClock.FontSize;
            DateContext.FontSize = Math.Max(12, 14 * scale);
            PreparationOriginal.FontSize = PreparationTotal.FontSize = Math.Clamp(16 * scale, 16, 22);
            FitActions();
            RecoveryScroll.MaxHeight = Math.Clamp(Bounds.Height - 122, 80, 360);
            DisplayScroll.MaxHeight = MoreScroll.MaxHeight = Math.Max(115, Bounds.Height - 86);
        };
    }

    private void FitActions()
    {
        double width = Bounds.Width;
        // Keep entry and return together. The opposite corner can still fit Recall at 420 DIP
        // unless a draft or pending receipt needs its own action.
        double freeWidth = width - (RecoveryDockButton.IsVisible ? 110 : 0);
        double available = freeWidth - (StudyDockReturn.IsVisible ? 92 : 0);
        bool small = available < 800, compact = available < 1080;
        ReadingActions.IsVisible = DateGroup.IsVisible = !small;
        PreparationBadge.MinWidth = compact ? 22 : 44;
        PreparationUnit.Text = compact ? "" : " 条";
        RecallDockButton.IsVisible = freeWidth >= (StudyDockReturn.IsVisible ? 410 : 380);
        CompactDates.IsVisible = small;
        FitSummary();
        EntryIcon.IsVisible = !compact;
        BoardActions.Spacing = ReadingActions.Spacing = compact ? 4 : 8;
    }

    private void FitSummary()
    {
        double occupied = UtilityActions.Bounds.Width;
        PreparationSummary.Margin = BoardActions.HorizontalAlignment == HorizontalAlignment.Left
            ? new Thickness(occupied + 6, 0, 6, 0) : new Thickness(6, 0, occupied + 6, 0);
    }

    private void ReturnToStudy(object? sender, RoutedEventArgs args)
    {
        // Same user-initiated close as the title bar, including the draft flush and cancellation.
        if (DataContext is BoardViewModel { IsStudyEdit: true, EntryOpen: false } &&
            TopLevel.GetTopLevel(this) is MainWindow window)
            window.Close();
    }

    private void DockOnLeft(object? sender, RoutedEventArgs args) => SelectDock(true);
    private void DockOnRight(object? sender, RoutedEventArgs args) => SelectDock(false);

    private void RecallDock(object? sender, RoutedEventArgs args)
    {
        if (DataContext is BoardViewModel model) SelectDock(!model.DockLeft);
    }

    private void SelectDock(bool left)
    {
        if (DataContext is not BoardViewModel model) return;
        model.SetDockLeft(left);
        if (model.HasBoardDisplayPreferenceNotice)
        {
            if (DisplayDockButton.Flyout is { IsOpen: false } menu)
                Dispatcher.UIThread.Post(() =>
                {
                    if (DisplayDockButton.IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not null &&
                        !menu.IsOpen && model.HasBoardDisplayPreferenceNotice) menu.ShowAt(DisplayDockButton);
                }, DispatcherPriority.Loaded);
            return;
        }
        DisplayDockButton.Flyout?.Hide();
        DisplayDockButton.Focus();
    }

    private void AlignDock()
    {
        bool left = BoardActions.HorizontalAlignment == HorizontalAlignment.Left;
        if (left == (BoardActions.Children[0] == EntryDockButton)) return;

        // Move whole groups in visual and Tab order. Dates, text and icons stay LTR.
        Grid.SetColumn(BoardActions, left ? 0 : 2);
        Grid.SetColumn(ReadingWing, left ? 2 : 0);
        PreparationSummary.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        Reverse(BoardDock);
        Reverse(BoardActions);
        Reverse(UtilityActions);
        Reverse(ReadingWing);
        Reverse(ReadingActions);
        FitSummary();

        static void Reverse(Panel panel)
        {
            for (int i = 1; i < panel.Children.Count; i++) panel.Children.Move(i, 0);
        }
    }

    private void UpdateClock()
    {
        if (DataContext is not BoardViewModel board) return;
        string time = board.ClockText;
        if (BoardClock.Text != time) BoardClock.Text = time;
    }

    private void OpenNoticesFromTools(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BoardViewModel model || TopLevel.GetTopLevel(this) is not MainWindow window) return;
        window.RememberBoardOverlayOpener(ToolsDockButton);
        ToolsDockButton.Flyout?.Hide();
        model.OpenNoticesCommand.Execute(null);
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

    private void OpenRecoveries(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not BoardViewModel { CanOpenBoardRecovery: true } model) return;
        if (model.RecoveryItems is [var only] && !model.HasUnreadableSchoolEditWorkspaces)
            OpenRecovery(model, only);
        else FlyoutBase.ShowAttachedFlyout(RecoveryDockButton);
    }

    private void ChooseRecovery(object? sender, RoutedEventArgs args)
    {
        if (DataContext is BoardViewModel model && sender is Button { DataContext: BoardViewModel.RecoveryItem item })
            OpenRecovery(model, item);
    }

    private void OpenRecovery(BoardViewModel model, BoardViewModel.RecoveryItem item)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow window) return;
        FlyoutBase.GetAttachedFlyout(RecoveryDockButton)?.Hide();
        window.RememberQuickEntryOpener(RecoveryDockButton);
        model.OpenRecovery(item);
    }
}
