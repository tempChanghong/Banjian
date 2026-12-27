using Avalonia;
using Avalonia.Controls;

namespace Banjian.Views;

internal sealed partial class HomeworkHistoryView : UserControl
{
    public HomeworkHistoryView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ArrangeVersions();
    }

    private void ArrangeVersions()
    {
        bool compact = Bounds.Width < 640 || Bounds.Height < 400;
        bool list = !compact && DataContext is BoardViewModel { HistoryRows.Count: > 1 };
        FullHeading.IsVisible = !compact;
        CompactSubject.IsVisible = compact;
        HistoryVersions.IsVisible = list;
        HistoryDock.Classes.Set("compact", compact);
        HistoryHeader.Padding = compact ? new Thickness(12, 6) : new Thickness(20, 10);
        HistoryColumns.Margin = compact ? new Thickness(4) : new Thickness(14, 6);
        HistoryColumns.ColumnSpacing = list ? 14 : 0;
        HistoryColumns.ColumnDefinitions[0].Width = new GridLength(list ? 196 : 0);
        HistoryReaderFrame.Classes.Set("single", !list);
        HistoryReader.Padding = list ? new Thickness(22, 12) : new Thickness(8, 6);
    }

    internal void FocusInitial() => HistoryClose.Focus();

    private readonly ReadingPositions _positions = new();

    internal void SyncReader(BoardViewModel model)
    {
        ArrangeVersions();
        if (model.SelectedHistoryRow is not { } row)
        {
            _positions.Clear();
            return;
        }
        _positions.Switch(HistoryReader, row.Revision.ToString());
    }
}
