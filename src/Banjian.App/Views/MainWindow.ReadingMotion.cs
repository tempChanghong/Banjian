using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Banjian.Views;

internal sealed partial class MainWindow
{
    private static readonly IBrush DetailDim = Brush.Parse("#CC12100D");
    private static readonly IBrush NoticeDim = Brush.Parse("#89110E0B");
    private readonly PanelMotion _readingMotion;
    private int _readingMotionVersion;
    private bool _readingMotionWaitingForLayout;
    private BoardReadingScope _readingExitScope;
    private BoardOverlay _readingExitKind;

    internal bool IsReadingOverlayAnimating => _readingMotionWaitingForLayout || _readingMotion.IsRunning;

    private Control? ReadingPanel(BoardOverlay overlay) => overlay switch
    {
        BoardOverlay.Detail => DetailOverlay,
        BoardOverlay.History => HistoryPanel,
        BoardOverlay.Notices or BoardOverlay.Connection or BoardOverlay.DisconnectConfirmation => NoticePanel.MotionPanel,
        _ => null
    };

    private void UpdateReadingMotion(BoardOverlay previous, BoardOverlay next)
    {
        var panel = ReadingPanel(next);
        if (ReferenceEquals(ReadingPanel(previous), panel)) return;

        int version = ++_readingMotionVersion;
        _readingMotionWaitingForLayout = false;
        bool open = panel is not null;
        bool detail = next == BoardOverlay.Detail;
        bool history = next == BoardOverlay.History;
        bool notice = open && !detail && !history;
        bool reversing = open && ReadingExit.Source is not null && _readingExitKind == next;
        if (panel is not null)
        {
            if (!reversing) _readingMotion.Snap(false);
            PanelMotion.ClearFrame(ReadingExit);
            ReadingScrim.Background = notice ? NoticeDim : DetailDim;
            ReadingScrim.IsVisible = true;
            _readingMotion.UsePanel(panel);
        }
        else
        {
            _readingMotion.UsePanel(ReadingExit);
        }

        // Keep the closing image from accepting clicks on the board underneath.
        ReadingScrim.IsHitTestVisible = open || ReadingExit.Source is not null;
        DetailOverlay.IsEnabled = detail;
        DetailOverlay.IsVisible = detail;
        HistoryPanel.IsEnabled = history;
        HistoryPanel.IsVisible = history;
        NoticePanel.IsEnabled = notice;
        NoticePanel.IsVisible = notice;

        if (!CanAnimate || (!open && ReadingExit.Source is null) || (open && ReadingPanel(previous) is not null))
        {
            SettleReadingMotion(open);
        }
        else if (open && !reversing)
        {
            _readingMotion.BeginEntrance();
            _readingMotionWaitingForLayout = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (version != _readingMotionVersion || !_readingMotionWaitingForLayout) return;
                _readingMotionWaitingForLayout = false;
                if (CanAnimate) _ = PlayReadingMotionAsync(true);
                else SettleReadingMotion(true);
            }, DispatcherPriority.Loaded);
        }
        else
        {
            _ = PlayReadingMotionAsync(open);
        }
    }

    private async Task PlayReadingMotionAsync(bool open)
    {
        if (await _readingMotion.MoveAsync(open) && !open)
            HideReadingVisuals();
    }

    private void SettleReadingMotion(bool open)
    {
        _readingMotionWaitingForLayout = false;
        _readingMotion.Snap(open);
        if (!open) HideReadingVisuals();
    }

    private void HideReadingVisuals()
    {
        ReadingScrim.IsVisible = false;
        ReadingScrim.IsHitTestVisible = false;
        PanelMotion.ClearFrame(ReadingExit);
    }

    private void CaptureReadingExit()
    {
        if (!CanAnimate ||
            _boardOverlay is not (BoardOverlay.Detail or BoardOverlay.History or BoardOverlay.Notices) ||
            ReadingPanel(_boardOverlay) is not { IsEffectivelyVisible: true } panel ||
            panel.GetVisualParent() is not { } parent ||
            parent.TranslatePoint(panel.Bounds.Position, OverlayHost) is not { } position)
            return;

        var source = _boardOverlay switch
        {
            BoardOverlay.Detail => (Control)DetailFrame,
            BoardOverlay.History => HistoryPanel,
            _ => NoticePanel.Frame
        };
        if (PanelMotion.CaptureFrame(source) is not { } frame) return;

        _readingExitScope = Model.ReadingScope;
        _readingExitKind = _boardOverlay;
        ReadingExit.Margin = new Thickness(position.X, position.Y, 0, 0);
        ReadingExit.Width = source.Bounds.Width;
        ReadingExit.Height = source.Bounds.Height;
        ReadingExit.Source = frame;
        ReadingExit.IsVisible = true;
    }

    private void DiscardOutdatedReadingExit(string? property)
    {
        if (ReadingExit.Source is null) return;
        if (Model.EntryOpen || _readingExitScope != Model.ReadingScope ||
            (_readingExitKind is BoardOverlay.Detail or BoardOverlay.History && property == nameof(BoardViewModel.AllCards)) ||
            (_readingExitKind == BoardOverlay.Notices && property is nameof(BoardViewModel.Notices) or nameof(BoardViewModel.SelectedNotice)))
            SettleReadingMotion(_boardOverlay != BoardOverlay.None);
    }
}
