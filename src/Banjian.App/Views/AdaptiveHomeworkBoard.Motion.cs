using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Banjian.Views;

internal sealed partial class AdaptiveHomeworkBoard
{
    private enum BoardNavigation { None, Previous, Next, Mode }

    private const double IncomingOpacity = .84;
    private readonly Grid _motionPlane = new();
    private readonly TranslateTransform _motionOffset = new();
    private readonly Border _readingMark = new()
    {
        Width = 3, Height = 22, CornerRadius = new(1.5), Background = Gold, Opacity = 0,
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false
    };
    private bool _explicitReading;
    private bool _showReadingMark;
    private readonly MotionProgress _boardMotion;
    private TopLevel? _motionWindow;
    private Vector _incomingOffset;
    private bool _animateModeOnRefresh;
    private bool _motionWaitingForLayout;
    private int _motionVersion;
    private int _renderedPage;
    private long? _lastPageTurn;
    private bool _renderedPrimaryMode;

    internal bool IsBoardAnimating => _motionWaitingForLayout || _boardMotion.IsRunning;

    private void OnBoardScalingChanged(object? sender, EventArgs e) => QueueRefresh();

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
            Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds < ClassroomMotion.Page);
        _lastPageTurn = now;
        _readingCardId = null;
        _explicitReading = false;
        _page += delta;
        var navigation = delta > 0 ? BoardNavigation.Next : BoardNavigation.Previous;
        Refresh(rapid ? BoardNavigation.None : navigation);
    }

    private (string Id, Vector Position)? ReadingPosition(string? id)
    {
        if (id is null || _lastReplayPages is not { } pages || _page >= pages.Count) return null;
        foreach (var slot in pages[_page].Cards)
        {
            if (slot.Button is HomeworkCardButton button && button.Spec.Card.RecordId == id)
                return (id, new Vector(slot.Bounds.X + 2,
                    slot.Bounds.Y + slot.TopInset + button.Spec.Density.Vertical + 2));
        }
        return null;
    }

    private void StartBoardMotion(BoardNavigation navigation, (string Id, Vector Position)? origin)
    {
        if (!IsEffectivelyVisible || !IsEffectivelyEnabled || !ClassroomMotion.Allows(_motionWindow)) return;

        _showReadingMark = false;
        if (origin is { } from && ReadingPosition(from.Id) is { } to &&
            (to.Position - from.Position).Length > 2)
        {
            _readingMark.RenderTransform = new TranslateTransform(to.Position.X, to.Position.Y);
            _showReadingMark = true;
        }
        _incomingOffset = navigation switch
        {
            BoardNavigation.Previous => new(-10, 0),
            BoardNavigation.Next => new(10, 0),
            _ => new(0, 8)
        };
        _boardMotion.Snap(0);
        _motionWaitingForLayout = true;
        int version = ++_motionVersion;
        // Arrange the incoming cards before starting the clock.
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _motionVersion) return;
            if (!IsEffectivelyVisible || !IsEffectivelyEnabled || !ClassroomMotion.Allows(_motionWindow))
            {
                SettleBoardMotion();
                return;
            }
            _motionWaitingForLayout = false;
            _ = _boardMotion.MoveAsync(1, navigation == BoardNavigation.Mode ? ClassroomMotion.Mode : ClassroomMotion.Page);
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
        _readingMark.Opacity = _showReadingMark ? Math.Min(1, remaining * 8) : 0;
        _pageStatus.Foreground = _incomingOffset.X != 0 && progress < .98 ? Gold : Ink;
    }
}
