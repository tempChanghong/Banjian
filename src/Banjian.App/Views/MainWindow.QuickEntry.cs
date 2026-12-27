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
    private OverlayOpener? _entryCardOpener;
    private int _entryFocusVersion;
    private bool _entryMotionWaitingForLayout;

    internal Func<bool> AnimationPreference { get; set; } = SystemAllowsClientAnimations;
    internal bool IsQuickEntryAnimating => _entryMotionWaitingForLayout || _quickEntryMotion.IsRunning;

    private void OnEntryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(BoardViewModel.PickingExisting))
        {
            LiveComposer.SwitchExistingPicker(Model.PickingExisting);
            return;
        }
        if (args.PropertyName == nameof(BoardViewModel.SchoolEditDiscardConfirmationOpen))
        {
            LiveComposer.FocusSchoolEditDiscardAction();
            return;
        }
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
            LiveComposer.Open(Model.OpeningReceipt);
        }
        else
        {
            var opener = _entryCardOpener;
            _entryCardOpener = null;
            _quickEntryMotion.UsePanel(QuickEntryExit);
            QuickEntryScrim.IsHitTestVisible = false;
            LiveComposer.Close();
            LiveComposer.IsEnabled = false;
            LiveComposer.IsVisible = false;
            Dispatcher.UIThread.Post(() =>
            {
                if (version != _entryFocusVersion || !IsVisible || Model.EntryOpen || Model.NoticeCenterOpen || Model.HasDetail || Model.HistoryOpen)
                    return;
                var buttons = BoardSurface.GetVisualDescendants().OfType<Button>()
                    .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled).ToArray();
                if (Model.SchoolEditFocusPublicationId is { } publicationId)
                {
                    string? fromId = opener is { } source ? AutomationProperties.GetAutomationId(source.Button) : null;
                    var result = buttons.Where(button => button.CommandParameter is BoardCard item && item.SubjectId == publicationId);
                    if ((result.FirstOrDefault(button => AutomationProperties.GetAutomationId(button) == fromId) ??
                        result.FirstOrDefault(button => !button.Classes.Contains("homework-card-action")))?.Focus() == true) return;
                }
                if (opener is { } card && buttons.FirstOrDefault(button => button.Command == card.Command &&
                    AutomationProperties.GetAutomationId(button) == AutomationProperties.GetAutomationId(card.Button) &&
                    SameBoardItem(button.CommandParameter, card.Item))?.Focus() == true) return;
                buttons.FirstOrDefault(button => AutomationProperties.GetAutomationId(button) == "OpenEntry")?.Focus();
            }, DispatcherPriority.ContextIdle);
        }

        if (!AnimationPreference())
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
        if (!AnimationPreference() || !LiveComposer.IsEffectivelyVisible ||
            _inputPane?.State == InputPaneState.Open || LiveComposer.Margin.Bottom > 0 ||
            LiveComposer.Content is not Control content || PanelMotion.CaptureFrame(content) is not { } frame)
            return;

        QuickEntryExit.Width = content.Bounds.Width;
        QuickEntryExit.Height = content.Bounds.Height;
        QuickEntryExit.Source = frame;
        QuickEntryExit.IsVisible = true;
    }

    internal static bool SystemAllowsClientAnimations() =>
        !OperatingSystem.IsWindows() || !SystemParametersInfo(GetClientAreaAnimation, 0, out int enabled, 0) || enabled != 0;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);
}
