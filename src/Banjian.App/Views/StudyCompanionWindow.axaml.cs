using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Banjian.Views;

internal sealed partial class StudyCompanionWindow : Window
{
    private readonly StudyCompanionSession? _session;

    public StudyCompanionWindow() => InitializeComponent();

    internal StudyCompanionWindow(StudyCompanionSession session) : this()
    {
        _session = session;
        var board = new BoardViewModel(session.Board);
        DataContext = board;
        board.PropertyChanged += FocusReadingAction;
        Opened += (_, _) =>
        {
            ReturnToStudy.Focus();
            _ = CloseWhenParentWithdrawsAsync(session);
        };
        Closed += (_, _) => board.PropertyChanged -= FocusReadingAction;
    }

    internal bool TryPlace()
    {
        if (_session is not { } session) return false;
        var bounds = session.Board.Placement;
        var origin = new PixelPoint(bounds.X, bounds.Y);
        if (Screens.ScreenFromPoint(origin) is not { } screen ||
            !screen.Bounds.Contains(bounds) || screen.Scaling is <= 0 or > 8) return false;

        double width = bounds.Width / screen.Scaling;
        double height = bounds.Height / screen.Scaling;
        if (width < 420 || height < 280) return false;

        Position = origin;
        Width = width;
        Height = height;
        return true;
    }

    private async Task CloseWhenParentWithdrawsAsync(StudyCompanionSession session)
    {
        await session.WaitForParentExitAsync().ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible) Close();
        });
    }

    private void FocusReadingAction(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(BoardViewModel.HasDetail) or nameof(BoardViewModel.NoticeCenterOpen)))
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || DataContext is not BoardViewModel board) return;
            if (board.HasDetail) ReturnFromDetail.Focus();
            else if (board.NoticeCenterOpen) ReturnFromNotice.Focus();
            else (board.BoardPrimaryTabActive ? OnePage : Distance).Focus();
        }, DispatcherPriority.Loaded);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        e.Handled = true;
        if (DataContext is not BoardViewModel board || !board.Back()) Close();
    }

    private void ReturnToStudyClicked(object? sender, RoutedEventArgs e) => Close();
}
