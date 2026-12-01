using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Banjian.Views;

internal sealed partial class LiveHomeworkComposer : UserControl
{
    public LiveHomeworkComposer() => InitializeComponent();

    internal bool IsInExtras(Control field) => field.GetVisualAncestors().Contains(LiveExtras);

    private void InsertWord(object? sender, RoutedEventArgs args)
    {
        if (!LiveAssignmentEditor.IsEffectivelyEnabled || sender is not Button button) return;
        LiveAssignmentEditor.Focus();
        LiveAssignmentEditor.SelectedText = button.Tag as string ?? Environment.NewLine;
    }

    private void BringClicked(object? sender, RoutedEventArgs args) =>
        Dispatcher.UIThread.Post(() => BringField.BringIntoView(), DispatcherPriority.Loaded);
}
