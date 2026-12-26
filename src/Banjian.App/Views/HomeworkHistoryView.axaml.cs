using Avalonia;
using Avalonia.Controls;

namespace Banjian.Views;

internal sealed partial class HomeworkHistoryView : UserControl
{
    public HomeworkHistoryView()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            bool compact = Bounds.Width < 640 || Bounds.Height < 400;
            FullHeading.IsVisible = !compact;
            CompactSubject.IsVisible = compact;
            HistoryVersions.IsVisible = !compact;
            HistoryHeader.Padding = compact ? new Thickness(10, 2) : new Thickness(20, 12);
            HistoryColumns.Margin = compact ? new Thickness(4) : new Thickness(18, 14, 18, 8);
            HistoryColumns.ColumnSpacing = compact ? 0 : 14;
            HistoryColumns.ColumnDefinitions[0].Width = new GridLength(compact ? 0 : 196);
            HistoryReader.Padding = compact ? new Thickness(8, 4) : new Thickness(22, 18, 22, 24);
        };
    }

    internal void FocusInitial() => HistoryClose.Focus();

    private readonly ReadingPositions _positions = new();

    internal void SyncReader(BoardViewModel model)
    {
        if (model.SelectedHistoryRow is not { } row)
        {
            _positions.Clear();
            return;
        }
        _positions.Switch(HistoryReader, row.Revision.ToString());
    }
}
