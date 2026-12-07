using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Banjian.Views;

// Only the presenter moves. The panel and button keep their native input bounds.
internal sealed class ClassroomActionPresenter : ContentPresenter
{
    private const int PressMilliseconds = 80;
    private const double PressStartedThreshold = .05;
    private const double PressDepth = .02;
    private Button? _button;
    private MotionProgress? _motion;
    private ScaleTransform? _scale;

    // Preserve the Fluent and classroom styles targeting ContentPresenter#PART_ContentPresenter.
    protected override Type StyleKeyOverride => typeof(ContentPresenter);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _button = TemplatedParent as Button;
        if (_button is not null) _button.PropertyChanged += OnButtonChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_button is not null) _button.PropertyChanged -= OnButtonChanged;
        _button = null;
        _motion?.Snap(0);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnButtonChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (sender is not Button button ||
            (e.Property != Button.IsPressedProperty && e.Property != InputElement.IsEffectivelyEnabledProperty))
            return;

        if (!button.IsEffectivelyEnabled || !IsEffectivelyVisible || !AllowsAnimation())
        {
            _motion?.Snap(0);
            return;
        }

        if (!button.IsPressed)
        {
            if (_motion is null) return;
            if (_motion.Progress <= PressStartedThreshold)
            {
                // A scroll gesture can cancel the press before the scale animation becomes visible.
                // Snap instead of queueing a pointless return animation for every button it crosses.
                _motion.Snap(0);
                return;
            }
        }
        _motion ??= new MotionProgress(Apply);
        _ = _motion.MoveAsync(button.IsPressed ? 1 : 0, PressMilliseconds);
    }

    private bool AllowsAnimation()
    {
        var root = TopLevel.GetTopLevel(this);
        // Native flyouts have their own top-level, but keep their owner's preference.
        while (root is PopupRoot popup)
            root = popup.ParentTopLevel;
        return root is MainWindow window ? window.AnimationPreference() : MainWindow.SystemAllowsClientAnimations();
    }

    private void Apply(double progress)
    {
        if (_scale is null)
        {
            _scale = new ScaleTransform();
            RenderTransform = _scale;
        }
        _scale.ScaleX = _scale.ScaleY = 1 - PressDepth * progress;
    }
}
