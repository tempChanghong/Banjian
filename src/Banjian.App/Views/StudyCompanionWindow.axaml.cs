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
    private string? _assignmentId;
    private string? _noticeId;

    public StudyCompanionWindow() => InitializeComponent();

    internal StudyCompanionWindow(StudyCompanionSession session) : this()
    {
        _session = session;
        var board = new BoardViewModel(session.Board);
        DataContext = board;
        board.PropertyChanged += OnReadingChanged;
        Opened += (_, _) =>
        {
            ReturnToStudy.Focus();
            _ = CloseWhenParentWithdrawsAsync(session);
        };
        Closed += (_, _) => board.PropertyChanged -= OnReadingChanged;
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

    private void OnReadingChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not BoardViewModel board) return;
        switch (args.PropertyName)
        {
            case nameof(BoardViewModel.Detail):
                ResetReader(AssignmentReader, ref _assignmentId, board.Detail?.SubjectId);
                return;
            case nameof(BoardViewModel.SelectedNotice):
                ResetReader(NoticeReader, ref _noticeId, board.SelectedNotice?.Id);
                return;
            case nameof(BoardViewModel.HasDetail):
            case nameof(BoardViewModel.NoticeCenterOpen):
                break;
            default:
                return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || !ReferenceEquals(DataContext, board)) return;
            if (board.HasDetail) ReturnFromDetail.Focus();
            else if (board.NoticeCenterOpen) ReturnFromNotice.Focus();
            else (board.BoardPrimaryTabActive ? OnePage : Distance).Focus();
        }, DispatcherPriority.Loaded);
    }

    private static void ResetReader(ScrollViewer reader, ref string? previousId, string? id)
    {
        if (previousId == id) return;
        previousId = id;
        if (id is not null) reader.ScrollToHome();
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
