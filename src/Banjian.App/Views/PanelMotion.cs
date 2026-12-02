using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;

namespace Banjian.Views;

internal sealed class PanelMotion(Border scrim, double travel, int enterMilliseconds, int exitMilliseconds,
    bool scrimLeads = false) : Animatable
{
    private static readonly Easing EnterEasing = new SplineEasing { X1 = .22, Y1 = 1, X2 = .36, Y2 = 1 };
    private static readonly Easing ExitEasing = new SplineEasing { X1 = .4, Y1 = 0, X2 = 1, Y2 = 1 };
    private static readonly StyledProperty<double> ProgressProperty =
        AvaloniaProperty.Register<PanelMotion, double>("Progress");

    private CancellationTokenSource? _current;
    private Control? _panel;
    private readonly TranslateTransform _offset = new();

    internal bool IsRunning => _current is not null;

    internal void UsePanel(Control panel)
    {
        _panel = panel;
        panel.RenderTransform = _offset;
        Apply(GetValue(ProgressProperty));
    }

    internal void Snap(bool open)
    {
        Cancel();
        double target = open ? 1 : 0;
        SetValue(ProgressProperty, target);
        Apply(target);
    }

    internal async Task<bool> MoveAsync(bool open)
    {
        double from = GetValue(ProgressProperty), to = open ? 1 : 0;
        SetValue(ProgressProperty, from);
        Cancel();
        if (Math.Abs(to - from) < .001)
        {
            Snap(open);
            return true;
        }

        using var action = new CancellationTokenSource();
        _current = action;
        var animation = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(Math.Max(16, (open ? enterMilliseconds : exitMilliseconds) * Math.Abs(to - from))),
            Easing = open ? EnterEasing : ExitEasing,
            FillMode = FillMode.Forward,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(ProgressProperty, from) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(ProgressProperty, to) } }
            }
        };
        try
        {
            await animation.RunAsync(this, cancellationToken: action.Token);
            if (_current != action) return false;
            SetValue(ProgressProperty, to);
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
        if (change.Property == ProgressProperty) Apply(change.GetNewValue<double>());
    }

    private void Apply(double progress)
    {
        scrim.Opacity = scrimLeads ? Math.Min(progress * 1.15, 1) : progress;
        if (_panel is not null)
            _panel.Opacity = scrimLeads ? Math.Max((progress - .10) / .90, 0) : progress;
        _offset.Y = (1 - progress) * travel;
    }

    internal static RenderTargetBitmap? CaptureFrame(Control source)
    {
        if (source.Bounds is not { Width: > 0, Height: > 0 } bounds) return null;
        // One pixel per DIP avoids Skia applying the DPI twice after nested clips.
        var pixels = new PixelSize((int)Math.Ceiling(bounds.Width), (int)Math.Ceiling(bounds.Height));
        RenderTargetBitmap? frame = null;
        try
        {
            frame = new RenderTargetBitmap(pixels, new Vector(96, 96));
            frame.Render(source);
            return frame;
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException)
        {
            frame?.Dispose();
            return null;
        }
    }

    internal static void ClearFrame(Image image)
    {
        image.IsVisible = false;
        var frame = image.Source as RenderTargetBitmap;
        image.Source = null;
        frame?.Dispose();
    }

    private void Cancel()
    {
        var previous = _current;
        _current = null;
        previous?.Cancel();
    }
}
