using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Banjian.Core;

namespace Banjian.Views;

internal sealed partial class LiveHomeworkComposer
{
    private sealed record BodyReveal(BoardViewModel Model,
        (SchoolEntryScope Scope, string SubjectId, string TargetId) Selection, double StartY, double TargetY);

    private readonly MotionProgress _bodyRevealMotion;
    private BodyReveal? _activeBodyReveal;
    private long _bodyRevealRequest;
    private bool _writingBodyOffset;

    internal bool IsBodyRevealAnimating => _activeBodyReveal is not null;

    private void InitializeBodyReveal()
    {
        FormScroll.AddHandler(PointerPressedEvent, (_, _) => CancelBodyReveal(), RoutingStrategies.Tunnel);
        FormScroll.AddHandler(PointerWheelChangedEvent, (_, _) => CancelBodyReveal(), RoutingStrategies.Tunnel);
        FormScroll.AddHandler(ScrollGestureEvent, (_, _) => CancelBodyReveal(), RoutingStrategies.Bubble, handledEventsToo: true);
        FormScroll.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key is Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Up or Key.Down or Key.Tab)
                CancelBodyReveal();
        }, RoutingStrategies.Tunnel);
        LiveAssignmentEditor.GotFocus += (_, _) => CancelBodyReveal();
        DetachedFromVisualTree += (_, _) => CancelBodyReveal();
        FormScroll.PropertyChanged += (_, args) =>
        {
            // Layout and native scrolling can change the offset without a new routed input event.
            if (IsBodyRevealAnimating &&
                ((args.Property == ScrollViewer.OffsetProperty && !_writingBodyOffset) ||
                 args.Property == ScrollViewer.ViewportProperty || args.Property == ScrollViewer.ExtentProperty))
                CancelBodyReveal();
        };
    }

    internal void CancelBodyReveal()
    {
        _bodyRevealRequest++;
        if (_activeBodyReveal is null) return;
        _activeBodyReveal = null;
        _bodyRevealMotion.Snap(0);
    }

    internal void QueueBodyReveal() => QueueBodyReveal(animate: true);

    private void QueueBodyReveal(bool animate)
    {
        CancelBodyReveal();
        long request = _bodyRevealRequest;
        if (DataContext is not BoardViewModel model || model.EditableLiveSelection is not { } selection) return;

        Dispatcher.UIThread.Post(() =>
        {
            // Work with the viewport after the destination row has been arranged.
            if (request != _bodyRevealRequest || !IsCurrentBodyDestination(model, selection) ||
                FormScroll.Viewport.Height <= 0 || BodyHeading.TranslatePoint(default, FormScroll) is not { } heading)
                return;

            double twoLines = LiveAssignmentEditor.BorderThickness.Top + LiveAssignmentEditor.Padding.Top +
                2 * LiveAssignmentEditor.LineHeight;
            var previewEnd = LiveAssignmentEditor.TranslatePoint(
                new Point(0, Math.Min(twoLines, LiveAssignmentEditor.Bounds.Height)), FormScroll);
            if (previewEnd is not { } end || end.Y <= FormScroll.Viewport.Height) return;

            // When the keyboard leaves little room, keep the text reachable before the heading.
            double limit = model.LiveComposerCompact && LiveAssignmentEditor.TranslatePoint(default, FormScroll) is { } editor
                ? editor.Y
                : heading.Y;
            // On selection the first recovery offer must not scroll past the top of the form.
            if (model.ShowTemporaryItems && WritingFields.TranslatePoint(default, FormScroll) is { } offers)
                limit = Math.Min(limit, offers.Y);
            double delta = Math.Min(end.Y - FormScroll.Viewport.Height, limit);
            double start = FormScroll.Offset.Y;
            double target = Math.Min(start + delta, Math.Max(0, FormScroll.Extent.Height - FormScroll.Viewport.Height));
            double distance = target - start;
            if (distance <= 0) return;

            if (!animate || distance < 2 || !ClassroomMotion.Allows(this))
            {
                WriteBodyOffset(target);
                return;
            }

            var reveal = new BodyReveal(model, selection, start, target);
            _bodyRevealMotion.Snap(0);
            _activeBodyReveal = reveal;
            int milliseconds = ClassroomMotion.RevealDuration(distance);
            _ = PlayBodyRevealAsync(reveal, milliseconds);
        }, DispatcherPriority.Loaded);
    }

    private bool IsCurrentBodyDestination(BoardViewModel model,
        (SchoolEntryScope Scope, string SubjectId, string TargetId) selection) =>
        IsEffectivelyVisible && IsEffectivelyEnabled && DataContext == model && model.EditableLiveSelection == selection;

    private async Task PlayBodyRevealAsync(BodyReveal reveal, int milliseconds)
    {
        await _bodyRevealMotion.MoveAsync(1, milliseconds);
        if (ReferenceEquals(_activeBodyReveal, reveal))
            _activeBodyReveal = null;
    }

    private void ApplyBodyReveal(double progress)
    {
        if (_activeBodyReveal is { } reveal && IsCurrentBodyDestination(reveal.Model, reveal.Selection))
            WriteBodyOffset(reveal.StartY + (reveal.TargetY - reveal.StartY) * progress);
    }

    private void WriteBodyOffset(double y)
    {
        _writingBodyOffset = true;
        try
        {
            FormScroll.SetCurrentValue(ScrollViewer.OffsetProperty, new Vector(FormScroll.Offset.X, y));
        }
        finally
        {
            _writingBodyOffset = false;
        }
    }
}
