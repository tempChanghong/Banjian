using Avalonia.Controls;

namespace Banjian.Views;

internal sealed partial class HomeworkHistoryView : UserControl
{
    public HomeworkHistoryView() => InitializeComponent();

    internal void FocusInitial() => HistoryClose.Focus();

    internal void ResetReader() => HistoryReader.Offset = default;
}
