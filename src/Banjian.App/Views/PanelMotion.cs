using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Banjian.Views;

internal sealed class PanelMotion
{
    private readonly Border _scrim;
    private readonly double _travel;
    private readonly int _enterMilliseconds;
    private readonly int _exitMilliseconds;
    private readonly bool _scrimLeads;
    private readonly MotionProgress _motion;
    private Control? _panel;
    private readonly TranslateTransform _offset = new();

    internal PanelMotion(Border scrim, double travel, int enterMilliseconds, int exitMilliseconds, bool scrimLeads = false)
    {
        _scrim = scrim;
        _travel = travel;
        _enterMilliseconds = enterMilliseconds;
        _exitMilliseconds = exitMilliseconds;
        _scrimLeads = scrimLeads;
        _motion = new MotionProgress(Apply);
    }

    internal bool IsRunning => _motion.IsRunning;

    internal void UsePanel(Control panel)
    {
        _panel = panel;
        panel.RenderTransform = _offset;
        Apply(_motion.Progress);
    }

    internal void Snap(bool open) => _motion.Snap(open ? 1 : 0);

    internal Task<bool> MoveAsync(bool open) =>
        _motion.MoveAsync(open ? 1 : 0, open ? _enterMilliseconds : _exitMilliseconds);

    private void Apply(double progress)
    {
        _scrim.Opacity = _scrimLeads ? Math.Min(progress * 1.15, 1) : progress;
        if (_panel is not null)
            _panel.Opacity = _scrimLeads ? Math.Max((progress - .10) / .90, 0) : progress;
        _offset.Y = (1 - progress) * _travel;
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

}
