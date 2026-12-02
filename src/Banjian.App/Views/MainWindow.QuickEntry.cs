using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Banjian.Views;

internal sealed partial class MainWindow
{
    private const uint GetClientAreaAnimation = 0x1042;
    private readonly PanelMotion _quickEntryMotion;
    private int _entryFocusVersion;
    private bool _entryMotionWaitingForLayout;

    internal Func<bool> OverlayAnimationPreference { get; set; } = SystemAllowsClientAnimations;
    internal bool IsQuickEntryAnimating => _entryMotionWaitingForLayout || _quickEntryMotion.IsRunning;

    private void OnEntryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(BoardViewModel.EntryOpen)) return;
        int version = ++_entryFocusVersion;
        bool open = Model.ShowLiveComposer;
        bool needsLayout = open && !QuickEntryScrim.IsVisible;
        _entryMotionWaitingForLayout = false;
        if (open)
        {
            PanelMotion.ClearFrame(QuickEntryExit);
            _quickEntryMotion.UsePanel(LiveComposer);
            QuickEntryScrim.IsVisible = true;
            QuickEntryScrim.IsHitTestVisible = true;
            LiveComposer.IsEnabled = true;
            LiveComposer.IsVisible = true;
            LiveComposer.Open();
        }
        else
        {
            _quickEntryMotion.UsePanel(QuickEntryExit);
            QuickEntryScrim.IsHitTestVisible = false;
            LiveComposer.Close();
            LiveComposer.IsEnabled = false;
            LiveComposer.IsVisible = false;
            Dispatcher.UIThread.Post(() =>
            {
                if (version != _entryFocusVersion || !IsVisible || Model.EntryOpen || Model.NoticeCenterOpen || Model.HasDetail)
                    return;
                BoardSurface.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
                    button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
                    AutomationProperties.GetAutomationId(button) == "OpenEntry")?.Focus();
            }, DispatcherPriority.Loaded);
        }

        if (!OverlayAnimationPreference())
        {
            SettleQuickEntryMotion(open);
        }
        else if (needsLayout)
        {
            // Let the newly visible editor measure and arrange before spending its animation time.
            _entryMotionWaitingForLayout = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (version != _entryFocusVersion || !_entryMotionWaitingForLayout) return;
                _entryMotionWaitingForLayout = false;
                _ = PlayQuickEntryMotionAsync(true);
            }, DispatcherPriority.Loaded);
        }
        else
        {
            _ = PlayQuickEntryMotionAsync(open);
        }
    }

    private async Task PlayQuickEntryMotionAsync(bool open)
    {
        if (await _quickEntryMotion.MoveAsync(open) && !open)
            HideQuickEntryVisuals();
    }

    private void SettleQuickEntryMotion(bool open)
    {
        _entryMotionWaitingForLayout = false;
        _quickEntryMotion.Snap(open);
        if (!open) HideQuickEntryVisuals();
    }

    private void HideQuickEntryVisuals()
    {
        QuickEntryScrim.IsVisible = false;
        PanelMotion.ClearFrame(QuickEntryExit);
    }

    private void CaptureQuickEntryExit()
    {
        // Only an accepted manual close can retain a decorative frame of the editor.
        if (!OverlayAnimationPreference() || !LiveComposer.IsEffectivelyVisible ||
            _inputPane?.State == InputPaneState.Open || LiveComposer.Margin.Bottom > 0 ||
            LiveComposer.Content is not Control content || PanelMotion.CaptureFrame(content) is not { } frame)
            return;

        QuickEntryExit.Width = content.Bounds.Width;
        QuickEntryExit.Height = content.Bounds.Height;
        QuickEntryExit.Source = frame;
        QuickEntryExit.IsVisible = true;
    }

    private static bool SystemAllowsClientAnimations() =>
        !OperatingSystem.IsWindows() || !SystemParametersInfo(GetClientAreaAnimation, 0, out int enabled, 0) || enabled != 0;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);
}
