using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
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
    public bool HasOptional => Optional.Length > 0;
    public bool HasBring => Bring.Length > 0;
    public bool HasRequest => LiveOperation is not null || HasPending;
    public string Name => $"{Subject} · {Scope}";
    public SchoolEntryChoice? LiveChoice { get; init; }
    public SchoolEntryOperation? LiveOperation { get; private set; }
    public string Optional { get; private set; } = "";
    public string Bring { get; private set; } = "";
    public string BringDate { get; private set; } = "";
    public string BringSummary => Bring.Length == 0 ? "" : $"{Bring} · {BringDate}";
    public string Error => LiveOperation?.Error ?? "";
    public bool HasError => Error.Length > 0;
    public bool MayRetry { get; private set; }
    public string RetryLabel { get; private set; } = "";
    public string Scope => SubjectInfo.TargetName;
    public string Body { get; private set; } = "";
    public string Summary => string.IsNullOrWhiteSpace(Body) ? "未填写" : Body;
    public bool HasBody => !string.IsNullOrWhiteSpace(Body);
    public bool IsSelected { get; private set; }
    public Publication? Receipt { get; private set; }
    public bool HasPending => LiveOperation?.State == SchoolEntryState.Pending || Receipt is { Confirmed: false };
    public string Status => LiveOperation?.State switch
    {
        SchoolEntryState.Saved => LiveOperation.Recovered ? "已保存 · 原编号已核对" : "已保存 · 待教师确认",
        SchoolEntryState.Pending => "待核实",
        SchoolEntryState.Unsent => "未发送",
        SchoolEntryState.Rejected => "未保存",
        _ => Receipt switch { { Confirmed: true } => "已保存", not null => "待核实", _ => HasBody ? "草稿" : "未填写" }
    };
    public string RequestDisplay => (LiveOperation?.RequestId ?? Receipt?.RequestId) is { } id ? $"编号 {id:N}" : "";

    public void UpdateLive(SchoolEntryDraft? draft, bool selected, SchoolEntryOperation? operation = null, bool mayRetry = false, bool confirmRetry = false)
    {
        Body = draft?.Body ?? "";
        Optional = draft?.Optional ?? "";
        Bring = draft?.Bring ?? "";
        BringDate = draft?.BringDate ?? "";
        IsSelected = selected;
        LiveOperation = operation;
        MayRetry = mayRetry;
        RetryLabel = confirmRetry ? "确认发送原作业" : operation?.State == SchoolEntryState.Unsent ? "发送这笔" : "再次发送这笔";
        Changed("");
    }

    public void Update(string body, bool selected, Publication? receipt)
    {
        Body = body;
        IsSelected = selected;
        Receipt = receipt;
        Changed("");
    }
}

internal sealed partial class BoardViewModel : ViewState
{
    private enum Section { Board, Editing, Review, Results }

    private readonly HomeworkWorkspace? _workspace;
    private readonly IReadOnlyList<BoardCard> _trialCards;
    private readonly DispatcherTimer _draftTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly List<UiCommand> _commands = [];
    private Section _section;
    private EntryRow _active;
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

    public event Action? EditFocusRequested;
    public event Action? FullScreenRequested;

    public string ClassName => _noticeScreen?.Session?.ClassName ?? (_schoolNotices ? "学校大屏" : "高二 4 班");
    public string BoardDateText => FormatBoardDate(_boardDate);
    public string BoardDateDay => _schoolNotices ? "" : "30";
    public string BoardDateCaption => _schoolNotices ? "通知" : "11 月 · 周一";
    public string ScopeLabel => $"{ClassName} · {BoardDateText}";
    public string TargetLabel => ShowLiveEntry ? LiveTargetLabel : _active.SubjectInfo.TargetId == "class-4" ? $"行政班 · {_active.Scope}" : $"走班 · {_active.Scope}";
    public string ActiveSubject => ShowLiveEntry ? _liveSelected?.Subject ?? "选择科目" : _active.Subject;
    public string SyncLabel => _entryPreview ? "录入预览" : _schoolNotices ? "学校作业板" : _workspace is null ? "本机记录暂不可读" : "本地演示";

    public bool EntryOpen => _section != Section.Board;
    public bool Editing => _section == Section.Editing;
    public bool Reviewing => _section == Section.Review;
    public bool ShowingResults => _section == Section.Results;
    public bool ShowDemoEditor => EntryOpen && ShowDemoEntry;
    public bool ShowLiveComposer => Editing && ShowLiveEntry;
    public bool HasDetail => Detail is not null;
    public bool ShowWindowChrome => !_fullScreen;
    public int BoardColumns => _layout.Columns;
    public bool IsThreeColumn => BoardColumns == 3;
    public bool IsTwoColumn => BoardColumns == 2;
    public bool IsSingleColumn => BoardColumns == 1;
    public Thickness EntryMargin => _keyboardOpen ? new(14, 8) : new(26, 18);
    public double LiveComposerWidth => Math.Min(1120, _width * .70);
    private double LiveComposerInset => _keyboardOpen ? _layout.KeyboardInset : 0;
    public double LiveComposerMaxHeight => Math.Max(1,
        _height - (ShowWindowChrome ? 44 : 0) - LiveComposerInset) * (LiveComposerInset > 0 ? 1 : .88);
    public bool LiveComposerCompact => LiveComposerInset > 0 && LiveComposerMaxHeight <= 340;
    public double LiveEditorMaxHeight => LiveComposerInset > 0 ? Math.Max(58, LiveComposerMaxHeight - 175) : double.PositiveInfinity;
    public double LiveEditorMinHeight => Math.Min(114, LiveEditorMaxHeight);
    public Thickness LiveComposerMargin => new(0, 0, 0, LiveComposerInset);
    public Thickness KeyboardPadding => new(0, 0, 0, EntryOpen && !ShowLiveEntry ? _layout.KeyboardInset : 0);

    public IReadOnlyList<BoardCard> AllCards { get; private set; } = [];
    public IEnumerable<BoardCard> FirstColumn => CardsInColumn(SpreadColumns, 0);
    public IEnumerable<BoardCard> SecondColumn => CardsInColumn(SpreadColumns, 1);
    public IEnumerable<BoardCard> ThirdColumn => CardsInColumn(SpreadColumns, 2);
    public IEnumerable<BoardCard> LeftHalf => CardsInColumn(LedgerColumns, 0);
    public IEnumerable<BoardCard> RightHalf => CardsInColumn(LedgerColumns, 1);
    public BoardCard? Detail { get; private set; }
    private readonly IReadOnlyList<EntryRow> _trialRows;
    public IReadOnlyList<EntryRow> EntryRows => ShowLiveEntry ? LiveChoices : _trialRows;
    public IEnumerable<EntryRow> ReviewRows => EntryRows;
    public IEnumerable<EntryRow> ResultRows => _trialRows.Where(row => row.Receipt is not null).OrderByDescending(row => row.HasPending);
    public string EntryActionLabel => !ShowLiveEntry && _workspace?.ShowResults == true ? "查看提交结果" : "录入作业";
    public string FullScreenLabel => _fullScreen ? "退出全屏" : "全屏";
    public bool CanReview => !ShowLiveEntry && _workspace?.Drafts.Count > 0;
    public bool CanSubmit => Reviewing && CanReview;
    public bool HasPendingRows => _workspace?.HasPending == true;
    public int SubmittedCount => _workspace?.CurrentResults.Count(item => item.Confirmed) ?? 0;
    public string ResultSummary
    {
        get
        {
            int pending = _workspace?.CurrentResults.Count(item => !item.Confirmed) ?? 0;
            return pending > 0 ? $"已保存 {SubmittedCount} 科 · {pending} 科待核实" : $"已保存 {SubmittedCount} 科";
        }
    }

    public string Feedback => _feedback;
    public bool HasFeedback => _feedback.Length > 0;

    public string EditorText
    {
        get => _editorText;
        set
        {
            value ??= "";
            if (string.Equals(_editorText, value, StringComparison.Ordinal) || !Editing) return;
            if (ShowLiveEntry)
            {
                if (ReadSelectedLive() is { } draft) StageLive(draft with { Body = value });
                return;
            }
            _editorText = value;
            _workspace!.StageText(_active.SubjectInfo.Id, value);
            _active.Update(value, true, null);
            _draftTimer.Stop();
            _draftTimer.Start();
            Changed();
            Changed(nameof(CanReview));
            RaiseCommandStates();
        }
    }

    public ICommand OpenEntryCommand { get; }
    public ICommand ToggleBoardFullScreenCommand { get; }
    public ICommand CloseEntryCommand { get; }
    public ICommand OpenDetailCommand { get; }
    public ICommand CloseDetailCommand { get; }
    public ICommand SelectSubjectCommand { get; }
    public ICommand ReviewCommand { get; }
    public ICommand ReturnToEditCommand { get; }
    public ICommand SubmitCommand { get; }
    public ICommand VerifyCommand { get; }
    public ICommand FinishCommand { get; }

    public BoardViewModel(string profile, SchoolNoticeClient? noticeClient = null,
        IReadOnlyList<BoardCard>? trialCards = null)
        : this(profile, noticeClient, trialCards, TimeProvider.System)
    {
    }

    internal BoardViewModel(string profile, SchoolNoticeClient? noticeClient,
        IReadOnlyList<BoardCard>? trialCards, TimeProvider schoolClock, bool entryPreview = false)
    {
        _schoolClock = schoolClock;
        _entryPreview = entryPreview;
        _trialCards = trialCards ?? TrialBoard.Cards;
        _trialRows = TrialBoard.Subjects.Select(subject => new EntryRow(subject)).ToArray();
        _active = _trialRows[0];
        try { _workspace = new(profile, TrialBoard.Scope, TrialBoard.Subjects, new TrialTransport(profile)); }
        catch (Exception error) when (IsStorageError(error))
        {
            _feedback = "无法读取本机记录。原文件已保留，恢复后请重新打开。";
        }
        _draftTimer.Tick += (_, _) => FlushDrafts();

        OpenEntryCommand = Command(_ => OpenEntry(), _ => !EntryOpen && !NoticeCenterOpen && (ShowLiveEntry ? ShowEntryAction : _boardDate == TrialBoard.Scope.Date && _workspace is not null));
        ToggleBoardFullScreenCommand = Command(_ => FullScreenRequested?.Invoke());
        CloseEntryCommand = Command(_ => CloseEntry(), _ => EntryOpen);
        OpenDetailCommand = Command(value =>
        {
            Detail = value as BoardCard;
            Changed(nameof(Detail));
            Changed(nameof(HasDetail));
        }, value => value is BoardCard);
        CloseDetailCommand = Command(_ => ClearDetail());
        SelectSubjectCommand = Command(value =>
        {
            if (value is EntryRow row && row != _active && FlushDrafts())
            {
                _active = row;
                UpdateEntry();
                EditFocusRequested?.Invoke();
            }
        }, value => Editing && value is EntryRow);
        ReviewCommand = Command(_ =>
        {
            if (FlushDrafts()) ChangeSection(Section.Review);
        }, _ => Editing && CanReview);
        ReturnToEditCommand = Command(_ => ChangeSection(Section.Editing), _ => Reviewing);
        SubmitCommand = Command(_ => Submit(), _ => CanSubmit);
        VerifyCommand = Command(value => Verify((EntryRow)value!), _ => ShowingResults);
        FinishCommand = Command(_ =>
        {
            if (RunLocal(() => _workspace!.Finish())) ChangeSection(Section.Board);
        }, _ => ShowingResults && !HasPendingRows);

        InitializeBoardPresentation();
        InitializeNotices(profile, noticeClient);
        InitializeLiveEntry(profile);
        UpdateBoard();
        UpdateEntry();
    }

    public void Resize(double width, double height, bool keyboardOpen, double keyboardInset)
    {
        if (width <= 0 || height <= 0) return;
        _width = width;
        _height = height;
        _keyboardOpen = keyboardOpen;
        _keyboardInset = keyboardInset;
        UpdateLayout();
    }

    public bool FlushDrafts()
    {
        _draftTimer.Stop();
        if (ShowLiveEntry || _liveWorkspace is not null) return FlushLiveDrafts();
        return _workspace is null || RunLocal(() => _workspace.FlushDrafts(), clearFeedback: false);
    }

    public void SetFullScreen(bool value)
    {
        _fullScreen = value;
        Changed(nameof(FullScreenLabel));
        Changed(nameof(ShowWindowChrome));
        Changed(nameof(LiveComposerMaxHeight));
        Changed(nameof(LiveComposerCompact));
        Changed(nameof(LiveEditorMinHeight));
        Changed(nameof(LiveEditorMaxHeight));
    }

    public bool Back()
    {
        if (NoticeCenterOpen && NoticeConnectionOpen) { CloseNoticeConnection(); return true; }
        if (NoticeCenterOpen) { CloseNotices(); return true; }
        if (HasDetail) { ClearDetail(); return true; }
        if (!EntryOpen) return false;
        CloseEntry();
        return true;
    }

    private void OpenEntry()
    {
        ClearDetail();
        if (ShowLiveEntry)
        {
            SetLiveSaveNotice("");
            ChangeSection(Section.Editing);
            _ = RefreshLiveContextAsync();
        }
        else ChangeSection(_workspace!.ShowResults ? Section.Results : Section.Editing);
    }

    private void CloseEntry()
    {
        if (!FlushDrafts()) return;
        if (ShowLiveEntry)
            _lastClosedLiveDraft = HasSelectedLiveDraft ? EditableLiveSelection : null;
        _confirmRetry = null;
        ChangeSection(Section.Board);
        if (ShowLiveEntry) UpdateLiveDate();
    }

    private void ClearDetail()
    {
        Detail = null;
        Changed(nameof(Detail));
        Changed(nameof(HasDetail));
    }

    private void ChangeSection(Section section)
    {
        _section = section;
        Changed(nameof(EntryOpen));
        Changed(nameof(Editing));
        Changed(nameof(ShowDemoEditor));
        Changed(nameof(ShowLiveComposer));
        Changed(nameof(ShowLiveSaveNotice));
        Changed(nameof(Reviewing));
        Changed(nameof(ShowingResults));
        UpdateLayout();
        UpdateEntry();
        if (Editing && !ShowLiveEntry) EditFocusRequested?.Invoke();
    }

    private void Submit()
    {
        RunLocal(() => _workspace!.Submit());
        if (_workspace!.ShowResults) ChangeSection(Section.Results);
        UpdateBoard();
    }

    private void Verify(EntryRow row)
    {
        Guid requestId = row.Receipt!.RequestId;
        if (RunLocal(() =>
        {
            if (!_workspace!.Verify(requestId)) SetFeedback("暂未查到原操作结果，这科仍待核实。");
        }, clearFeedback: false))
        {
            if (!_workspace!.CurrentResults.Any(item => item.RequestId == requestId && !item.Confirmed)) SetFeedback("");
            UpdateEntry();
            UpdateBoard();
        }
    }

    private void UpdateBoard()
    {
        IReadOnlyList<BoardCard> cards = _schoolNotices
            ? (_noticeSnapshot is { } snapshot && snapshot.Date == _boardDate
                ? snapshot.Assignments.Select(SchoolCard).ToArray() : [])
            : _boardDate == TrialBoard.Scope.Date ? BuildTrialCards() : [];
        if (AllCards.SequenceEqual(cards)) return;
        AllCards = cards;
        if (Detail is { } previous)
        {
            Detail = cards.FirstOrDefault(card => card.SubjectId == previous.SubjectId);
            Changed(nameof(Detail));
            Changed(nameof(HasDetail));
        }
        foreach (string property in new[] { nameof(AllCards), nameof(FirstColumn), nameof(SecondColumn),
            nameof(ThirdColumn), nameof(LeftHalf), nameof(RightHalf) })
            Changed(property);
    }

    private static BoardCard SchoolCard(SchoolAssignment item) => new(item.Id, item.Subject, item.Title, item.Content,
        item.DueAt is { } due ? due.ToOffset(TimeSpan.FromHours(8)).ToString("M 月 d 日 HH:mm", CultureInfo.InvariantCulture) : "",
        item.CourseGroups, item.Optional, item.Bring, item.Submission,
        item.BringDate?.ToString("M 月 d 日", CultureInfo.InvariantCulture) ?? "");

    private BoardCard[] BuildTrialCards()
    {
        var current = _workspace?.Publications.Where(item => item.Confirmed).ToList() ?? [];
        BoardCard[] cards = _trialCards.Select(card =>
        {
            var entries = current.Where(item => item.Entry.SubjectId == card.SubjectId)
                .Select(item => item.Entry.Text).ToArray();
            return entries.Length == 0 ? card : card with { Body = card.Body + "\n\n" + string.Join("\n\n", entries) };
        }).ToArray();
        return cards;
    }

    private IEnumerable<BoardCard> CardsInColumn(int[] layout, int column) =>
        AllCards.Where((_, index) => layout[index % layout.Length] == column);

    private void UpdateEntry()
    {
        if (ShowLiveEntry) { UpdateLiveEntry(); return; }
        foreach (EntryRow item in _trialRows)
        {
            var receipt = ShowingResults ? _workspace?.CurrentResults.SingleOrDefault(result =>
                result.Entry.SubjectId == item.SubjectInfo.Id) : null;
            string body = receipt?.Entry.Text ?? _workspace?.Drafts.SingleOrDefault(draft =>
                draft.SubjectId == item.SubjectInfo.Id)?.Text ?? "";
            item.Update(body, item == _active, receipt);
        }
        _editorText = _active.Body;
        foreach (string property in new[] { nameof(EditorText), nameof(ActiveSubject), nameof(TargetLabel),
            nameof(CanSubmit), nameof(CanReview), nameof(HasPendingRows), nameof(SubmittedCount), nameof(ResultSummary),
            nameof(ResultRows), nameof(EntryActionLabel) })
            Changed(property);
        RaiseCommandStates();
    }

    private void UpdateLayout()
    {
        _layout = BoardLayout.Calculate(_width, _height, false, _keyboardInset, _keyboardOpen);
        foreach (string property in new[] { nameof(BoardColumns), nameof(IsThreeColumn), nameof(IsTwoColumn), nameof(IsSingleColumn),
            nameof(EntryMargin), nameof(KeyboardPadding), nameof(LiveComposerMargin), nameof(LiveComposerWidth),
            nameof(LiveComposerMaxHeight), nameof(LiveComposerCompact), nameof(LiveEditorMinHeight), nameof(LiveEditorMaxHeight),
            nameof(LiveSubjectColumns), nameof(LiveTargetColumns) })
            Changed(property);
        RaiseCommandStates();
    }

    private void SetFeedback(string message)
    {
        _feedback = message;
        Changed(nameof(Feedback));
        Changed(nameof(LiveFooterStatus));
        Changed(nameof(HasFeedback));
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
