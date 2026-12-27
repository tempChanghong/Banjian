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
    private readonly ReadingPositions _positions = new();
    private BoardReadingScope? _scope;
    private AdaptiveHomeworkBoard? _board;
    private SchoolNotice? _placementTarget;
    private SchoolNotice? _pressedNotice;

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
        // Expiry can change the selection between pressing and releasing the same button.
        PlaceNoticeAction.AddHandler(PointerPressedEvent, (_, _) => _pressedNotice = _placementTarget, RoutingStrategies.Tunnel);
        PlaceNoticeAction.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Space or Key.Enter) _pressedNotice = _placementTarget;
        }, RoutingStrategies.Tunnel);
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
        bool narrow = !access && (Bounds.Width < 680 || Bounds.Height < 420);
        NoticeHeadingBlock.IsVisible = !narrow;
        bool split = _noticeModel?.HasNotice == true;
        // Narrow readers already show the title and sender above the body.
        // Keep the index whenever it carries status or placement guidance.
        bool index = !split || Bounds.Width >= 540 || _noticeModel?.HasNoticeStatus == true || PlaceNoticeFeedback.IsVisible;
        NoticeIndex.IsVisible = index;
        NoticeArticle.Classes.Set("single", !index);
        NoticeColumns.ColumnDefinitions[0].Width = new GridLength(index ? 0.8 : 0, GridUnitType.Star);
        NoticeColumns.ColumnSpacing = split && index ? (narrow ? 5 : 14) : 0;
        NoticeColumns.ColumnDefinitions[1].Width = new GridLength(split ? 1.6 : 0, GridUnitType.Star);
        NoticeColumns.Margin = new Thickness(narrow ? 6 : 18, 0);
        NoticeHeadingBlock.Margin = access ? new Thickness(0, 0, 0, 12) : new Thickness(18, 14, 18, 12);
        NoticeActions.Classes.Set("compact", narrow);
        RefreshNoticesButton.Content = narrow ? "刷新" : "刷新通知";
        ReturnToBoard.Content = narrow ? "返回" : "返回板面";
        double margin = narrow ? 4 : compact ? 8 : 24;
        double side = narrow ? 4 : access && Bounds.Height < 580 ? 8 : 24;
        NoticeMotionPanel.Margin = access
            ? new Thickness(side, margin + inset.Top, side, margin + inset.Bottom)
            : ReaderDock.Insets(Bounds.Size, split ? 1000 : 480, split ? 700 : 230, margin, _noticeModel?.DockLeft == true);
        NoticeFrame.VerticalAlignment = access ? VerticalAlignment.Center : VerticalAlignment.Stretch;
        NoticeFrame.MaxWidth = access ? 640 : double.PositiveInfinity;
        NoticeFrame.MaxHeight = access ? (_noticeModel!.NoticeDisconnectConfirmationOpen ? 360 : 600) : double.PositiveInfinity;
        WorkspaceBody.Margin = access
            ? new Thickness(Bounds.Height < 580 ? 12 : 18, compact ? 12 : 18)
            : default;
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
        _visibleNoticeId = null;
        ArrangeAccess();
        ObserveBoard(null);
        _positions.Clear();
        NoticeBodyScroll.ScrollToHome();
        if (model is null) return;
        model.PropertyChanged += NoticeChanged;
        model.NoticeListChanging += PreserveNoticeFocus;
        SyncNoticeReader();
    }

    private void NoticeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(BoardViewModel.HasNotice) or nameof(BoardViewModel.HasNoticeStatus) or nameof(BoardViewModel.DockLeft))
            ArrangeAccess();
        if (args.PropertyName is nameof(BoardViewModel.SelectedNotice) or nameof(BoardViewModel.NoticeCenterOpen)
            or nameof(BoardViewModel.NoticeConnectionOpen) or nameof(BoardViewModel.BoardDateText))
            SyncNoticeReader();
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
    }

    private string? _visibleNoticeId;

    private void SyncNoticeReader()
    {
        if (_noticeModel is not { NoticeCenterOpen: true } model)
        {
            _visibleNoticeId = null;
            ObserveBoard(null);
            _pressedNotice = null;
            _positions.Clear();
            return;
        }
        if (_scope != model.ReadingScope)
        {
            _scope = model.ReadingScope;
            _positions.Clear();
        }
        if (model.NoticeListOpen && _visibleNoticeId != model.SelectedNotice?.Id)
        {
            _visibleNoticeId = model.SelectedNotice?.Id;
            if (_visibleNoticeId is { } id)
                Dispatcher.UIThread.Post(() =>
                {
                    if (_visibleNoticeId == id && NoticeRows.IsEffectivelyVisible)
                        NoticeRows.GetVisualDescendants().OfType<Button>()
                            .FirstOrDefault(button => button.CommandParameter is SchoolNotice row && row.Id == id)?.BringIntoView();
                }, DispatcherPriority.Loaded);
        }
        _positions.Retain(model.Notices.Select(row => row.Id));
        if (model.NoticeListOpen) _positions.Switch(NoticeBodyScroll, model.SelectedNotice?.Id);
        ObserveBoard(model.NoticeListOpen && model.ShowSchoolNoticeBoard
            ? TopLevel.GetTopLevel(this)?.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>()
                .FirstOrDefault(candidate => candidate.IsEffectivelyVisible)
            : null);
        RefreshPlacement();
    }

    private void ObserveBoard(AdaptiveHomeworkBoard? board)
    {
        if (_board == board) return;
        if (_board is not null) _board.NoticeLayoutChanged -= RefreshPlacement;
        _board = board;
        if (_board is not null) _board.NoticeLayoutChanged += RefreshPlacement;
    }

    private void RefreshPlacement()
    {
        _placementTarget = _noticeModel?.SelectedNotice;
        var state = _placementTarget is null ? NoticePlacement.Changed :
            _board?.GetNoticePlacement(_placementTarget) ?? NoticePlacement.Waiting;
        ShowPlacement(state);
    }

    private void ShowPlacement(NoticePlacement state)
    {
        PlaceNoticeAction.Content = state switch
        {
            NoticePlacement.Displayed => "已在板面",
            NoticePlacement.Distance => "切到整板",
            NoticePlacement.MultiplePages => "作业已分页",
            _ => "放到板面"
        };
        PlaceNoticeAction.IsEnabled = state is NoticePlacement.Ready or NoticePlacement.Distance or NoticePlacement.NoSpace;
        PlaceNoticeFeedback.Text = state switch
        {
            NoticePlacement.Distance => "远观中，切到整板后可放置通知。",
            NoticePlacement.MultiplePages => "作业分多页显示，无法添加通知。",
            NoticePlacement.Changed when _placementTarget is not null => "通知已变更，请重新选择。",
            NoticePlacement.NoSpace => "整板空间不足，无法放下这条通知。",
            _ => ""
        };
        bool feedback = !string.IsNullOrEmpty(PlaceNoticeFeedback.Text);
        if (PlaceNoticeFeedback.IsVisible == feedback) return;
        PlaceNoticeFeedback.IsVisible = feedback;
        ArrangeAccess();
    }

    private void ReadNoticeFromStart(object? sender, RoutedEventArgs args)
    {
        NoticeBodyScroll.Focus();
        NoticeBodyScroll.ScrollToHome();
        _noticeModel?.AcknowledgeNoticeUpdate();
    }

    private void PlaceNoticeOnBoard(object? sender, RoutedEventArgs args)
    {
        if (_noticeModel is not { NoticeCenterOpen: true, NoticeListOpen: true } model ||
            _placementTarget is not { } notice || _board is null) return;
        var pressed = _pressedNotice;
        _pressedNotice = null;
        if (pressed is not null && pressed != notice)
        {
            RefreshPlacement();
            PlaceNoticeFeedback.Text = "通知已变更，请核对后再放到板面。";
            PlaceNoticeFeedback.IsVisible = true;
            ArrangeAccess();
            return;
        }
        var state = model.SelectedNotice == notice ? _board.PlaceNotice(notice) : NoticePlacement.Changed;
        if (state == NoticePlacement.Placed) model.CloseNoticesCommand.Execute(null);
        else if (state == NoticePlacement.Distance)
        {
            model.BoardPrimaryTabCommand.Execute(null);
            RefreshPlacement();
        }
        else ShowPlacement(state);
    }

    private void PreserveNoticeFocus()
    {
        var focus = TopLevel.GetTopLevel(this)?.FocusManager;
        if (_noticeModel is not { NoticeCenterOpen: true, NoticeListOpen: true } model || !IsEffectivelyVisible ||
            focus?.GetFocusedElement() is not Control source) return;

        bool inBody = source.GetSelfAndVisualAncestors().Contains(NoticeBodyScroll);
        string? rowId = source is Button { CommandParameter: SchoolNotice notice } && source.GetVisualAncestors().Contains(NoticeRows)
            ? notice.Id : null;
        bool inActions = source.GetVisualAncestors().Contains(NoticeActions);
        if (!inActions && !inBody && rowId is null) return;

        var previous = model.Notices;
        Dispatcher.UIThread.Post(() =>
        {
            var current = focus.GetFocusedElement();
            if (_noticeModel != model || !model.NoticeCenterOpen || !model.NoticeListOpen || !IsEffectivelyVisible ||
                current is not null && current != source) return;
            if (inActions)
            {
                if (source.IsEffectivelyVisible && source.IsEffectivelyEnabled) return;
            }
            else if (inBody)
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
