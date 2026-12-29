using System.ComponentModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian.Core;
using Path = Avalonia.Controls.Shapes.Path;

namespace Banjian.Views;

internal enum BoardPresentation { Spread, Ledger, Preview }

internal sealed partial class MainWindow : Window
{
    private enum BoardOverlay { None, StartupLogin, Detail, History, Notices, Connection, DisconnectConfirmation }
    private sealed record OverlayOpener(Button Button, ICommand? Command, object? Item)
    {
        public BoardReadingScope? Scope { get; init; }
        public string[] Order { get; init; } = [];
    }

    private IInputPane? _inputPane;
    private PixelRect? _inputPaneScreenArea;
    private InputPaneState _inputPaneState;
    private BoardViewModel Model => (BoardViewModel)DataContext!;

    private IEnumerable<SchoolNotice> VisibleSchoolNotices() =>
        IsVisible && IsActive && WindowState != WindowState.Minimized ? RenderedSchoolNotices() : [];

    internal IEnumerable<SchoolNotice> RenderedSchoolNotices()
    {
        if (Model.EntryOpen ||
            Model.HasDetail || Model.HistoryOpen || Model.StartupLoginOpen || Model.NoticeConnectionOpen) yield break;
        if (Model.NoticeCenterOpen)
        {
            if (Model.SelectedNotice is { } selected && NoticePanel.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => AutomationProperties.GetAutomationId(text) == "NoticeBody" &&
                    text.Text == selected.Content && Visible(text))) yield return selected;
            yield break;
        }
        foreach (var button in this.GetVisualDescendants().OfType<Button>())
            if (button.CommandParameter is SchoolNotice item &&
                (button.Classes.Contains("notice-band-action") || AutomationProperties.GetAutomationId(button) == "ReadInlineSchoolNotice") &&
                Visible(button) && button.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    (text.Classes.Contains("notice-title") || text.Text == item.DisplayTitle ||
                        !string.IsNullOrWhiteSpace(text.Text) && item.Content.Contains(text.Text, StringComparison.Ordinal)) &&
                    Visible(text))) yield return item;

        static bool Visible(Control control) => control.IsEffectivelyVisible && control.Opacity > 0 &&
            control.GetTransformedBounds() is { } bounds &&
            bounds.Bounds.TransformToAABB(bounds.Transform).Intersect(bounds.Clip) is { Width: >= 12, Height: >= 8 };
    }

    private WindowState _beforeFullScreen;
    private BoardOverlay _boardOverlay;
    private OverlayOpener? _boardOverlayOpener;
    private int _overlayFocusVersion;
    private BoardReadingScope? _readerScope;
    private readonly ReadingPositions _detailPositions = new();
    private long _lastTouchPointerTicks;
    private bool _withdrawingFromStudy;

    internal Func<TopLevel, Task<bool>> TouchKeyboardShow { get; set; } = ShowTouchKeyboard;
    internal Func<TopLevel, Task<bool>> TouchKeyboardToggle { get; set; } = ToggleTouchKeyboard;

    public MainWindow() : this(BoardPresentation.Spread) { }

    internal MainWindow(BoardPresentation presentation)
    {
        InitializeComponent();
        _quickEntryMotion = new PanelMotion(QuickEntryScrim, ClassroomMotion.Entry);
        _readingMotion = new PanelMotion(ReadingScrim, ClassroomMotion.Reader);
        SettleQuickEntryMotion(false);
        SettleReadingMotion(false);
        if (presentation == BoardPresentation.Preview)
        {
            Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://Banjian.App/"))
            {
                Source = new Uri("avares://Banjian.App/Styles/Blackboard.axaml")
            });
            MinWidth = 420;
            MinHeight = 280;
            BoardSurface.Content = new DesignBoard();
        }
        else BoardSurface.Content = presentation == BoardPresentation.Ledger ? new BoardLedger() : new BoardSpread();
        OverlayHost.SizeChanged += (_, _) => PlaceDetailActions();
        BoardSurface.AddHandler(Button.ClickEvent, BoardOverlayOpening);
        DetailEdit.Click += (_, _) => _entryCardOpener = _boardOverlayOpener;
        DetailReader.KeyDown += ScrollAssignmentFromKeyboard;
        DetailReader.ScrollChanged += (_, _) => TrackPreparationPosition();
        AddHandler(KeyDownEvent, HandleBoardOverlayKey, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnWindowPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, OnWindowGotFocus, RoutingStrategies.Bubble);
        Activated += (_, _) =>
        {
            if (DataContext is BoardViewModel model)
                model.RefreshStartupPresetOnActivation();
        };
        IDisposable? prepareTemplates = null;
        Opened += (_, _) =>
        {
            if (string.Equals(Environment.GetEnvironmentVariable("BANJIAN_PERF_OVERLAY"), "1", StringComparison.Ordinal))
            {
                this.RendererDiagnostics.DebugOverlays = RendererDebugOverlays.Fps | RendererDebugOverlays.DirtyRects |
                    RendererDebugOverlays.LayoutTimeGraph | RendererDebugOverlays.RenderTimeGraph;
            }
            _inputPane = InputPane;
            if (_inputPane is not null)
            {
                ReadInputPane(_inputPane.State, _inputPane.OccludedRect);
                _inputPane.StateChanged += InputPaneChanged;
            }
            Model.LiveSelectionChangedByUser += LiveComposer.QueueBodyReveal;
            Model.PropertyChanged += OnEntryChanged;
            Model.LiveEntryClosingByUser += CaptureQuickEntryExit;
            Model.BoardReaderClosingByUser += CaptureReadingExit;
            Model.PropertyChanged += OnBoardOverlayChanged;
            Model.FullScreenRequested += ToggleFullScreen;
            PlaceDetailActions();
            ResizeContent();
            UpdateBoardOverlayFocus();
            SyncDetailScroll();
            Model.VisibleNoticeReader = VisibleSchoolNotices;
            Model.StartNotices();
            // Let the board render first. Do not open an overlay or measure its bound content.
            if (presentation != BoardPresentation.Preview)
                RequestAnimationFrame(_ =>
                {
                    if (IsVisible)
                        prepareTemplates = DispatcherTimer.RunOnce(PrepareOverlayTemplates,
                            TimeSpan.FromMilliseconds(350), DispatcherPriority.ApplicationIdle);
                });
        };
        SizeChanged += (_, _) => ResizeContent();
        ScalingChanged += (_, _) => ResizeContent();
        PositionChanged += (_, _) =>
        {
            if (_inputPaneScreenArea is not null) ResizeContent();
        };
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty) RefreshWindowButtons();
        };
        Closing += (_, args) =>
        {
            _lastTouchPointerTicks = 0;
            if (DataContext is BoardViewModel model)
            {
                bool flushed = model.FlushDrafts();
                // A controlled study withdrawal may not be blocked by an unsaved draft; closing is what
                // NPEduTools waits for, so it must finish even when the flush reports a transient failure.
                if (_withdrawingFromStudy) args.Cancel = false;
                else if (!flushed) args.Cancel = true;
            }
        };
        Closed += (_, _) =>
        {
            prepareTemplates?.Dispose();
            if (_inputPane is not null) _inputPane.StateChanged -= InputPaneChanged;
            _lastTouchPointerTicks = 0;
            _entryFocusVersion++;
            _readingMotionVersion++;
            _overlayFocusVersion++;
            LiveComposer.Close();
            SettleQuickEntryMotion(false);
            SettleReadingMotion(false);
            if (DataContext is BoardViewModel model)
            {
                model.LiveSelectionChangedByUser -= LiveComposer.QueueBodyReveal;
                model.PropertyChanged -= OnEntryChanged;
                model.LiveEntryClosingByUser -= CaptureQuickEntryExit;
                model.BoardReaderClosingByUser -= CaptureReadingExit;
                model.PropertyChanged -= OnBoardOverlayChanged;
                model.FullScreenRequested -= ToggleFullScreen;
                model.VisibleNoticeReader = null;
                model.StopNotices();
            }
        };
    }

    internal void FitToWorkArea()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null || screen.Scaling is <= 0 or > 8) return;
        double workWidth = screen.WorkingArea.Width / screen.Scaling;
        double workHeight = screen.WorkingArea.Height / screen.Scaling;
        var fitted = WindowBoundsFit.Fit(Width, Height, MinWidth, MinHeight, workWidth, workHeight);
        MinWidth = fitted.MinWidth;
        MinHeight = fitted.MinHeight;
        Width = fitted.Width;
        Height = fitted.Height;
    }

    internal bool ConfigureForStudyEdit(StudyEditSession session)
    {
        if (!TryPlaceStudyEdit(session)) return false;
        Model.EnterStudyEdit();
        CanResize = CanMinimize = CanMaximize = false;
        WindowDecorations = WindowDecorations.None;
        Title = "班笺 · 自习";
        Topmost = true;
        ShowInTaskbar = false;

        Opened += (_, _) => _ = CloseWhenParentWithdrawsAsync(session);
        return true;
    }

    private bool TryPlaceStudyEdit(StudyEditSession session)
    {
        var bounds = session.Frame.Placement;
        var origin = new PixelPoint(bounds.X, bounds.Y);
        if (Screens.ScreenFromPoint(origin) is not { } screen ||
            !screen.Bounds.Contains(bounds) || screen.Scaling is <= 0 or > 8) return false;

        double width = bounds.Width / screen.Scaling;
        double height = bounds.Height / screen.Scaling;
        if (width < 420 || height < 280) return false;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = origin;
        MinWidth = Math.Min(MinWidth, width);
        MinHeight = Math.Min(MinHeight, height);
        Width = width;
        Height = height;
        return true;
    }

    private async Task CloseWhenParentWithdrawsAsync(StudyEditSession session)
    {
        await session.WaitForParentExitAsync().ConfigureAwait(false);
        Dispatcher.UIThread.Post(() =>
        {
            _withdrawingFromStudy = true;
            // Remove school content before any synchronous draft write.
            if (IsVisible) Hide();
            Close();
        });
    }

    private bool IsInputPaneVisiblyOpen =>
        _inputPaneState == InputPaneState.Open && _inputPaneScreenArea is not null;

    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        _lastTouchPointerTicks = 0;
        if (IsInputPaneVisiblyOpen || args.Pointer.Type is not (PointerType.Touch or PointerType.Pen) ||
            args.Source is not Visual source) return;
        var editor = source.GetSelfAndVisualAncestors().OfType<TextBox>().FirstOrDefault();
        // Composer shortcuts intentionally move focus into an editor. A tap elsewhere
        // (for example opening school settings) is not a request for text input.
        if (editor is null && !LiveComposer.IsVisualAncestorOf(source)) return;
        _lastTouchPointerTicks = Environment.TickCount64;
        if (editor is not { IsFocused: true, IsEffectivelyEnabled: true, IsReadOnly: false }) return;

        _lastTouchPointerTicks = 0;
        _ = RequestTouchKeyboardShow();
    }

    private void OnWindowGotFocus(object? sender, FocusChangedEventArgs args)
    {
        if (!IsVisible || IsInputPaneVisiblyOpen) return;
        if (args.Source is not TextBox { IsEffectivelyEnabled: true, IsReadOnly: false } editor) return;
        if (!TouchKeyboard.ShouldAutoShowOnFocus(_lastTouchPointerTicks, Environment.TickCount64)) return;
        if (FocusManager?.GetFocusedElement() is not TextBox focused || !ReferenceEquals(focused, editor)) return;

        _lastTouchPointerTicks = 0;
        _ = RequestTouchKeyboardShow();
    }

    internal Task<bool> RequestTouchKeyboardToggleForEditor(TextBox? fallbackEditor = null)
    {
        bool editableFocus = FocusManager?.GetFocusedElement() is TextBox
            { IsEffectivelyEnabled: true, IsReadOnly: false };
        if (!editableFocus && fallbackEditor is { IsEffectivelyEnabled: true, IsReadOnly: false })
        {
            // The toggle below performs the actual show/hide; this focus must not also auto-show.
            _lastTouchPointerTicks = 0;
            fallbackEditor.Focus();
        }
        return TouchKeyboardToggle(this);
    }

    private Task<bool> RequestTouchKeyboardShow() => TouchKeyboardShow(this);

    private static Task<bool> ShowTouchKeyboard(TopLevel topLevel)
    {
        if (!OperatingSystem.IsWindows()) return Task.FromResult(false);
        return TouchKeyboard.ShowAsync(topLevel);
    }

    private static Task<bool> ToggleTouchKeyboard(TopLevel topLevel)
    {
        if (!OperatingSystem.IsWindows()) return Task.FromResult(false);
        return TouchKeyboard.ToggleAsync(topLevel);
    }

    private void InputPaneChanged(object? sender, InputPaneStateEventArgs args)
    {
        if (ReadInputPane(args.NewState, args.EndRect)) ResizeContent();
    }

    private bool ReadInputPane(InputPaneState state, Rect area)
    {
        // The input pane reports client DIPs. Keep the screen position when this window moves or changes DPI.
        PixelRect? screen = state == InputPaneState.Open && area.Width > 0 && area.Height > 0
            ? new PixelRect(this.PointToScreen(area.TopLeft), this.PointToScreen(area.BottomRight))
            : null;
        if (_inputPaneState == state && _inputPaneScreenArea == screen) return false;
        _inputPaneState = state;
        _inputPaneScreenArea = screen;
        return true;
    }

    private double _lastComposerWidth;

    internal Rect KeyboardBounds { get; private set; }

    private void ResizeContent()
    {
        if (DataContext is not BoardViewModel model) return;
        FinishMotionBeforeLayout();
        Rect area = _inputPaneScreenArea is { } screen
            ? new Rect(this.PointToClient(screen.TopLeft), this.PointToClient(screen.BottomRight))
            : default;
        Rect overlap = area.Intersect(new Rect(ClientSize));
        KeyboardBounds = overlap;
        double composerWidth = model.ComposerWidthFor(ClientSize.Width);
        _lastComposerWidth = composerWidth;
        bool Covers(double left) => _inputPaneState == InputPaneState.Open && overlap.Height > 0 &&
            overlap.Bottom >= ClientSize.Height - 1 && overlap.Left <= left + 1 && overlap.Right >= left + composerWidth - 1;
        bool centered = Covers((ClientSize.Width - composerWidth) / 2);
        double left = model.ComposerAlignment switch
        {
            Avalonia.Layout.HorizontalAlignment.Left => 0,
            Avalonia.Layout.HorizontalAlignment.Right => ClientSize.Width - composerWidth,
            _ => (ClientSize.Width - composerWidth) / 2
        };
        // A half-width or floating pane can cover Save without covering the whole sheet.
        // Leave unrelated floating panes to the caret-only scroll logic.
        double footerHeight = composerWidth < 550 ? 116 : 72;
        bool docked = model.ShowLiveComposer
            ? overlap.Height > 0 && overlap.Right > left + 12 && overlap.Left < left + composerWidth - 12 &&
                overlap.Bottom > ClientSize.Height - footerHeight
            : centered;
        double inset = docked ? ClientSize.Height - overlap.Top : 0;
        model.Resize(ClientSize.Width, ClientSize.Height, docked, inset);
        if (model.ShowLiveKeyboardClose) PlaceKeyboardClose(overlap);
        LiveComposer.AvoidKeyboard(overlap, docked, ClientSize);
        StartupLoginPanel.AvoidKeyboard(overlap, centered, ClientSize);
        NoticePanel.AvoidKeyboard(overlap, centered, ClientSize);
    }

    private void PlaceKeyboardClose(Rect pane)
    {
        // Prefer a free lower corner beside the keyboard. If it spans the screen,
        // stay as low as possible on the chosen side in the strip above it.
        double width = KeyboardCloseEntry.Width, height = KeyboardCloseEntry.Height;
        double right = Math.Max(0, ClientSize.Width - width - 8);
        double low = Math.Max(0, ClientSize.Height - height - 8);
        double x = Model.DockLeft ? 8 : right;
        double y = low;
        if (pane.Intersects(new Rect(x, low, width, height)))
        {
            double other = Model.DockLeft ? right : 8;
            if (!pane.Intersects(new Rect(other, low, width, height))) x = other;
            else
            {
                y = Math.Max(0, pane.Top - height - 4);
                if (Model.ShowWindowChrome && y < 44 && !Model.DockLeft)
                    x = Math.Max(0, right - WindowActions.Bounds.Width);
            }
        }
        KeyboardCloseEntry.Margin = new Thickness(x, y, 0, 0);
    }

    private void PlaceDetailActions()
    {
        if (DataContext is not BoardViewModel model) return;
        var size = OverlayHost.Bounds.Size;
        bool compact = size.Height < 436 || size.Width < 680;
        int gap = compact ? 4 : 20;
        DetailOverlay.Margin = ReaderDock.Insets(size, DetailOverlay.MaxWidth, DetailOverlay.MaxHeight, gap, model.DockLeft);
        HistoryPanel.Margin = ReaderDock.Insets(size, 960, 680, gap, model.DockLeft);
        DetailHeader.Padding = compact ? new Thickness(12, 0) : new Thickness(22, 6);
        DetailReader.Padding = compact ? new Thickness(14, 6) : new Thickness(24, 18);
        DetailFooter.Padding = compact ? new Thickness(4, 2) : new Thickness(12, 6);
        DetailActions.Classes.Set("compact", compact);
        DetailEdit.Content = compact ? "修改" : "修改作业";
        DetailHistory.Content = compact ? "历史" : "历史版本";
        DetailReturn.Content = compact ? "返回" : "返回板面";
    }

    private void FinishMotionBeforeLayout()
    {
        LiveComposer.CancelBodyReveal();
        if (IsQuickEntryAnimating && DataContext is BoardViewModel model)
            SettleQuickEntryMotion(model.ShowLiveComposer);
        if (IsReadingOverlayAnimating)
            SettleReadingMotion(_boardOverlay != BoardOverlay.None);
    }

    private void PrepareOverlayTemplates()
    {
        bool BoardIsIdle() => IsVisible && BoardSurface.IsEffectivelyEnabled && !IsInputPaneVisiblyOpen &&
            _boardOverlay == BoardOverlay.None && DataContext is BoardViewModel { EntryOpen: false } &&
            !IsReadingOverlayAnimating && !IsQuickEntryAnimating;

        if (!BoardIsIdle()) return;
        // All three panels use the same scroll theme. Yield to input between template builds.
        DetailReader.ApplyTemplate();
        Dispatcher.UIThread.Post(() =>
        {
            if (!BoardIsIdle()) return;
            foreach (var bar in DetailReader.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>())
                bar.ApplyTemplate();
        }, DispatcherPriority.ApplicationIdle);
    }

    private void BoardOverlayOpening(object? sender, RoutedEventArgs args)
    {
        if (args.Source is not Button { Command: { } command } button || DataContext is not BoardViewModel model) return;
        if ((command == model.OpenCardCommand || command == model.OpenEntryCommand ||
            command == model.OpenBoardEditsCommand) && !model.EntryOpen)
            RememberQuickEntryOpener(button);
        if (command == model.OpenNoticesCommand || command == model.OpenNoticeFromBoardCommand ||
            command == model.OpenDetailCommand || command == model.OpenPreparationsCommand ||
            command == model.OpenHomeworkHistoryCommand)
            RememberBoardOverlayOpener(button);
    }

    internal void RememberBoardOverlayOpener(Button button)
    {
        if (_boardOverlay == BoardOverlay.None)
            _boardOverlayOpener = new(button, button.Command, button.CommandParameter)
            {
                Scope = Model.ReadingScope,
                Order = button.CommandParameter switch
                {
                    BoardCard => Model.AllCards.Select(c => c.RecordId).ToArray(),
                    SchoolNotice => Model.Notices.Select(n => n.Id).ToArray(),
                    _ => []
                }
            };
    }

    internal void RememberQuickEntryOpener(Button button) =>
        _entryCardOpener = new(button, button.Command, button.CommandParameter) { Scope = Model.ReadingScope };

    private void OnBoardOverlayChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(BoardViewModel.DockLeft))
        {
            FinishMotionBeforeLayout();
            PlaceDetailActions();
        }
        if (QuickEntryExit.Source is not null && (_entryExitScope != Model.ReadingScope ||
            Model.HasDetail || Model.HistoryOpen || Model.NoticeCenterOpen || Model.StartupLoginOpen))
            SettleQuickEntryMotion(false);
        if (_inputPaneScreenArea is not null &&
            (args.PropertyName is nameof(BoardViewModel.EntryOpen) or nameof(BoardViewModel.ComposerAlignment) or
                nameof(BoardViewModel.PickingExisting) || args.PropertyName == nameof(BoardViewModel.ShowLiveWriting) &&
                _lastComposerWidth != Model.LiveComposerWidth))
            ResizeContent();
        DiscardOutdatedReadingExit(args.PropertyName);
        if (args.PropertyName is nameof(BoardViewModel.AllCards) or nameof(BoardViewModel.BoardDateText))
            PruneReaderOffsets();
        if (args.PropertyName == nameof(BoardViewModel.Preparations) && !Model.IsReadingPreparations)
            _preparationAnchor = null;
        if (args.PropertyName == nameof(BoardViewModel.Detail))
            SyncDetailScroll();
        if (args.PropertyName is nameof(BoardViewModel.SelectedHistoryRow) or nameof(BoardViewModel.HistoryLoading))
            HistoryPanel.SyncReader(Model);
        if (args.PropertyName is nameof(BoardViewModel.HasDetail) or nameof(BoardViewModel.NoticeCenterOpen) or
            nameof(BoardViewModel.NoticeConnectionOpen) or nameof(BoardViewModel.NoticeDisconnectConfirmationOpen) or
            nameof(BoardViewModel.HistoryOpen) or nameof(BoardViewModel.StartupLoginOpen))
            UpdateBoardOverlayFocus();
    }

    private void ScrollAssignmentFromKeyboard(object? sender, KeyEventArgs args)
    {
        if (args.KeyModifiers != KeyModifiers.None) return;
        switch (args.Key)
        {
            case Key.Up: DetailReader.LineUp(); break;
            case Key.Down: DetailReader.LineDown(); break;
            case Key.Home: DetailReader.ScrollToHome(); break;
            case Key.End: DetailReader.ScrollToEnd(); break;
            default: return;
        }
        args.Handled = true;
    }

    private void ReadUpdatedFromStart(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (Model.IsReadingPreparations) ResetPreparationPosition();
        DetailReader.Focus();
        DetailReader.ScrollToHome();
        Model.AcknowledgeDetailUpdate();
    }

    private void PruneReaderOffsets()
    {
        if (_readerScope != Model.ReadingScope)
        {
            _readerScope = Model.ReadingScope;
            _detailPositions.Clear();
            ResetPreparationPosition();
        }
        _detailPositions.Retain(Model.AllCards.Select(c => c.RecordId));
    }

    private void SyncDetailScroll()
    {
        PruneReaderOffsets();
        // A real assignment can also have the ID "preparations". Even an empty list is a separate reader.
        bool list = Model.IsReadingPreparations;
        if (!list && Model.Detail is { } current && _boardOverlayOpener is { Item: BoardCard previous } opener &&
            opener.Scope == Model.ReadingScope && current.RecordId != previous.RecordId)
            _boardOverlayOpener = opener with { Item = current };
        _detailPositions.Switch(DetailReader, list ? null : Model.Detail?.RecordId);
        SyncPreparationPosition(list);
    }

    private void UpdateBoardOverlayFocus()
    {
        BoardOverlay next = Model switch
        {
            { StartupLoginOpen: true } => BoardOverlay.StartupLogin,
            { HistoryOpen: true } => BoardOverlay.History,
            { NoticeCenterOpen: true, NoticeDisconnectConfirmationOpen: true } => BoardOverlay.DisconnectConfirmation,
            { NoticeCenterOpen: true, NoticeConnectionOpen: true } => BoardOverlay.Connection,
            { NoticeCenterOpen: true } => BoardOverlay.Notices,
            { HasDetail: true } => BoardOverlay.Detail,
            _ => BoardOverlay.None
        };
        BoardOverlay previous = _boardOverlay;
        if (previous == next) return;
        _boardOverlay = next;
        UpdateReadingMotion(previous, next);
        if (previous is BoardOverlay.StartupLogin or BoardOverlay.Connection ||
            next is BoardOverlay.StartupLogin or BoardOverlay.Connection)
            Dispatcher.UIThread.Post(ResizeContent, DispatcherPriority.Loaded);
        OverlayOpener? opener = _boardOverlayOpener;
        if (next == BoardOverlay.None) _boardOverlayOpener = null;
        int version = ++_overlayFocusVersion;
        // A refresh can rebuild the original board button after closing its detail.
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _overlayFocusVersion || !IsVisible) return;
            if (Model.EntryOpen) return;
            if (next == BoardOverlay.None) RestoreBoardFocus(opener, previous);
            else FocusBoardOverlay(previous);
        }, next == BoardOverlay.None ? DispatcherPriority.ContextIdle : DispatcherPriority.Loaded);
    }

    private void FocusBoardOverlay(BoardOverlay previous = BoardOverlay.None)
    {
        switch (_boardOverlay)
        {
            case BoardOverlay.StartupLogin: StartupLoginPanel.FocusInitial(); break;
            case BoardOverlay.Detail:
                if (previous != BoardOverlay.History || !DetailHistory.IsEffectivelyVisible || !DetailHistory.Focus())
                    DetailReader.Focus();
                break;
            case BoardOverlay.History: HistoryPanel.FocusInitial(); break;
            case BoardOverlay.Connection: NoticePanel.FocusConnection(previous == BoardOverlay.DisconnectConfirmation); break;
            case BoardOverlay.DisconnectConfirmation: NoticePanel.FocusDisconnectConfirmation(); break;
            case BoardOverlay.Notices: NoticePanel.FocusNotices(previous == BoardOverlay.Connection); break;
        }
    }

    private void RevealReadingTarget(OverlayOpener? opener)
    {
        if (opener is { Item: BoardCard card } && opener.Scope == Model.ReadingScope &&
            opener.Command == Model.OpenDetailCommand)
            BoardSurface.GetVisualDescendants().OfType<AdaptiveHomeworkBoard>().FirstOrDefault()?.RevealCard(card.RecordId);
    }

    private void RestoreBoardFocus(OverlayOpener? opener, BoardOverlay previous)
    {
        bool Available(Button button) => button.IsEffectivelyVisible && button.IsEffectivelyEnabled &&
            button.Focusable && TopLevel.GetTopLevel(button) == this;
        bool fromPreparations = opener?.Command == Model.OpenPreparationsCommand;
        // School content belongs to its reading scope. The tools button survives disconnect.
        if (opener is not null && opener.Scope != Model.ReadingScope &&
            AutomationProperties.GetAutomationId(opener.Button) != "DockTools") opener = null;
        if (opener is { } source && Available(source.Button) && source.Button.Command == source.Command &&
            SameBoardItem(source.Item, source.Button.CommandParameter) && source.Button.Focus()) return;

        RevealReadingTarget(opener);
        Button[] buttons = BoardSurface.GetVisualDescendants().OfType<Button>().Where(Available).ToArray();
        // The list may have closed on midnight rollover, expiry or a resize that hid its badge.
        if (fromPreparations && buttons.FirstOrDefault(button =>
                AutomationProperties.GetAutomationId(button) == "DockTools")?.Focus() == true) return;
        if (opener is { Item: not null } candidate &&
            buttons.FirstOrDefault(button => button.Command == candidate.Command &&
                SameBoardItem(candidate.Item, button.CommandParameter))?.Focus() == true) return;

        if (opener is { Order.Length: > 0 } original)
        {
            string? Id(object? item) => item switch { BoardCard c => c.RecordId, SchoolNotice n => n.Id, _ => null };
            int anchor = Array.IndexOf(original.Order, Id(original.Item));
            var remaining = buttons.Where(b => b.Command == original.Command && Id(b.CommandParameter) is not null)
                .ToLookup(b => Id(b.CommandParameter));
            for (int distance = 1; anchor >= 0 && distance < original.Order.Length; distance++)
            {
                foreach (int i in new[] { anchor + distance, anchor - distance })
                    if (i >= 0 && i < original.Order.Length && remaining[original.Order[i]].FirstOrDefault()?.Focus() == true)
                        return;
            }
        }

        Button? fallback = previous switch
        {
            BoardOverlay.Detail => buttons.FirstOrDefault(button => button.Command == Model.OpenDetailCommand),
            BoardOverlay.History => buttons.FirstOrDefault(button => button.Command == Model.OpenHomeworkHistoryCommand),
            _ => buttons.FirstOrDefault(button => AutomationProperties.GetAutomationId(button) == "DockNotices") ??
                 buttons.FirstOrDefault(button => AutomationProperties.GetAutomationId(button) == "DockTools") ??
                 buttons.FirstOrDefault(button => button.Command == Model.OpenNoticesCommand)
        };
        (fallback ?? buttons.FirstOrDefault())?.Focus();
    }

    private static bool SameBoardItem(object? first, object? second) => (first, second) switch
    {
        (BoardCard left, BoardCard right) => left.SubjectId == right.SubjectId,
        (SchoolNotice left, SchoolNotice right) => left.Id == right.Id,
        _ => Equals(first, second)
    };

    private void HandleBoardOverlayKey(object? sender, KeyEventArgs args)
    {
        // A hardware Tab immediately after a touch must not summon the touch keyboard.
        _lastTouchPointerTicks = 0;
        var focused = FocusManager?.GetFocusedElement() as Control;
        bool IsComposing(TextBox editor) =>
            editor.GetVisualDescendants().OfType<TextPresenter>().Any(presenter => presenter.PreeditText is { Length: > 0 });

        if (DataContext is BoardViewModel { ShowLiveKeyboardClose: true })
        {
            if (focused is TextBox entryEditor && IsComposing(entryEditor)) return;
            if (args.Key == Key.Tab)
                args.Handled = ReferenceEquals(focused, KeyboardCloseEntry) || KeyboardCloseEntry.Focus();
            else if (args.Key != Key.Escape && focused?.GetVisualAncestors().Contains(LiveComposer) == true)
                args.Handled = true;
            return;
        }
        if (_boardOverlay == BoardOverlay.None) return;
        if (args.Key == Key.Escape && _boardOverlay == BoardOverlay.History)
        {
            Model.CloseHomeworkHistoryCommand.Execute(null);
            args.Handled = true;
            return;
        }
        if (args.Key == Key.Escape && _boardOverlay == BoardOverlay.Connection && focused is TextBox editor &&
            IsComposing(editor))
        {
            args.Handled = true;
            return;
        }

        if (args.Key != Key.Tab) return;
        Control surface = _boardOverlay switch
        {
            BoardOverlay.StartupLogin => StartupLoginPanel,
            BoardOverlay.Detail => DetailOverlay,
            BoardOverlay.History => HistoryPanel,
            _ => NoticePanel
        };
        if (focused is not null && focused.GetSelfAndVisualAncestors().Contains(surface)) return;
        FocusBoardOverlay();
        args.Handled = true;
    }

    private void CloseLiveComposerFromScrim(object? sender, PointerReleasedEventArgs args)
    {
        if (!Model.ShowLiveComposer || args.InitialPressMouseButton != MouseButton.Left) return;
        Model.CloseEntryCommand.Execute(null);
        args.Handled = true;
    }

    private void TitleBarPressed(object? sender, PointerPressedEventArgs args)
    {
        if (Model.IsStudyEdit || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (args.ClickCount == 2) ToggleMaximize();
        else BeginMoveDrag(args);
    }

    private void MinimizeClicked(object? sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;

    private void ToggleMaximizeClicked(object? sender, RoutedEventArgs args) => ToggleMaximize();

    private void CloseClicked(object? sender, RoutedEventArgs args) => Close();

    private void ToggleMaximize()
    {
        if (WindowState == WindowState.FullScreen) ToggleFullScreen();
        else WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void RefreshWindowButtons()
    {
        FinishMotionBeforeLayout();
        bool expanded = WindowState is WindowState.Maximized or WindowState.FullScreen;
        this.FindControl<Path>("MaximizeIcon")!.Data = Geometry.Parse(expanded
            ? "M3.5,1.1 H10.1 V7.6 M1,3.4 H7.6 V10 H1 Z"
            : "M0.7,0.7 H10.3 V10.3 H0.7 Z");
        if (DataContext is BoardViewModel model) model.SetFullScreen(WindowState == WindowState.FullScreen);
    }

    private void ToggleFullScreen()
    {
        if (Model.IsStudyEdit) return;
        if (WindowState == WindowState.FullScreen) WindowState = _beforeFullScreen;
        else { _beforeFullScreen = WindowState; WindowState = WindowState.FullScreen; }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not BoardViewModel model) return;
        if (e.Key == Key.F11 && model.StartupLoginOpen)
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F11)
        {
            ToggleFullScreen();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && model.Back()) e.Handled = true;
        else if (e.Key == Key.Escape && model.IsStudyEdit)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && WindowState == WindowState.FullScreen)
        {
            ToggleFullScreen();
            e.Handled = true;
        }
    }
}
