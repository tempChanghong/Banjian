using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard
{
    private enum BoardNavigation { None, Previous, Next, Mode }

    private const double IncomingOpacity = .84;
    private const int PageMotionMilliseconds = 170;
    private readonly Grid _motionPlane = new();
    private readonly TranslateTransform _motionOffset = new();
    private readonly MotionProgress _boardMotion;
    private MainWindow? _motionWindow;
    private Vector _incomingOffset;
    private bool _animateModeOnRefresh;
    private bool _motionWaitingForLayout;
    private int _motionVersion;
    private int _renderedPage;
    private long? _lastPageTurn;
    private bool _renderedPrimaryMode;

    internal bool IsBoardAnimating => _motionWaitingForLayout || _boardMotion.IsRunning;

    private void OnBoardScalingChanged(object? sender, EventArgs e) => SettleBoardMotion();

    private void QueueModeMotion()
    {
        // The mode's property notifications queue the reflow before this user intent arrives.
        QueueRefresh();
        _animateModeOnRefresh = true;
    }

    private void MovePage(int delta)
    {
        long now = Stopwatch.GetTimestamp();
        // Keep a fast sequence still even after the second turn has canceled its predecessor.
        bool rapid = IsBoardAnimating || (_lastPageTurn is { } previous &&
            Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds < PageMotionMilliseconds);
        _lastPageTurn = now;
        _readingCardId = null;
        _page += delta;
        var navigation = delta > 0 ? BoardNavigation.Next : BoardNavigation.Previous;
        Refresh(rapid ? BoardNavigation.None : navigation);
    }

    private void StartBoardMotion(BoardNavigation navigation)
    {
        if (!IsEffectivelyVisible || !IsEffectivelyEnabled || _motionWindow?.AnimationPreference() != true) return;

        _incomingOffset = navigation switch
        {
            BoardNavigation.Previous => new(-20, 0),
            BoardNavigation.Next => new(20, 0),
            _ => new(0, 8)
        };
        _boardMotion.Snap(0);
        _motionWaitingForLayout = true;
        int version = ++_motionVersion;
        // Arrange the incoming cards before starting the clock.
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _motionVersion) return;
            if (!IsEffectivelyVisible || !IsEffectivelyEnabled)
            {
                SettleBoardMotion();
                return;
            }
            _motionWaitingForLayout = false;
            _ = _boardMotion.MoveAsync(1, navigation == BoardNavigation.Mode ? 190 : PageMotionMilliseconds);
        }, DispatcherPriority.Loaded);
    }

    private void SettleBoardMotion()
    {
        _animateModeOnRefresh = false;
        if (!IsBoardAnimating) return;
        _motionWaitingForLayout = false;
        _motionVersion++;
        _boardMotion.Snap(1);
    }

    private void ApplyBoardMotion(double progress)
    {
        double remaining = 1 - progress;
        _motionOffset.X = _incomingOffset.X * remaining;
        _motionOffset.Y = _incomingOffset.Y * remaining;
        _motionPlane.Opacity = 1 - (1 - IncomingOpacity) * remaining;
    }
}
