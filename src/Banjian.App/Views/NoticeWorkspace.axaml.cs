using System.ComponentModel;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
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
        SizeChanged += (_, _) => ArrangeAccess();
    }

    private Thickness _accessInset;

    private void ToggleAccessKeyboard(object? sender, RoutedEventArgs args) => AccessFields.ToggleKeyboard();

    internal void AvoidKeyboard(Rect overlap, bool docked, Size client)
    {
        if (_noticeModel?.NoticeConnectionFormOpen != true && _accessInset == default) return;
        var inset = AccessFields.KeyboardInsets(overlap, docked, client);
        if (inset == _accessInset) return;
        _accessInset = inset;
        ArrangeAccess();
        if (_accessInset != default) AccessFields.RevealEditor();
    }

    private void ArrangeAccess()
    {
        bool access = _noticeModel?.NoticeConnectionOpen == true;
        var inset = _noticeModel?.NoticeConnectionFormOpen == true ? _accessInset : default;
        bool compact = access && (Bounds.Height < 580 || inset != default);
        double margin = compact ? 8 : 24;
        double side = access && Bounds.Height < 580 ? 8 : 24;
        NoticeMotionPanel.Margin = new Thickness(side, margin + inset.Top, side, margin + inset.Bottom);
        NoticeFrame.VerticalAlignment = access ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        NoticeFrame.MaxWidth = access ? 640 : double.PositiveInfinity;
        NoticeFrame.MaxHeight = access ? (_noticeModel!.NoticeDisconnectConfirmationOpen ? 360 : 600) : double.PositiveInfinity;
        WorkspaceBody.Margin = new Thickness(access && Bounds.Height < 580 ? 12 : 18, compact ? 12 : 18);
    }

    internal Grid MotionPanel => NoticeMotionPanel;
    internal Border Frame => NoticeFrame;

    internal void FocusNotices(bool returningFromConnection)
    {
        if (returningFromConnection)
        {
            if (OpenConnection.IsEffectivelyVisible && OpenConnection.Focus()) return;
            if (RefreshNoticesButton.IsEffectivelyVisible && RefreshNoticesButton.Focus()) return;
        }
        ReturnToBoard.Focus();
    }

    internal void FocusConnection(bool returningFromDisconnect)
    {
        if (returningFromDisconnect && DisconnectRequest.IsEffectivelyVisible &&
            DisconnectRequest.Focus(NavigationMethod.Tab)) return;
        ConnectionHeading.Focus();
    }

    internal void FocusDisconnectConfirmation() => CancelDisconnect.Focus(NavigationMethod.Tab);

    private void ObserveNotices(BoardViewModel? model)
    {
        if (ReferenceEquals(_noticeModel, model)) return;
        if (_noticeModel is not null)
        {
            _noticeModel.PropertyChanged -= NoticeChanged;
            _noticeModel.NoticeListChanging -= PreserveNoticeFocus;
        }
        _noticeModel = model;
        ArrangeAccess();
        _readingNoticeId = null;
        NoticeBodyScroll.ScrollToHome();
        if (model is null) return;
        model.PropertyChanged += NoticeChanged;
        model.NoticeListChanging += PreserveNoticeFocus;
        _readingNoticeId = model.SelectedNotice?.Id;
    }

    private void NoticeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(BoardViewModel.SelectedNotice) or nameof(BoardViewModel.NoticeCenterOpen) or
            nameof(BoardViewModel.NoticeConnectionOpen)) PlaceNoticeFeedback.IsVisible = false;
        if (args.PropertyName is nameof(BoardViewModel.NoticeConnectionOpen) or nameof(BoardViewModel.NoticeConnectionFormOpen))
        {
            if (_noticeModel?.NoticeConnectionFormOpen != true)
            {
                _accessInset = default;
                AccessFields.ResetKeyboardHelp();
            }
            ArrangeAccess();
            AccessScroll.ScrollToHome();
        }
        if (args.PropertyName != nameof(BoardViewModel.SelectedNotice)) return;
        string? noticeId = _noticeModel?.SelectedNotice?.Id;
        if (noticeId == _readingNoticeId) return;
        _readingNoticeId = noticeId;
        NoticeBodyScroll.ScrollToHome();
    }

    private void ReadNoticeFromStart(object? sender, RoutedEventArgs args)
    {
        NoticeBodyScroll.Focus();
        NoticeBodyScroll.ScrollToHome();
        _noticeModel?.AcknowledgeNoticeUpdate();
    }

    private void PlaceNoticeOnBoard(object? sender, RoutedEventArgs args)
    {
        if (_noticeModel is not { NoticeListOpen: true, SelectedNotice: { } notice } model) return;
        var board = TopLevel.GetTopLevel(this)?.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>()
            .FirstOrDefault(candidate => candidate.IsEffectivelyVisible);
        if (board?.TryPlaceNoticeOnBoard(notice) == true) model.CloseNoticesCommand.Execute(null);
        else PlaceNoticeFeedback.IsVisible = true;
    }

    private void PreserveNoticeFocus()
    {
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        if (_noticeModel is not { NoticeCenterOpen: true, NoticeListOpen: true } model || !IsEffectivelyVisible ||
            focus?.GetFocusedElement() is not Control source) return;

        bool inBody = source.GetSelfAndVisualAncestors().Contains(NoticeBodyScroll);
        string? rowId = source is Button { CommandParameter: SchoolNotice notice } && source.GetVisualAncestors().Contains(NoticeRows)
            ? notice.Id : null;
        if (!inBody && rowId is null) return;

        var previous = model.Notices;
        Dispatcher.UIThread.Post(() =>
        {
            var current = focus.GetFocusedElement();
            if (_noticeModel != model || !model.NoticeCenterOpen || !model.NoticeListOpen || !IsEffectivelyVisible ||
                current is not null && current != source) return;
            if (inBody)
            {
                if (model.HasSelectedNotice) return;
            }
            else
            {
                var next = BoardViewModel.FindNearbyNotice(model.Notices, previous, rowId);
                var button = NoticeRows.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(candidate => candidate.CommandParameter is SchoolNotice item && item.Id == next?.Id);
                if (button is not null && (current == button || button.Focus(NavigationMethod.Tab))) return;
            }
            ReturnToBoard.Focus(NavigationMethod.Tab);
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
