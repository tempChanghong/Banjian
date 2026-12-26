using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Banjian.Views;

internal sealed partial class StudyCompanionWindow : Window
{
    private readonly StudyCompanionSession? _session;
    private readonly ReadingPositions _assignments = new();
    private readonly ReadingPositions _notices = new();
    private Button? _opener;
    private ScrollViewer? _activeReader;
    private int _focusVersion;

    public StudyCompanionWindow() => InitializeComponent();

    internal StudyCompanionWindow(StudyCompanionSession session) : this()
    {
        _session = session;
        var board = new BoardViewModel(session.Board);
        DataContext = board;
        BoardPanel.AddHandler(Button.ClickEvent, (_, args) =>
        {
            if (args.Source is Button button) _opener = button;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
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
        // The host may have already hidden the native window before closing the pipe.
        Dispatcher.UIThread.Post(Close);
    }

    private void OnReadingChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is not BoardViewModel board) return;
        if (args.PropertyName is not (nameof(BoardViewModel.Detail) or nameof(BoardViewModel.SelectedNotice)
            or nameof(BoardViewModel.HasDetail) or nameof(BoardViewModel.NoticeCenterOpen))) return;
        _assignments.Switch(AssignmentReader, board.Detail?.RecordId);
        _notices.Switch(NoticeReader, board.NoticeCenterOpen ? board.SelectedNotice?.Id : null);

        var reader = board.HasDetail ? AssignmentReader : board.NoticeCenterOpen ? NoticeReader : null;
        if (_activeReader == reader) return;
        _activeReader = reader;
        int version = ++_focusVersion;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _focusVersion || !IsVisible || !ReferenceEquals(DataContext, board)) return;
            if (reader is not null)
            {
                reader.Focus(NavigationMethod.Tab);
                return;
            }

            var opener = _opener;
            _opener = null;
            if (opener?.Focus(NavigationMethod.Tab) == true) return;
            // A layout change can recreate the buttons for this immutable snapshot.
            var buttons = BoardPanel.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible);
            if (opener?.Command is { } command && buttons.FirstOrDefault(b =>
                    b.Command == command && Equals(b.CommandParameter, opener.CommandParameter))?.Focus(NavigationMethod.Tab) == true) return;
            (board.BoardPrimaryTabActive ? OnePage : Distance).Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (e.Key != Key.Escape)
        {
            if (_activeReader is not { IsFocused: true } reader || e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Home: reader.ScrollToHome(); break;
                case Key.End: reader.ScrollToEnd(); break;
                case Key.Up: reader.LineUp(); break;
                case Key.Down: reader.LineDown(); break;
                case Key.PageUp: reader.PageUp(); break;
                case Key.PageDown: reader.PageDown(); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
        e.Handled = true;
        if (DataContext is not BoardViewModel board || !board.Back()) Close();
    }

    private void ReturnToStudyClicked(object? sender, RoutedEventArgs e) => Close();
}
