using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Styling;

namespace Banjian.Views;

internal sealed class MotionProgress(Action<double> apply) : Animatable
{
    private static readonly Easing EnterEasing = new SplineEasing { X1 = .22, Y1 = 1, X2 = .36, Y2 = 1 };
    private static readonly Easing ExitEasing = new SplineEasing { X1 = .4, Y1 = 0, X2 = 1, Y2 = 1 };
    private static readonly StyledProperty<double> ProgressProperty =
        AvaloniaProperty.Register<MotionProgress, double>(nameof(Progress));

    private CancellationTokenSource? _current;

    internal bool IsRunning => _current is not null;
    internal double Progress => GetValue(ProgressProperty);

    internal void Snap(double target)
    {
        Cancel();
        SetValue(ProgressProperty, target);
        apply(target);
    }

    internal async Task<bool> MoveAsync(double target, int milliseconds)
    {
        double from = Progress;
        SetValue(ProgressProperty, from);
        Cancel();
        if (Math.Abs(target - from) < .001)
        {
            Snap(target);
            return true;
        }

        using var action = new CancellationTokenSource();
        _current = action;
        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(Math.Max(16, milliseconds * Math.Abs(target - from))),
            Easing = target > from ? EnterEasing : ExitEasing,
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(ProgressProperty, from) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(ProgressProperty, target) } }
            }
        };
        try
        {
            await animation.RunAsync(this, cancellationToken: action.Token);
            if (_current != action) return false;
            SetValue(ProgressProperty, target);
            return true;
        }
        catch (OperationCanceledException) when (action.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            if (_current == action) _current = null;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ProgressProperty) apply(change.GetNewValue<double>());
    }

    private void Cancel()
    {
        var previous = _current;
        _current = null;
        previous?.Cancel();
    }
}
