using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian.Core;

namespace Banjian.Views;

internal sealed partial class NoticeWorkspace : UserControl
{
    public static readonly FuncMultiValueConverter<object, bool> SameNoticeId = new(
        (IReadOnlyList<object?> values) => values.Count == 2 &&
            values[0] is string id && string.Equals(id, values[1] as string, StringComparison.Ordinal));

    private BoardViewModel? _noticeModel;
    private string? _readingNoticeId;

    public NoticeWorkspace()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (this.IsAttachedToVisualTree()) ObserveNotices(DataContext as BoardViewModel);
        };
        AttachedToVisualTree += (_, _) => ObserveNotices(DataContext as BoardViewModel);
        DetachedFromVisualTree += (_, _) => ObserveNotices(null);
        NoticeBodyScroll.KeyDown += PageNotice;
    }

    internal Grid MotionPanel => NoticeMotionPanel;
    internal Border Frame => NoticeFrame;

    internal void FocusNotices(bool returningFromConnection)
    {
        if (returningFromConnection) OpenConnection.Focus();
        else ReturnToBoard.Focus();
    }

    internal void FocusConnection() => ConnectionHeading.Focus();

    private void ObserveNotices(BoardViewModel? model)
    {
        if (ReferenceEquals(_noticeModel, model)) return;
        if (_noticeModel is not null)
        {
            _noticeModel.PropertyChanged -= NoticeChanged;
            _noticeModel.NoticeListChanging -= PreserveRowFocus;
        }
        _noticeModel = model;
        _readingNoticeId = null;
        NoticeBodyScroll.ScrollToHome();
        if (model is null) return;
        model.PropertyChanged += NoticeChanged;
        model.NoticeListChanging += PreserveRowFocus;
        _readingNoticeId = model.SelectedNotice?.Id;
    }

    private void NoticeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(BoardViewModel.SelectedNotice)) return;
        string? noticeId = _noticeModel?.SelectedNotice?.Id;
        if (noticeId == _readingNoticeId) return;
        _readingNoticeId = noticeId;
        NoticeBodyScroll.ScrollToHome();
    }

    private void PreserveRowFocus()
    {
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        if (_noticeModel is not { NoticeListOpen: true } model || !IsEffectivelyVisible ||
            focus?.GetFocusedElement() is not Button { CommandParameter: SchoolNotice notice } row ||
            !row.GetVisualAncestors().Contains(NoticeRows)) return;
        var previous = model.Notices;
        Dispatcher.UIThread.Post(() =>
        {
            if (_noticeModel != model || !model.NoticeListOpen || !IsEffectivelyVisible ||
                focus.GetFocusedElement() is { } current && current != row) return;
            var next = BoardViewModel.FindNearbyNotice(model.Notices, previous, notice.Id);
            var button = NoticeRows.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(candidate => candidate.CommandParameter is SchoolNotice item && item.Id == next?.Id);
            if (button?.Focus(NavigationMethod.Tab) != true) ReturnToBoard.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private void PageNotice(object? sender, KeyEventArgs args)
    {
        if (args.KeyModifiers != KeyModifiers.None) return;
        switch (args.Key)
        {
            case Key.PageDown: NoticeBodyScroll.PageDown(); break;
            case Key.PageUp: NoticeBodyScroll.PageUp(); break;
            default: return;
        }
        args.Handled = true;
    }
}
