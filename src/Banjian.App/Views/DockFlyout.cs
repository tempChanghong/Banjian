using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Banjian.Views;

internal sealed class DockFlyout : Flyout
{
    private const int EntranceMilliseconds = 110;
    private const double IncomingOpacity = .78;

    private MotionProgress? _entrance;
    private bool _entrancePending;
    private int _openingVersion;

    public bool UseOverlayLayer { get; set; }
    internal bool IsEntranceAnimating => _entrancePending || _entrance?.IsRunning == true;

    protected override void OnOpening(CancelEventArgs args)
    {
        if (UseOverlayLayer) Popup.ShouldUseOverlayLayer = true;
        base.OnOpening(args);
        _openingVersion++;
        FinishEntrance();
        if (args.Cancel || Popup.Child is not { } presenter || !AllowsAnimation()) return;

        _entrance ??= new MotionProgress(progress =>
            presenter.Opacity = IncomingOpacity + (1 - IncomingOpacity) * progress);
        // Prime the cached presenter before the native popup shows it.
        _entrance.Snap(0);
        _entrancePending = true;
    }

    protected override void OnOpened()
    {
        int version = _openingVersion;
        base.OnOpened();
        if (!_entrancePending) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsOpen || !_entrancePending || _openingVersion != version) return;
            _entrancePending = false;
            _ = _entrance!.MoveAsync(1, EntranceMilliseconds);
        }, DispatcherPriority.Loaded);
    }

    protected override void OnClosed()
    {
        FinishEntrance();
        base.OnClosed();
    }

    internal void HideAfterCommand()
    {
        // Button.Click precedes ICommand.Execute. Only close this particular opening.
        int version = _openingVersion;
        Dispatcher.UIThread.Post(() =>
        {
            if (IsOpen && _openingVersion == version) Hide();
        });
    }

    private void FinishEntrance()
    {
        _entrancePending = false;
        _entrance?.Snap(1);
    }

    private bool AllowsAnimation() => TopLevel.GetTopLevel(Target) is MainWindow window
        ? window.AnimationPreference()
        : MainWindow.SystemAllowsClientAnimations();
}
