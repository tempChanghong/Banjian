using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using System.Globalization;
using Avalonia;
using Avalonia.Threading;
using Banjian.Core;

namespace Banjian;

internal abstract class ViewState : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Changed([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

internal sealed class EntryRow(Subject subject) : ViewState
{
    public Subject SubjectInfo { get; } = subject;
    public string Subject => SubjectInfo.Name;
    public string Name => $"{Subject} · {Scope}";
    public SchoolEntryChoice? LiveChoice { get; init; }
    public string LiveTargetKind => LiveChoice?.IsCourseGroup == true ? "走班" : "行政班";
    public SchoolEntryOperation? LiveOperation { get; private set; }
    public string Optional { get; private set; } = "";
    public string Bring { get; private set; } = "";
    public string BringDate { get; private set; } = "";
    public string DueAt { get; private set; } = "";
    public string Error => LiveOperation?.Error ?? "";
    public bool HasError => Error.Length > 0;
    public bool MayRetry { get; private set; }
    public string RetryLabel { get; private set; } = "";
    public string Scope => SubjectInfo.TargetName;
    public string Body { get; private set; } = "";
    public bool HasLiveDraft { get; private set; }
    public string DestinationStatus => LiveOperation is not null ? Status : HasLiveDraft ? "有草稿" : "";
    public bool HasBody => !string.IsNullOrWhiteSpace(Body);
    public bool IsSelected { get; private set; }
    public bool HasPending => LiveOperation?.State == SchoolEntryState.Pending;
    public string Status => LiveOperation?.State switch
    {
        SchoolEntryState.Saved => LiveOperation.Recovered ? "已发布 · 原编号已核对" : "已发布",
        SchoolEntryState.Pending => "待核实",
        SchoolEntryState.Unsent => "未发送",
        SchoolEntryState.Rejected => "未保存",
        _ => HasBody ? "草稿" : "未填写"
    };
    public string RequestDisplay => LiveOperation?.RequestId is { } id ? $"编号 {id:N}" : "";

    public void UpdateLive(SchoolEntryDraft? draft, bool selected, SchoolEntryOperation? operation = null, bool mayRetry = false, bool confirmRetry = false)
    {
        HasLiveDraft = operation is null && draft?.HasInput == true;
        Body = draft?.Body ?? "";
        Optional = draft?.Optional ?? "";
        Bring = draft?.Bring ?? "";
        BringDate = draft?.BringDate ?? "";
        DueAt = draft?.DueAt ?? "";
        IsSelected = selected;
        LiveOperation = operation;
        MayRetry = mayRetry;
        RetryLabel = confirmRetry ? $"确认重发{Subject}" : operation?.State == SchoolEntryState.Unsent ? $"发送{Subject}作业" : $"重发{Subject}作业";
        Changed("");
    }

    public void UpdateDraftText(SchoolEntryDraft draft)
    {
        Body = draft.Body;
        Optional = draft.Optional;
        Bring = draft.Bring;
        BringDate = draft.BringDate;
        DueAt = draft.DueAt;
    }
}

internal sealed partial class BoardViewModel : ViewState
{
    private enum Section { Board, BoardPicker, Editing }

    private readonly SchoolEntryPreview.LegacyDemo _legacyDemo = new([], []);
    private readonly bool _legacyDemoUnreadable;
    private readonly IReadOnlyList<BoardCard> _trialCards;
    private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly List<UiCommand> _commands = [];
    private Section _section;
    private string _editorText = "";
    private string _feedback = "";
    private double _width = 1500;
    private double _height = 900;
    private double _keyboardInset;
    private bool _keyboardOpen;
    private BoardLayout _layout = BoardLayout.Calculate(1500, 900, false, 0, false);
    private bool _fullScreen;
    private static readonly int[] SpreadColumns = [0, 1, 2, 2, 1, 0];
    private static readonly int[] LedgerColumns = [0, 0, 1, 1, 0, 1];

    public event Action? FullScreenRequested;
    internal event Action? LiveEntryClosingByUser;
    internal event Action? BoardReaderClosingByUser;

    public string ClassName => _studyClassName
        ?? (_noticeScreen is not null && _noticeScreen == _liveScreen ? _liveContext?.ClassName : null)
        ?? _noticeScreen?.Session?.ClassName ?? (_schoolNotices ? "学校大屏" : "高二 4 班");
    public string BoardDateText => FormatBoardDate(_boardDate);
    public string BoardDateDay => _schoolNotices ? "" : "30";
    public string BoardDateCaption => _schoolNotices ? "通知" : "11 月 · 周一";
    public string ActiveSubject => CardEditChoice?.Subject ?? _liveSelected?.Subject ?? "选择科目";
    public string SyncLabel => IsDesignBoard ? "04.1  ·  离线样片" : StartupLoginOpen ? "连接学校" :
        _entryPreview ? "录入预览" : _schoolNotices ? "学校作业板" : _legacyDemoUnreadable ? "旧本地记录暂不可读" : _liveWorkspace is null ? "本机草稿暂不可读" : "本机演示";

    public bool EntryOpen => _section != Section.Board;
    public bool Editing => _section == Section.Editing;
    public bool ShowLiveComposer => EntryOpen;
    public bool HasDetail => Detail is not null;
    public bool StudyDateInTitle => IsStudyEdit && _height < 360 && !StartupLoginOpen;
    public bool IsStudyEdit { get; private set; }
    internal void EnterStudyEdit()
    {
        IsStudyEdit = true;
        Changed(nameof(ShowBoardEditAction));
        Changed(nameof(IsStudyEdit));
        Changed(nameof(StudyDateInTitle));
        Changed(nameof(LiveComposerMaxHeight));
        Changed(nameof(LiveComposerCompact));
    }

    public bool ShowWindowChrome => !_fullScreen;
    public int BoardColumns => _layout.Columns;
    public bool IsThreeColumn => BoardColumns == 3;
    public bool IsTwoColumn => BoardColumns == 2;
    public bool IsSingleColumn => BoardColumns == 1;
    public double LiveComposerWidth => ComposerWidthFor(_width);
    internal double ComposerWidthFor(double width)
    {
        double normal = GetLiveComposerWidth(width);
        if (IsDesignBoard || IsStudyEdit) return Math.Max(normal, Math.Min(700, width - 8));
        if (_section == Section.BoardPicker) return Math.Min(600, Math.Max(normal, Math.Min(440, width - 16)));
        return ShowLiveComposer && (!ShowLiveWriting || PickingExisting) ? Math.Min(600, normal) : normal;
    }
    internal static double GetLiveComposerWidth(double windowWidth) => Math.Min(1120, windowWidth * .70);
    private double LiveComposerInset => _keyboardOpen ? _layout.KeyboardInset : 0;
    private double LiveComposerAvailableHeight => _height - (ShowWindowChrome ? 44 : 0) - LiveComposerInset;
    public double LiveComposerMaxHeight => Math.Max(1, LiveComposerAvailableHeight) *
        (LiveComposerInset > 0 || ((IsDesignBoard || IsStudyEdit) && _height < 450) ? 1 : .88);
    public bool LiveComposerCompact => (LiveComposerInset > 0 || IsDesignBoard || IsStudyEdit) && LiveComposerMaxHeight <= 340;
    public bool NarrowKeyboardFooter => LiveComposerWidth < 550 && LiveComposerMaxHeight < 160;
    public bool StackLiveFooter => LiveComposerWidth < 550 && LiveComposerMaxHeight >= 160;
    public bool ShowLiveKeyboardClose => ShowLiveComposer && LiveComposerInset > 0 && LiveComposerAvailableHeight < 82;
    public double LiveEditorMaxHeight => LiveComposerInset > 0 ? Math.Max(58, LiveComposerMaxHeight - 175) : double.PositiveInfinity;
    public double LiveEditorMinHeight => Math.Min(114, LiveEditorMaxHeight);
    public Avalonia.Controls.Primitives.ScrollBarVisibility LiveEditorVerticalScrollBarVisibility =>
        LiveComposerInset > 0 ? Avalonia.Controls.Primitives.ScrollBarVisibility.Auto :
            Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
    public Thickness LiveComposerMargin => new(0, 0, 0, LiveComposerInset);

    // Presentation only. Number before paging or filtering editable records, never by a slot on screen.
    private readonly Dictionary<string, int> _publicationNumbers = new(StringComparer.Ordinal);
    internal int PublicationNumber(BoardCard card) => _publicationNumbers.GetValueOrDefault(card.RecordId);

    public IReadOnlyList<BoardCard> AllCards
    {
        get;
        private set
        {
            field = value;
            _publicationNumbers.Clear();
            foreach (var rows in value.GroupBy(c => (c.Subject, c.Group)))
            {
                if (rows.Count() < 2) continue;
                int position = 0;
                foreach (var row in rows) _publicationNumbers[row.RecordId] = ++position;
            }
        }
    } = [];
    public IEnumerable<BoardCard> FirstColumn => CardsInColumn(SpreadColumns, 0);
    public IEnumerable<BoardCard> SecondColumn => CardsInColumn(SpreadColumns, 1);
    public IEnumerable<BoardCard> ThirdColumn => CardsInColumn(SpreadColumns, 2);
    public IEnumerable<BoardCard> LeftHalf => CardsInColumn(LedgerColumns, 0);
    public IEnumerable<BoardCard> RightHalf => CardsInColumn(LedgerColumns, 1);
    public BoardCard? Detail { get; private set; }
    public string EntryActionLabel => _liveContext is { SupportsPublication: false } ? "查原回执" : "录入作业";
    public string FullScreenLabel => _fullScreen ? "退出全屏" : "全屏";

    public string Feedback => _feedback;
    public bool HasFeedback => _feedback.Length > 0;

    public string EditorText
    {
        get => _editorText;
        set
        {
            value ??= "";
            if (string.Equals(_editorText, value, StringComparison.Ordinal) || !Editing) return;
            if (ReadSelectedLive() is { } draft) StageLive(draft with { Body = value });
        }
    }

    public ICommand OpenEntryCommand { get; }
    public ICommand ToggleBoardFullScreenCommand { get; }
    public ICommand CloseEntryCommand { get; }
    public ICommand OpenCardCommand { get; }
    public ICommand OpenPreparationsCommand { get; }
    public ICommand OpenDetailCommand { get; }
    public ICommand CloseDetailCommand { get; }

    public BoardViewModel(string profile, SchoolNoticeClient? noticeClient = null,
        IReadOnlyList<BoardCard>? trialCards = null)
        : this(profile, noticeClient, trialCards, TimeProvider.System)
    {
    }

    internal BoardViewModel(string profile, SchoolNoticeClient? noticeClient,
        IReadOnlyList<BoardCard>? trialCards, TimeProvider schoolClock, bool entryPreview = false,
        StartupSchoolContext? startup = null, DateOnly? studyDate = null)
    {
        _studyDate = studyDate;
        _startup = startup;
        _schoolClock = schoolClock;
        _noticeRefresh = new NoticeRefreshSchedule(schoolClock);
        _boardDisplayPreferences = new(profile);
        _entryPreview = entryPreview;
        _trialCards = trialCards ?? TrialBoard.Cards;
        if (!entryPreview)
        {
            try { _legacyDemo = SchoolEntryPreview.ReadLegacyDemo(profile); }
            catch (Exception error) when (IsStorageError(error)) { _legacyDemoUnreadable = true; }
        }
        _draftTimer.Tick += (_, _) => FlushDrafts();

        OpenEntryCommand = Command(_ => OpenEntry(), _ => !PreviewReadOnly && !EntryOpen && !NoticeCenterOpen && !HistoryOpen && ShowEntryAction &&
            (_schoolNotices || _entryPreview || _boardDate == TrialBoard.Scope.Date));
        ToggleBoardFullScreenCommand = Command(_ => FullScreenRequested?.Invoke());
        CloseEntryCommand = Command(_ => DismissLiveComposer(), _ => EntryOpen);
        OpenCardCommand = Command(value => OpenBoardCard((BoardCard)value!), value => !PreviewReadOnly && !HistoryOpen && value is BoardCard);
        OpenPreparationsCommand = Command(_ => OpenDetail(PreparationDetail), _ => !HistoryOpen && ShowPreparations);
        OpenDetailCommand = Command(OpenDetail, value => !HistoryOpen && value is BoardCard card &&
            (!_schoolNotices || ReferenceEquals(card, PreparationDetail) || AllCards.Contains(card)));
        CloseDetailCommand = Command(_ => CloseDetail());
        InitializeExistingEdits();
        InitializeBoardPresentation();
        InitializeHomeworkHistory();
        InitializeNotices(profile, noticeClient);
        InitializeLiveEntry(profile);
        UpdateBoard();
        UpdateLiveEntry();
    }

    public void Resize(double width, double height, bool keyboardOpen, double keyboardInset)
    {
        if (width <= 0 || height <= 0) return;
        if (_width == width && _height == height && _keyboardOpen == keyboardOpen && _keyboardInset == keyboardInset) return;
        _width = width;
        _height = height;
        Changed(nameof(StudyDateInTitle));
        _keyboardOpen = keyboardOpen;
        _keyboardInset = keyboardInset;
        UpdateLayout();
    }

    public bool FlushDrafts()
    {
        _draftTimer.Stop();
        return FlushLiveDrafts();
    }

    public void SetFullScreen(bool value)
    {
        _fullScreen = value;
        Changed(nameof(FullScreenLabel));
        Changed(nameof(ShowWindowChrome));
        Changed(nameof(LiveComposerMaxHeight));
        Changed(nameof(LiveComposerCompact));
        Changed(nameof(StackLiveFooter));
        Changed(nameof(NarrowKeyboardFooter));
        Changed(nameof(ShowExistingAction));
        Changed(nameof(ShowBoardEditAction));
        Changed(nameof(LiveFooterDestination));
        Changed(nameof(ShowLiveKeyboardClose));
        Changed(nameof(CanPublishLive));
        Changed(nameof(LiveEditorMinHeight));
        Changed(nameof(LiveEditorMaxHeight));
        Changed(nameof(LiveEditorVerticalScrollBarVisibility));
    }

    public bool Back()
    {
        if (StartupLoginOpen)
        {
            if (!StartupLoginBusy) return CollapseStartupServerForBack();
            CancelStartupLogin();
            return true;
        }
        if (HistoryOpen) { CloseHomeworkHistory(byUser: true); return true; }
        if (NoticeCenterOpen && NoticeDisconnectConfirmationOpen) { SetNoticeDisconnectConfirmation(false); return true; }
        if (NoticeCenterOpen && NoticeConnectionOpen) { CloseNoticeConnection(); return true; }
        if (NoticeCenterOpen) { CloseNotices(); return true; }
        if (HasDetail) { CloseDetail(); return true; }
        if (!EntryOpen) return false;
        DismissLiveComposer();
        return true;
    }

    private void OpenEntry()
    {
        ClearDetail();
        SchoolEditFocusPublicationId = null;
        SetLiveSaveNotice("");
        ChangeSection(Section.Editing);
        _ = RefreshLiveContextAsync();
    }

    private void DismissLiveComposer()
    {
        if (TrashOpen) { DismissTrash(); return; }
        if (ShowLocalReview)
        {
            if (HasLiveJob) return;
            _comparison = null;
            SetFeedback("");
            UpdateLiveEntry();
        }
        else if (PickingExisting) LeaveExistingPicker(byUser: true);
        else if (SchoolEditDiscardConfirmationOpen) SetSchoolEditDiscardConfirmation(false);
        else CloseEntry();
    }

    private void CloseEntry()
    {
        if (!FlushDrafts()) return;
        ResetTrash();
        _choosingDestination = false;
        if (!IsEditingBoardCard) _lastClosedLiveDraft = HasSelectedLiveDraft ? EditableLiveSelection : null;
        _confirmRetry = null;
        LiveEntryClosingByUser?.Invoke();
        _localCardEdit = null;
        ResetSchoolCardEditor();
        ChangeSection(Section.Board);
        UpdateLiveDate();
        if (_schoolNotices) UpdateBoard();
    }

    private void CloseDetail()
    {
        if (HasDetail) BoardReaderClosingByUser?.Invoke();
        ClearDetail();
    }

    public bool DetailUpdated { get; private set; }
    public string DetailUpdateLabel { get; private set; } = "";

    internal void AcknowledgeDetailUpdate()
    {
        if (!DetailUpdated) return;
        DetailUpdated = false;
        Changed(nameof(DetailUpdated));
    }

    private void OpenDetail(object? value)
    {
        AcknowledgeDetailUpdate();
        _readingPreparations = ReferenceEquals(value, PreparationDetail) && value is not null;
        Detail = value as BoardCard;
        UpdateReadingSteps();
        Changed(nameof(ShowDetailHistory));
        Changed(nameof(ShowDetailEdit));
        Changed(nameof(DetailReadOnlyReason));
        Changed(nameof(ShowWaitingActions));
        Changed(nameof(Detail));
        Changed(nameof(HasDetail));
    }

    private void ClearDetail()
    {
        AcknowledgeDetailUpdate();
        _readingPreparations = false;
        Detail = null;
        Changed(nameof(ShowWaitingActions));
        UpdateReadingSteps();
        Changed(nameof(ShowDetailHistory));
        Changed(nameof(ShowDetailEdit));
        Changed(nameof(Detail));
        Changed(nameof(HasDetail));
    }

    private long _entrySession;

    private void ChangeSection(Section section)
    {
        // A reopened editor may have exactly the same workspace, subject and target.
        _entrySession++;
        _comparison = null;
        if (section == Section.Board)
        {
            _requestedTemporarySubject = null;
            _showAllTemporary = false;
        }
        _section = section;
        SetPickingExisting(section == Section.BoardPicker);
        Changed(nameof(PickerReturnLabel));
        RefreshEditOptions();
        Changed(nameof(EntryOpen));
        Changed(nameof(Editing));
        Changed(nameof(ShowLiveComposer));
        Changed(nameof(ShowLiveSaveNotice));
        UpdateLayout();
        UpdateLiveEntry();
    }

    private void UpdateBoard()
    {
        UpdateHomeworkHistoryAvailability();
        IReadOnlyList<BoardCard> cards = _schoolNotices
            ? SchoolAndLocalCards()
            : _boardDate == TrialBoard.Scope.Date ? BuildTrialCards() : [];
        RefreshPreparations(cards);
        if (AllCards.SequenceEqual(cards))
        {
            RefreshEditOptions();
            if (PickingExisting && _pickerScope != ReadingScope) LeaveExistingPicker();
            GuardHomeworkHistoryScope();
            return;
        }
        bool emptyChanged = (AllCards.Count == 0) != (cards.Count == 0);
        AllCards = cards;
        RefreshEditOptions();
        if (_schoolNotices && emptyChanged) NotifyBoardSync();
        GuardHomeworkHistoryScope();
        if (!_readingPreparations && Detail is { } previous)
        {
            RefreshReader(cards.FirstOrDefault(card => card.SubjectId == previous.SubjectId));
        }
        UpdateReadingSteps();
        foreach (string property in new[] { nameof(AllCards), nameof(FirstColumn), nameof(SecondColumn),
            nameof(ThirdColumn), nameof(LeftHalf), nameof(RightHalf) })
            Changed(property);
    }

    private void RefreshReader(BoardCard? refreshed)
    {
        if (Detail == refreshed) return;
        bool deadlineChanged = Detail?.Deadline != refreshed?.Deadline;
        Detail = refreshed;
        if (refreshed is null)
        {
            _readingPreparations = false;
            AcknowledgeDetailUpdate();
        }
        else if (_schoolNotices)
        {
            string message = deadlineChanged
                ? string.IsNullOrWhiteSpace(refreshed.Deadline) ? "截止已取消 · 从头查看" : $"截止改为 {refreshed.Deadline} · 从头查看"
                : "已更新 · 从头查看";
            if (DetailUpdateLabel != message)
            {
                DetailUpdateLabel = message;
                Changed(nameof(DetailUpdateLabel));
            }
            if (!DetailUpdated)
            {
                DetailUpdated = true;
                Changed(nameof(DetailUpdated));
            }
        }
        UpdateReadingSteps();
        Changed(nameof(ShowDetailHistory));
        Changed(nameof(ShowDetailEdit));
        Changed(nameof(DetailReadOnlyReason));
        Changed(nameof(ShowWaitingActions));
        Changed(nameof(Detail));
        if (refreshed is null) Changed(nameof(HasDetail));
    }

    private static BoardCard SchoolCard(SchoolAssignment item) => new(item.Id, item.Subject, item.Title, item.Content,
        item.DueAt is { } due ? due.ToOffset(TimeSpan.FromHours(8)).ToString("M 月 d 日 HH:mm", CultureInfo.InvariantCulture) : "",
        item.CourseGroups, item.Optional, item.Bring, item.Submission,
        item.BringDate?.ToString("M 月 d 日", CultureInfo.InvariantCulture) ?? "", item.Correction)
    {
        SchoolRevision = item.Publication?.Revision, CourseId = item.SubjectId, DueAt = item.DueAt,
        SchoolTargetId = item.Publication?.WorkspaceIds is [var target] ? target : null,
        SchoolBringDate = item.BringDate, NoHomework = item.NoHomework, ConflictingHomework = item.ConflictingHomework
    };

    private BoardCard[] BuildTrialCards()
    {
        LoadLocalCardEdits();
        BoardCard[] cards = _trialCards.Select(card =>
        {
            var entries = _legacyDemo.Publications.Where(item => item.Entry.SubjectId == card.SubjectId)
                .Select(item => item.Entry.Text).ToArray();
            var current = entries.Length == 0 ? card : card with { Body = card.Body + "\n\n" + string.Join("\n\n", entries) };
            return ApplyLocalCardEdit(current);
        }).ToArray();
        return cards;
    }

    private IEnumerable<BoardCard> CardsInColumn(int[] layout, int column) =>
        AllCards.Where((_, index) => layout[index % layout.Length] == column);

    private void UpdateLayout()
    {
        _layout = BoardLayout.Calculate(_width, _height, false, _keyboardInset, _keyboardOpen);
        if (PickingExisting && LiveComposerCompact) LeaveExistingPicker();
        Changed(nameof(ShowBoardEditAction));
        foreach (string property in new[] { nameof(BoardColumns), nameof(IsThreeColumn), nameof(IsTwoColumn), nameof(IsSingleColumn),
            nameof(LiveComposerMargin), nameof(LiveComposerWidth),
            nameof(LiveComposerMaxHeight), nameof(LiveComposerCompact), nameof(StackLiveFooter), nameof(NarrowKeyboardFooter), nameof(ShowExistingAction), nameof(LiveFooterDestination), nameof(ShowLiveKeyboardClose), nameof(CanPublishLive),
            nameof(LiveEditorMinHeight), nameof(LiveEditorMaxHeight), nameof(LiveEditorVerticalScrollBarVisibility),
            nameof(LiveSubjectColumns), nameof(LiveTargetColumns), nameof(LiveWordColumns) })
            Changed(property);
        RaiseCommandStates();
    }

    private void SetFeedback(string message)
    {
        _feedback = message;
        Changed(nameof(Feedback));
        Changed(nameof(LiveFooterDestination));
        Changed(nameof(LiveFooterStatus));
        Changed(nameof(HasFeedback));
        Changed(nameof(ShowLiveChooseTargetHint));
        Changed(nameof(ShowLiveFooterStatus));
    }

    private bool RunLocal(Action action, bool clearFeedback = true)
    {
        try
        {
            if (clearFeedback || _feedback.StartsWith("本机记录未能保存", StringComparison.Ordinal))
                SetFeedback("");
            action();
            return true;
        }
        catch (Exception error) when (IsStorageError(error))
        {
            SetFeedback("本机记录未能保存或核对。编辑内容与待核实操作已保留。");
            return false;
        }
    }

    private static bool IsStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException;

    private UiCommand Command(Action<object?> invoke, Predicate<object?>? available = null)
    {
        var command = new UiCommand(invoke, available);
        _commands.Add(command);
        return command;
    }

    private void RaiseCommandStates()
    {
        foreach (UiCommand command in _commands) command.Notify();
    }

    private sealed class UiCommand(Action<object?> invoke, Predicate<object?>? available) : ICommand
    {
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => available?.Invoke(parameter) != false;
        public void Execute(object? parameter)
        {
            if (CanExecute(parameter)) invoke(parameter);
        }
        public void Notify() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
