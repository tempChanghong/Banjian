using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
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
    public string Scope => SubjectInfo.TargetName;
    public string Body { get; private set; } = "";
    public string Summary => string.IsNullOrWhiteSpace(Body) ? "未填写" : Body;
    public bool HasBody => !string.IsNullOrWhiteSpace(Body);
    public bool IsSelected { get; private set; }
    public Publication? Receipt { get; private set; }
    public bool HasPending => Receipt is { Confirmed: false };
    public string Status => Receipt switch { { Confirmed: true } => "已保存", not null => "待核实", _ => HasBody ? "草稿" : "未填写" };
    public string RequestDisplay => Receipt is null ? "" : $"编号 {Receipt.RequestId:N}";

    public void Update(string body, bool selected, Publication? receipt)
    {
        Body = body;
        IsSelected = selected;
        Receipt = receipt;
        Changed("");
    }
}

internal sealed class BoardViewModel : ViewState
{
    private enum Section { Board, Editing, Review, Results }

    private readonly HomeworkWorkspace? _workspace;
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

    public event Action? EditFocusRequested;

    public string ClassName => "高二 4 班";
    public string BoardDateText => "11 月 30 日 · 周一";
    public string ScopeLabel => $"{ClassName} · 11 月 30 日";
    public string TargetLabel => _active.SubjectInfo.TargetId == "class-4" ? $"行政班 · {_active.Scope}" : $"走班 · {_active.Scope}";
    public string ActiveSubject => _active.Subject;
    public string NoticeTitle => "明日第一节课前交齐周练";
    public string NoticeBody => "课代表按科目收齐后送到年级办公室。走班作业交任课老师。";
    public string NoticeMeta => "班级通知";
    public bool HasNotice => true;
    public string SyncLabel => _workspace is null ? "本机记录暂不可读" : "本地演示";

    public bool EntryOpen => _section != Section.Board;
    public bool ShowBoard => !EntryOpen || _layout.Split;
    public bool Editing => _section == Section.Editing;
    public bool Reviewing => _section == Section.Review;
    public bool ShowingResults => _section == Section.Results;
    public bool HasDetail => Detail is not null;
    public int BoardColumns => _layout.Columns;
    public GridLength BoardWidth => ShowBoard ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
    public GridLength EntryWidth => !EntryOpen ? new GridLength(0) :
        _layout.Split ? new GridLength(_layout.EntryWidth) : new GridLength(1, GridUnitType.Star);
    public Thickness KeyboardPadding => new(0, 0, 0, EntryOpen ? _layout.KeyboardInset : 0);

    public BoardCard? Featured { get; private set; }
    public bool HasFeatured => Featured is not null;
    public IReadOnlyList<BoardCard> BoardCards { get; private set; } = [];
    public BoardCard? Detail { get; private set; }
    public IReadOnlyList<EntryRow> EntryRows { get; }
    public IEnumerable<EntryRow> ResultRows => EntryRows.Where(row => row.Receipt is not null).OrderByDescending(row => row.HasPending);
    public string EntryActionLabel => _workspace?.ShowResults == true ? "查看提交结果" : "录入作业";
    public bool CanReview => _workspace?.Drafts.Count > 0;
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
    public ICommand CloseEntryCommand { get; }
    public ICommand OpenDetailCommand { get; }
    public ICommand CloseDetailCommand { get; }
    public ICommand SelectSubjectCommand { get; }
    public ICommand ReviewCommand { get; }
    public ICommand ReturnToEditCommand { get; }
    public ICommand SubmitCommand { get; }
    public ICommand VerifyCommand { get; }
    public ICommand FinishCommand { get; }

    public BoardViewModel(string profile)
    {
        EntryRows = TrialBoard.Subjects.Select(subject => new EntryRow(subject)).ToArray();
        _active = EntryRows[0];
        try { _workspace = new(profile, TrialBoard.Scope, TrialBoard.Subjects, new TrialTransport(profile)); }
        catch (Exception error) when (IsStorageError(error))
        {
            _feedback = "无法读取本机记录。原文件已保留，恢复后请重新打开。";
        }
        _draftTimer.Tick += (_, _) => FlushDrafts();

        OpenEntryCommand = Command(_ => OpenEntry(), _ => _workspace is not null && !EntryOpen);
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
        VerifyCommand = Command(value => Verify((EntryRow)value!), value => ShowingResults && value is EntryRow { HasPending: true });
        FinishCommand = Command(_ =>
        {
            if (RunLocal(() => _workspace!.Finish())) ChangeSection(Section.Board);
        }, _ => ShowingResults && !HasPendingRows);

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
        return _workspace is null || RunLocal(() => _workspace.FlushDrafts(), clearFeedback: false);
    }

    public bool Back()
    {
        if (HasDetail) { ClearDetail(); return true; }
        if (!EntryOpen) return false;
        CloseEntry();
        return true;
    }

    private void OpenEntry()
    {
        ClearDetail();
        ChangeSection(_workspace!.ShowResults ? Section.Results : Section.Editing);
    }

    private void CloseEntry()
    {
        if (FlushDrafts()) ChangeSection(Section.Board);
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
        Changed(nameof(Reviewing));
        Changed(nameof(ShowingResults));
        UpdateLayout();
        UpdateEntry();
        if (Editing) EditFocusRequested?.Invoke();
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
        var current = _workspace?.Publications.Where(item => item.Confirmed).ToList() ?? [];
        BoardCard[] cards = TrialBoard.Cards.Select(card =>
        {
            var entries = current.Where(item => item.Entry.SubjectId == card.SubjectId)
                .Select(item => item.Entry.Text).ToArray();
            return entries.Length == 0 ? card : card with { Body = card.Body + "\n\n" + string.Join("\n\n", entries) };
        }).ToArray();
        Featured = cards[0];
        BoardCards = cards[1..];
        Changed(nameof(Featured));
        Changed(nameof(HasFeatured));
        Changed(nameof(BoardCards));
    }

    private void UpdateEntry()
    {
        foreach (EntryRow item in EntryRows)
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
        _layout = BoardLayout.Calculate(_width, _height, EntryOpen, _keyboardInset, _keyboardOpen);
        foreach (string property in new[] { nameof(BoardColumns), nameof(BoardWidth),
            nameof(EntryWidth), nameof(KeyboardPadding), nameof(ShowBoard) })
            Changed(property);
    }

    private void SetFeedback(string message)
    {
        _feedback = message;
        Changed(nameof(Feedback));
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
