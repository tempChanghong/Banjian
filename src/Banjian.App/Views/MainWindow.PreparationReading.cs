using Avalonia;
using Avalonia.Automation;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Banjian.Views;

internal sealed partial class MainWindow
{
    // Snapshot the visible row while its containers still exist. A refresh can rebuild
    // the whole ItemsControl, including the day heading above a different first row.
    private (PreparationRow Row, double Within)? _preparationAnchor;
    private int _preparationVersion;
    private bool _restoringPreparation;

    private void ResetPreparationPosition()
    {
        ++_preparationVersion;
        _restoringPreparation = false;
        _preparationAnchor = null;
        PreparationDay.IsVisible = false;
        PreparationDay.Text = null;
    }

    private void SyncPreparationPosition(bool list)
    {
        int version = ++_preparationVersion;
        _restoringPreparation = false;
        PreparationDay.IsVisible = false;
        PreparationDay.Text = null;
        AutomationProperties.SetName(DetailReader, list ? "需带清单" : "作业全文");
        if (!list) return;

        var rows = Model.Detail?.PreparationRows;
        if (rows is null || _preparationAnchor is not { } anchor ||
            FindPublication(rows, anchor.Row.PublicationId) is not { } index)
        {
            // If the item was withdrawn, start with the current dates instead of a different subject.
            ResetPreparationPosition();
            DetailReader.ScrollToHome();
            return;
        }

        _restoringPreparation = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _preparationVersion) return;
            _restoringPreparation = false;
            if (!IsVisible || Model.Detail?.PreparationRows != rows) return;
            double offset = 0;
            if (PreparationBody(index) is { } body)
            {
                // Keep the same line when only a preceding item or date heading changed.
                // A correction to this reminder should be read from its beginning.
                bool unchanged = rows[index] == (anchor.Row with { Day = rows[index].Day });
                // A negative offset may cover a date heading that now belongs to another row.
                bool sameHeading = anchor.Within >= 0 || anchor.Row.Day == rows[index].Day;
                offset = body.Top + (unchanged && sameHeading && anchor.Within < body.Height ? anchor.Within : 0);
            }
            DetailReader.Offset = new Vector(0, Math.Clamp(offset, 0, Math.Max(0, DetailReader.Extent.Height - DetailReader.Viewport.Height)));
            TrackPreparationPosition();
        }, DispatcherPriority.Loaded);

        static int? FindPublication(PreparationRow[] rows, string id)
        {
            int index = Array.FindIndex(rows, row => row.PublicationId == id);
            return index < 0 ? null : index;
        }
    }

    private Rect? PreparationBody(int index)
    {
        var panel = PreparationItems.ContainerFromIndex(index)?.GetVisualDescendants().OfType<PreparationRowPanel>().FirstOrDefault();
        return panel?.TranslatePoint(default, DetailContent) is { } p
            ? new Rect(p, panel.Bounds.Size) : null;
    }

    private void TrackPreparationPosition()
    {
        if (_restoringPreparation || DataContext is not BoardViewModel { Detail.PreparationRows: { Length: > 0 } rows } model ||
            !DetailReader.IsEffectivelyVisible || !ReferenceEquals(PreparationItems.ItemsSource, rows)) return;

        double y = DetailReader.Offset.Y;
        // At fractional line boundaries a few pixels of the previous day can remain.
        // A clipped tail must not label the next day's reminders or take their bookmark.
        double readableTop = y + Math.Min(model.ReaderNoteSize / 2, DetailReader.Viewport.Height / 2);
        // Search by body, not container. A trailing margin may remain after the text is gone.
        int first = 0, last = rows.Length;
        (PreparationRow Row, double Within)? visible = null;
        while (y > 0 && first < last)
        {
            int mid = (first + last) / 2;
            if (PreparationBody(mid) is not { } body)
            {
                PreparationDay.IsVisible = false;
                return;
            }
            if (body.Bottom <= readableTop) first = mid + 1;
            else
            {
                last = mid;
                visible = (rows[mid], y - body.Top);
            }
        }
        _preparationAnchor = visible;

        // Show the day only when its inline heading has scrolled out of view.
        string? day = _preparationAnchor is { } current && (current.Row.Day.Length == 0 || current.Within >= 0)
            ? current.Row.CarryingDay : null;
        PreparationDay.Text = day;
        PreparationDay.IsVisible = day is not null;
    }
}
