using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Banjian.Views;

internal sealed partial class LiveHomeworkComposer : UserControl
{
    private sealed record QuickWord(string Label, string Text, string AutomationId = "");
    private sealed record QuickGroup(string Name, QuickWord[] Words);

    public LiveHomeworkComposer()
    {
        InitializeComponent();
        QuickInputGroups.ItemsSource = new QuickGroup[]
        {
            new("动作", [new("完成", "完成", "LivePhraseComplete"), new("预习", "预习"), new("复习", "复习"), new("背诵", "背诵"), new("订正", "订正")]),
            new("材料", [new("课本", "课本"), new("练习册", "练习册")]),
            new("范围", [new("第", "第"), new("至", "至"), new("页", "页"), new("题", "题")]),
            new("排版", [new("↵ 换行", Environment.NewLine)]),
        };
    }

    internal void ResetScroll() => FormScroll.ScrollToHome();

    private void InsertWord(object? sender, RoutedEventArgs args)
    {
        if (!LiveAssignmentEditor.IsEffectivelyEnabled || sender is not Button button) return;
        LiveAssignmentEditor.Focus();
        LiveAssignmentEditor.SelectedText = button.Tag as string ?? Environment.NewLine;
    }

}
