using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Banjian.Views;

internal sealed partial class LiveHomeworkComposer : UserControl
{
    private sealed record QuickWord(string Label, string Text, string AutomationId = "");
    private sealed record QuickGroup(string Name, QuickWord[] Words);
    private long _bodyRevealRequest;

    public LiveHomeworkComposer()
    {
        InitializeComponent();
        FormScroll.AddHandler(PointerPressedEvent, (_, _) => CancelBodyReveal(), RoutingStrategies.Tunnel);
        FormScroll.AddHandler(PointerWheelChangedEvent, (_, _) => CancelBodyReveal(), RoutingStrategies.Tunnel);
        FormScroll.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key is Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Up or Key.Down)
                CancelBodyReveal();
        }, RoutingStrategies.Tunnel);
        QuickInputGroups.ItemsSource = new QuickGroup[]
        {
            new("动作", [new("完成", "完成", "LivePhraseComplete"), new("预习", "预习"), new("复习", "复习"), new("背诵", "背诵"), new("订正", "订正")]),
            new("材料", [new("课本", "课本"), new("练习册", "练习册")]),
            new("范围", [new("第", "第"), new("至", "至"), new("页", "页"), new("题", "题")]),
            new("排版", [new("↵ 换行", Environment.NewLine)]),
        };
    }

    internal void ResetScroll()
    {
        CancelBodyReveal();
        FormScroll.ScrollToHome();
    }

    internal void CancelBodyReveal() => _bodyRevealRequest++;

    internal void QueueBodyReveal()
    {
        long request = ++_bodyRevealRequest;
        if (DataContext is not BoardViewModel { CanEditLiveDraft: true }) return;

        Dispatcher.UIThread.Post(() =>
        {
            // Work with the viewport after the destination row has been arranged.
            if (request != _bodyRevealRequest || !IsEffectivelyVisible ||
                DataContext is not BoardViewModel { CanEditLiveDraft: true } ||
                FormScroll.Viewport.Height <= 0 || BodyHeading.TranslatePoint(default, FormScroll) is not { } heading)
                return;

            double twoLines = LiveAssignmentEditor.BorderThickness.Top + LiveAssignmentEditor.Padding.Top +
                2 * LiveAssignmentEditor.LineHeight;
            var previewEnd = LiveAssignmentEditor.TranslatePoint(
                new Point(0, Math.Min(twoLines, LiveAssignmentEditor.Bounds.Height)), FormScroll);
            if (previewEnd is not { } end || end.Y <= FormScroll.Viewport.Height) return;

            // Reveal only the requested part, leaving the heading visible and focus untouched.
            double delta = Math.Min(end.Y - FormScroll.Viewport.Height, heading.Y);
            if (delta > 0) FormScroll.Offset += new Vector(0, delta);
        }, DispatcherPriority.Loaded);
    }

    private void InsertWord(object? sender, RoutedEventArgs args)
    {
        if (!LiveAssignmentEditor.IsEffectivelyEnabled || sender is not Button button) return;
        LiveAssignmentEditor.Focus();
        LiveAssignmentEditor.SelectedText = button.Tag as string ?? Environment.NewLine;
    }

}
