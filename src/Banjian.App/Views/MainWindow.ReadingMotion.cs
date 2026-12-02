using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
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
    private bool _readingExitIsNotice;

    internal bool IsReadingOverlayAnimating => _readingMotionWaitingForLayout || _readingMotion.IsRunning;

    private Control? ReadingPanel(BoardOverlay overlay) => overlay switch
    {
        BoardOverlay.Detail => DetailOverlay,
        BoardOverlay.Notices or BoardOverlay.Connection => NoticePanel.MotionPanel,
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
        bool notice = open && !detail;
        bool reversing = open && ReadingExit.Source is not null && _readingExitIsNotice == notice;
        if (panel is not null)
        {
            if (!reversing) _readingMotion.Snap(false);
            PanelMotion.ClearFrame(ReadingExit);
            ReadingScrim.Background = detail ? DetailDim : NoticeDim;
            ReadingScrim.IsVisible = true;
            _readingMotion.UsePanel(panel);
        }
        else
        {
            _readingMotion.UsePanel(ReadingExit);
        }

        ReadingScrim.IsHitTestVisible = open;
        DetailOverlay.IsEnabled = detail;
        DetailOverlay.IsVisible = detail;
        NoticePanel.IsEnabled = notice;
        NoticePanel.IsVisible = notice;

        if (!OverlayAnimationPreference() || (!open && ReadingExit.Source is null))
        {
            SettleReadingMotion(open);
        }
        else if (open && !reversing)
        {
            _readingMotionWaitingForLayout = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (version != _readingMotionVersion || !_readingMotionWaitingForLayout) return;
                _readingMotionWaitingForLayout = false;
                _ = PlayReadingMotionAsync(true);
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
        PanelMotion.ClearFrame(ReadingExit);
    }

    private void CaptureReadingExit()
    {
        if (!OverlayAnimationPreference() || _inputPane?.State == InputPaneState.Open ||
            _boardOverlay is not (BoardOverlay.Detail or BoardOverlay.Notices) ||
            ReadingPanel(_boardOverlay) is not { IsEffectivelyVisible: true } panel ||
            panel.GetVisualParent() is not { } parent ||
            parent.TranslatePoint(panel.Bounds.Position, OverlayHost) is not { } position)
            return;

        bool detail = _boardOverlay == BoardOverlay.Detail;
        var source = detail ? DetailFrame : NoticePanel.Frame;
        if (PanelMotion.CaptureFrame(source) is not { } frame) return;

        _readingExitScope = Model.ReadingScope;
        _readingExitIsNotice = !detail;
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
            (_readingExitIsNotice && property is nameof(BoardViewModel.Notices) or nameof(BoardViewModel.SelectedNotice)))
            SettleReadingMotion(_boardOverlay != BoardOverlay.None);
    }
}
