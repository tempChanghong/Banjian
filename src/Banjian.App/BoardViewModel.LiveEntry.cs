using System.Net;
using System.Windows.Input;
using Avalonia.Threading;
using Banjian.Core;

namespace Banjian;

internal sealed class LiveEntrySubject(string id, string name, int targets) : ViewState
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public bool IsSelected { get; private set; }
    public bool HasDraft { get; private set; }
    public string Note => (targets > 1, HasDraft) switch
    {
        (true, true) => $"{targets} 个班 · 草稿",
        (true, false) => $"{targets} 个班",
        _ => HasDraft ? "有草稿" : ""
    };
    public bool HasNote => targets > 1 || HasDraft;

    public void Update(bool selected, bool hasDraft)
    {
        if (IsSelected != selected)
        {
            IsSelected = selected;
            Changed(nameof(IsSelected));
        }
        if (HasDraft != hasDraft)
        {
            HasDraft = hasDraft;
            Changed(nameof(HasDraft));
            Changed(nameof(Note));
            Changed(nameof(HasNote));
        }
    }
}

internal sealed partial class BoardViewModel
{
    private string _entryProfile = "";
    private SchoolEntryContext? _liveContext;
    private SchoolEntryWorkspace? _liveWorkspace;
    private SavedNoticeScreen? _liveScreen;
    private CancellationTokenSource? _liveRead;
    private CancellationTokenSource? _liveJob;
    private SchoolEntryWorkspace? _liveJobWorkspace;
    private EntryRow? _liveSelected;
    private SchoolEntryChoice? _liveDestinationToReview;
    private bool _heldForCapabilityLoss;
    private string? _liveSubjectId;
    private bool _choosingDestination;
    private (SchoolEntryScope Scope, string SubjectId, string TargetId)? _lastClosedLiveDraft;
    private bool _liveReachable;
    private long _liveNextContextReadAt;
    private bool _liveContextRateLimited;
    private string _liveDraftStorageError = "";
    private Guid? _checkedMissing;
    private Guid? _selectedLiveRecovery;
    private Guid? _confirmRetry;
    private Guid? _liveLookup;
    private Guid? _liveRetry;
    private (Guid RequestId, string Detail)? _liveRecoveryDetail;
    private readonly DispatcherTimer _saveNoticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private string _liveSaveNotice = "";

    private SavedNoticeScreen? EntryScreen => _schoolNotices ? _noticeScreen :
        _entryPreview ? SchoolEntryPreview.Screen : SchoolEntryPreview.LocalScreen;
    public bool ShowEntryAction => _liveWorkspace is { } workspace && _liveScreen is not null && _liveScreen == EntryScreen &&
        (_liveContext is { SupportsPublication: true } context
            ? context.Choices.Length > 0 || LiveDestinationNeedsConfirmation || workspace.HasUnresolved
            : workspace.Results.Any(item => item.State == SchoolEntryState.Pending));
    public int LiveSubjectColumns => LiveGridColumns(LiveSubjects.Count, 120);
    public string SwitchDestinationLabel => HasMultipleLiveTargets ? "换班级" : "换科目";
    public bool ShowLiveQuickKeys => CanEditLiveDraft && !ShowSchoolEditReview && !SchoolEditDiscardConfirmationOpen;
    public int LiveWordColumns => LiveComposerWidth < 510 ? 3 : LiveComposerWidth < 870 ? 6 : 12;
    public bool ShowLiveWriting => IsEditingBoardCard || LiveDestinationNeedsConfirmation ||
        (_liveSelected is not null && !_choosingDestination);
    public bool CanSwitchLiveDestination => EditableLiveSelection is not null &&
        (LiveSubjects.Count > 1 || HasMultipleLiveTargets) && !HasLiveJob;

    internal void ChooseLiveDestination()
    {
        if (!CanSwitchLiveDestination || !FlushDrafts()) return;
        _choosingDestination = true;
        UpdateLiveEntry();
    }
    public int LiveTargetColumns => LiveGridColumns(LiveTargets.Count, 190);
    public string LiveSaveNotice => _liveSaveNotice;
    public bool ShowLiveSaveNotice => !EntryOpen && _liveSaveNotice.Length > 0;

    private int LiveGridColumns(int count, double minWidth) =>
        Math.Clamp((int)((LiveComposerWidth - 40 + 10) / (minWidth + 10)), 1, Math.Max(1, count));

    public bool HasLiveJob => _liveJob is not null;
    private bool IsPublishingLive => _liveJob is not null && _liveLookup is null;
    private bool LiveEditLocked => HasLiveJob && _liveWorkspace == _liveJobWorkspace && _liveLookup is null;
    public bool CanEditLiveDraft => !_choosingDestination && Editing && (IsSchoolCardEditing ? CanEditSchoolCardDraft : IsEditingBoardCard
        ? !_schoolNotices && _localBoardEdits is not null && _boardDate == TrialBoard.Scope.Date
        : CanEditQuickEntryDraft);
    private bool CanEditQuickEntryDraft => !LiveEditLocked && _liveContext is { SupportsPublication: true } &&
        _liveSelected?.LiveChoice is { } choice &&
        _liveScreen is not null && _liveScreen == EntryScreen && _liveWorkspace is { } workspace &&
        !workspace.Results.Any(item => item.Choice.SubjectId == choice.SubjectId &&
            item.Choice.TargetId == choice.TargetId && item.State is SchoolEntryState.Pending or SchoolEntryState.Unsent);
    internal (SchoolEntryScope Scope, string SubjectId, string TargetId)? EditableLiveSelection =>
        CanEditLiveDraft && !IsEditingBoardCard && _liveWorkspace is { } workspace && _liveSelected?.LiveChoice is { } choice
            ? (workspace.Scope, choice.SubjectId, choice.TargetId) : null;
    private bool HasSelectedLiveDraft => _liveSelected?.LiveChoice is { } choice && DraftFor(choice) is { HasInput: true };
    internal bool CanResumeLiveDraft => _lastClosedLiveDraft is { } last &&
        EditableLiveSelection == last && HasSelectedLiveDraft;
    public bool ShowLiveBodyCaption => !IsEditingBoardCard && !string.IsNullOrEmpty(EditorText);
    public bool HasLiveOptionalText => !string.IsNullOrEmpty(OptionalText);
    public string LiveBodyCaption => HasLiveOptionalText ? "必做内容" : "作业内容";
    public string LiveEntryDateText => FormatBoardDate(_schoolCardEdit?.Workspace.Scope.Date ?? _liveWorkspace?.Scope.Date ?? _boardDate);
    public string LiveSaveDestination => (CardEditChoice ?? _liveSelected?.LiveChoice) is { } choice
        ? $"{choice.Subject} · {choice.Target} · {LiveEntryDateText}" : LiveEntryDateText;
    public string LiveFooterDestination
    {
        get
        {
            if ((CardEditChoice ?? _liveSelected?.LiveChoice) is { } choice)
            {
                if (NarrowKeyboardFooter && HasLiveDraftStorageError && !HasFeedback)
                    return $"{choice.Subject}\n{choice.Target}";
                return LiveComposerCompact && !HasLiveDraftStorageError ? LiveSaveDestination : $"{choice.Subject} · {choice.Target}";
            }
            string subject = LiveSubjects.FirstOrDefault(s => s.IsSelected)?.Name ?? "请选择科目";
            return LiveComposerCompact ? $"{subject} · {LiveEntryDateText}" : subject;
        }
    }
    public bool HasLiveValidationText => LiveValidationText.Length > 0;
    public bool CanPublishLive => !SchoolBoardQuarantined && !TemporaryEntry && !ShowLocalReview && !PreferLocalDisplay && CanSaveLocally;
    private bool CanSaveLocally => !TrashOpen && !PickingExisting && !ShowLiveKeyboardClose && !HasLiveJob && CanEditLiveDraft && !HasLiveDueAtWarning &&
        (IsSchoolCardEditing ? CanSaveSchoolCardDraft : IsEditingBoardCard
        ? LocalCardDraft is { IsValid: true } edited && edited != _localCardEdit!.Original
        : _schoolNotices && _liveWorkspace is { } workspace &&
            _liveSelected?.LiveChoice is { } choice && !workspace.HasUnresolvedFor(choice) && DraftFor(choice) is { IsValid: true });
    public IReadOnlyList<LiveEntrySubject> LiveSubjects { get; private set; } = [];
    public IReadOnlyList<EntryRow> LiveTargets { get; private set; } = [];
    public bool HasSingleLiveTarget => LiveTargets.Count == 1;
    public bool HasMultipleLiveTargets => LiveTargets.Count > 1;
    private bool HasHeldDestination => _liveDestinationToReview is not null && _liveScreen == EntryScreen;
    public bool LiveDestinationNeedsConfirmation => !IsEditingBoardCard && HasHeldDestination;
    public bool CanReadLiveBody => IsSchoolCardEditing ? CanReadSchoolCardDraft : CanEditLiveDraft || LiveDestinationNeedsConfirmation;
    public bool CanReadLiveDraftFields => CanEditLiveDraft || CanReadSchoolCardDraft || ReviewedLiveDraft is not null;
    public bool ShowLiveDraftReview => ReviewedLiveDraft is not null;
    public bool ShowLiveFieldActions => !SchoolEditDraftUnavailable && !ShowLiveDraftReview;
    public string ReviewedDeadline => HomeworkQuickDeadlines.TryParseDueAt(ReviewedLiveDraft?.DueAt, out var due)
        ? $"截止时间　{due.ToOffset(HomeworkQuickDeadlines.SchoolOffset):yyyy年M月d日 HH:mm}" : "";
    public bool ShowSingleLiveTarget => IsSchoolCardEditing ? CurrentSchoolEditScope :
        IsEditingBoardCard || HasSingleLiveTarget && !LiveDestinationNeedsConfirmation;
    public bool ShowLiveTargetPicker => !IsEditingBoardCard && (HasMultipleLiveTargets || HasSingleLiveTarget && LiveDestinationNeedsConfirmation);
    public int LiveTargetMinHeight => LiveDestinationNeedsConfirmation ? 52 : 60;
    public string LiveDestinationPickerLabel => LiveDestinationNeedsConfirmation ? "重新选择教学班" : "选择教学班";
    public string LiveBodyHeading => IsEditingBoardCard ? "作业内容" : LiveDestinationNeedsConfirmation ? "原作业草稿" : "输入作业";
    public string LiveDestinationReview => _liveDestinationToReview is { } previous
        ? $"原去向 · {previous.Subject} · {previous.Target}" : "";
    public bool ShowLiveDestinationReviewHint => LiveTargets.Count == 0;
    public string LiveDestinationReviewHint => LiveSubjects.Count > 0 ? "请先选择科目，再选择去向。"
        : "当前没有可选去向。";
    private SchoolEntryDraft? ReviewedLiveDraft =>
        !IsEditingBoardCard && _liveDestinationToReview is { } previous && _liveScreen == EntryScreen && _liveWorkspace is { } workspace &&
        ActiveSchoolEditScope is { } scope && (workspace.Scope with { Date = scope.Date }) == scope
            ? DraftFor(previous) : null;
    public string SingleLiveTargetPrefix => IsEditingBoardCard ? "原去向　" : TemporaryEntry ? "展示范围　" : "发布到　";
    public string SingleLiveTargetLabel => CardEditChoice?.Target ?? (HasSingleLiveTarget ? LiveTargets[0].LiveChoice!.Target : "");
    public string SingleLiveTargetDescription => TemporaryEntry ? "" : CardEditChoice is { } choice
        ? choice.IsCourseGroup ? "走班" : "行政班" : HasSingleLiveTarget ? LiveTargets[0].LiveTargetKind : "";
    public string SingleLiveTargetSuffix => SingleLiveTargetDescription is { Length: > 0 } kind ? $" · {kind}" : "";
    public ICommand SelectLiveSubjectCommand { get; private set; } = null!;
    public ICommand PublishLiveCommand { get; private set; } = null!;
    public string LivePublishLabel => IsEditingBoardCard ? "保存修改" : HasLiveJob && !ShowLiveRecovery ? "处理中…" : TemporaryEntry ? "等待联网" : HasLocalDisplay ? "核对发布" : "保存作业";
    public string LiveStatus => HasFeedback ? Feedback :
        HasLiveJob ? HasLocalDisplay || ShowDraftReviewAction ? "正在核对学校作业…" : "正在发布…" :
        HasLiveValidationText ? LiveValidationText :
        !_schoolNotices ? "草稿保存在本机" :
        TemporaryEntry ? "仅本机录入" : HasLocalDisplay ? "正在本机展示" :
        ShowDraftReviewAction ? "草稿仅保存在本机" :
        _liveReachable && !HasNoticeStatus ? "大屏保存后会同步到作业板" : "离线可继续编辑";
    public string LiveFooterStatus => _choosingDestination && !HasFeedback ? "选择科目或班级后继续填写" : LiveStatus;
    public bool ShowLiveChooseTargetHint => _schoolNotices && !IsEditingBoardCard && _liveContext is { SupportsPublication: true } &&
        ShowLiveTargetPicker && _liveSelected is null && !HasLiveJob && !HasLiveDraftStorageError;
    public string LiveTargetHint => LiveDestinationNeedsConfirmation ? "重选教学班" : "先选教学班";
    public bool ShowLiveFooterStatus => HasFeedback || !HasLiveDraftStorageError && !ShowLiveRecovery &&
        !ShowLiveBringDateLink && !ShowLiveBodyLink && !ShowLiveDeadlineLink && !ShowLiveChooseTargetHint;
    public IReadOnlyList<EntryRow> LiveChoices { get; private set; } = [];
    public ICommand SelectLiveChoiceCommand { get; private set; } = null!;
    public ICommand RetryLiveCommand { get; private set; } = null!;
    public ICommand VerifyLiveCommand { get; private set; } = null!;
    public ICommand RetryLiveDraftSaveCommand { get; private set; } = null!;
    public string LiveDraftStorageError => _liveDraftStorageError;
    public bool HasLiveDraftStorageError => _liveDraftStorageError.Length > 0;
    public EntryRow? LiveRecovery { get; private set; }
    public int LiveRecoveryCount { get; private set; }
    public bool HasMultipleLiveRecoveries => LiveRecoveryCount > 1;
    public string LiveRecoveryCycleLabel { get; private set; } = "";
    public ICommand CycleLiveRecoveryCommand { get; private set; } = null!;
    public bool HasLiveRecovery => LiveRecovery is not null;
    public bool ShowLiveRecovery => !IsEditingBoardCard && HasLiveRecovery && (!HasLiveJob || _liveLookup is not null || _liveRetry is not null);
    public string LiveRecoveryTitle => LiveRecovery?.LiveOperation is { } item
        ? $"{LiveRecovery.Status} · {item.Choice.Subject} · {item.Choice.Target}" : "";
    public string LiveRecoveryRecord
    {
        get
        {
            if (!ShowLiveRecovery || !EntryOpen || _liveWorkspace is not { } workspace ||
                ActiveSchoolEditScope is not { } scope || (scope with { Date = workspace.Scope.Date }) != workspace.Scope ||
                LiveRecovery?.LiveOperation is not { } item) return "";
            var draft = item.Draft;
            var lines = new List<string> { $"{workspace.Scope.Date:yyyy年M月d日} · {item.Choice.Subject} · {item.Choice.Target}",
                draft.Body };
            if (!string.IsNullOrWhiteSpace(draft.Optional)) lines.Add($"选做　{draft.Optional}");
            if (!string.IsNullOrWhiteSpace(draft.Bring)) lines.Add($"需带　{draft.BringDate}　{draft.Bring}");
            if (HomeworkQuickDeadlines.TryParseDueAt(draft.DueAt, out var due))
                lines.Add($"截止　{due.ToOffset(HomeworkQuickDeadlines.SchoolOffset):yyyy年M月d日 HH:mm}");
            lines.Add(LiveRecovery.RequestDisplay);
            return string.Join(Environment.NewLine, lines);
        }
    }

    public string LiveRecoveryDetail
    {
        get
        {
            if (LiveRecovery?.LiveOperation is not { } operation) return "";
            Guid id = operation.RequestId;
            if (_confirmRetry == id && _liveWorkspace is { } workspace)
            {
                var choice = operation.Choice;
                string body = operation.Draft.Body.Replace('\r', ' ').Replace('\n', ' ').Trim();
                var text = new System.Globalization.StringInfo(body);
                if (text.LengthInTextElements > 20) body = text.SubstringByTextElements(0, 20) + "…";
                return $"重发 {choice.Subject} · {choice.Target} · {workspace.Scope.Date:yyyy-MM-dd}\n{body}";
            }
            if (_liveLookup == id) return "正在查询原回执…";
            if (_liveRetry == id) return "正在发送原作业…";
            if (_liveRecoveryDetail is { } detail && detail.RequestId == id) return detail.Detail;
            if (operation.RequestConflict) return RequestConflictHint;
            if (_liveContext is { SupportsPublication: false })
                return operation.State == SchoolEntryState.Unsent ? "学校当前不支持录入作业，原草稿与编号已保留。"
                    : _checkedMissing == id ? "暂未查到原回执。学校当前不支持重发。"
                    : "学校当前不支持录入作业，仍可查原回执。";
            if (operation.State == SchoolEntryState.Unsent)
                return IsLiveDestinationAvailable(operation.Choice) ? "这条作业还未发送。请核对原日期和班组。"
                    : "原去向已失效。作业未发送，可复制原稿。";
            bool available = IsLiveDestinationAvailable(operation.Choice);
            if (_checkedMissing == id)
                return available ? "暂未查到原回执，原提交仍待核实。"
                    : "暂未查到原回执，原去向已失效（已转为只读归档，其他科目可照常发布）。";
            return available
                ? "请先查原回执。此去向结案前暂不能重复发布。"
                : "原去向已失效，原提交已转为只读归档，可继续查原回执；其他科目可照常发布。";
        }
    }
    public event Action? LiveSelectionChangedByUser;

    public string OptionalText
    {
        get => IsSchoolCardEditing ? ReadableSchoolCardDraft?.Optional ?? "" : LocalCardDraft?.Optional ?? _liveSelected?.Optional ?? ReviewedLiveDraft?.Optional ?? "";
        set { if (ReadSelectedLive() is { } draft) StageLive(draft with { Optional = value ?? "" }); }
    }
    public string BringText
    {
        get => IsSchoolCardEditing ? ReadableSchoolCardDraft?.Bring ?? "" : LocalCardDraft?.Bring ?? _liveSelected?.Bring ?? ReviewedLiveDraft?.Bring ?? "";
        set
        {
            if (ReadSelectedLive() is { } draft)
                StageLive(draft with { Bring = value ?? "", BringDate = string.IsNullOrWhiteSpace(value) ? "" : draft.BringDate });
        }
    }
    public string BringDateText
    {
        get => IsSchoolCardEditing ? ReadableSchoolCardDraft?.BringDate ?? "" : LocalCardDraft?.BringDate ?? _liveSelected?.BringDate ?? ReviewedLiveDraft?.BringDate ?? "";
        set { if (ReadSelectedLive() is { } draft) StageLive(draft with { BringDate = value ?? "" }); }
    }
    public DateTime? BringDateValue
    {
        get => DateOnly.TryParseExact(BringDateText.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var value) && value.Year >= 2000 ? value.ToDateTime(TimeOnly.MinValue) : null;
        set => BringDateText = value?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }
    public sealed record DeadlineOption(HomeworkQuickDeadline Preset, string Caption);

    public IEnumerable<DeadlineOption> LiveQuickDeadlines
    {
        get
        {
            var now = SchoolNow;
            var today = DateOnly.FromDateTime(now.ToOffset(HomeworkQuickDeadlines.SchoolOffset).Date);
            bool showDate = (_schoolCardEdit?.Workspace.Scope.Date ?? _liveWorkspace?.Scope.Date ?? _boardDate) != today;
            var presets = _liveContext?.QuickDeadlines is { Length: > 0 } items ? items : HomeworkQuickDeadlines.Defaults;
            foreach (var preset in presets)
                yield return new(preset, showDate
                    ? $"{preset.Label} · {HomeworkQuickDeadlines.Resolve(preset, now):M月d日}"
                    : preset.Label);
        }
    }
    public string DueAtText
    {
        get => IsSchoolCardEditing ? ReadableSchoolCardDraft?.DueAt ?? ""
            : LocalCardDraft?.DueAt ?? _liveSelected?.DueAt ?? ReviewedLiveDraft?.DueAt ?? "";
        set { if (ReadSelectedLive() is { } draft) StageLive(draft with { DueAt = value ?? "" }); }
    }
    public string LiveDueAtDisplay => HomeworkQuickDeadlines.FormatDisplay(DueAtText);
    public bool HasLiveDeadlineInput => !string.IsNullOrWhiteSpace(DueAtText);
    public bool HasLiveDueAt => HasLiveDeadlineInput && HomeworkQuickDeadlines.TryParseDueAt(DueAtText, out _);
    public bool LiveHasInvalidDueAt => HasLiveDeadlineInput && !HomeworkQuickDeadlines.TryParseDueAt(DueAtText, out _);
    private bool IsDueAtBeforeNowOnNewEntry(string? dueAt) => _schoolNotices && !IsEditingBoardCard &&
        HomeworkQuickDeadlines.TryParseDueAt(dueAt, out var parsedDueAt) && parsedDueAt < _schoolClock.GetUtcNow().AddMinutes(-1);
    private bool _lastDueBeforeNow;
    private bool IsNewSchoolEntryDueBeforeNow => IsDueAtBeforeNowOnNewEntry(DueAtText);
    public string LiveDueAtWarning => LiveHasInvalidDueAt ? "截止时间格式无效，请重新选择或清除。"
        : IsNewSchoolEntryDueBeforeNow ? "截止时间不能早于当前时间，请重新选择。" : "";
    public bool HasLiveDueAtWarning => LiveDueAtWarning.Length > 0;
    private bool HasDueAtWarning(string? dueAt) => !string.IsNullOrWhiteSpace(dueAt) &&
        (!HomeworkQuickDeadlines.TryParseDueAt(dueAt, out _) || IsDueAtBeforeNowOnNewEntry(dueAt));
    public ICommand ApplyQuickDeadlineCommand { get; private set; } = null!;
    public ICommand ClearDueAtCommand { get; private set; } = null!;
    public bool HasBringText => !string.IsNullOrWhiteSpace(BringText);
    public bool CanChooseLiveBringDate => CanEditLiveDraft && HasBringText;
    public bool LiveNeedsBringDate => HasBringText &&
        (CardEditDraft ?? (_liveSelected?.LiveChoice is { } choice ? DraftFor(choice) : null)) is { IsBringDateValid: false };
    public bool ShowLiveBodyLink => CanEditLiveDraft && string.IsNullOrWhiteSpace(EditorText) &&
        (EditorText.Length > 0 || HasBringText || HasLiveOptionalText || HasLiveDeadlineInput || IsEditingBoardCard);
    public bool ShowLiveDeadlineLink => CanEditLiveDraft && HasLiveDueAtWarning && !ShowLiveBodyLink;
    public bool ShowLiveBringDateLink => CanChooseLiveBringDate && LiveNeedsBringDate && !ShowLiveBodyLink && !ShowLiveDeadlineLink;

    private void InitializeLiveEntry(string profile)
    {
        _entryProfile = profile;
        InitializeOffline();
        InitializeTrash();
        InitializeSchoolCardEdit();
        _saveNoticeTimer.Tick += (_, _) => SetLiveSaveNotice("");
        RetryLiveDraftSaveCommand = Command(_ =>
        {
            if (FlushDrafts()) _ = RefreshLiveContextAsync(force: true);
        }, _ => HasLiveDraftStorageError);
        ApplyQuickDeadlineCommand = Command(value =>
        {
            if (value is not HomeworkQuickDeadline preset || !CanEditLiveDraft) return;
            var resolved = HomeworkQuickDeadlines.Resolve(preset, _schoolClock.GetUtcNow());
            DueAtText = HomeworkQuickDeadlines.FormatUtcIso(resolved);
        }, value => CanEditLiveDraft && value is HomeworkQuickDeadline);
        ClearDueAtCommand = Command(_ =>
        {
            if (CanEditLiveDraft && !string.IsNullOrWhiteSpace(DueAtText)) DueAtText = "";
        }, _ => CanEditLiveDraft && !string.IsNullOrWhiteSpace(DueAtText));
        SelectLiveSubjectCommand = Command(value =>
        {
            var subject = (LiveEntrySubject)value!;
            if (subject.Id == _liveSubjectId && (!_choosingDestination || HasMultipleLiveTargets)) return;
            if (!FlushDrafts()) return;
            _choosingDestination = false;
            if (subject.Id != _liveSubjectId)
            {
                SetFeedback("");
                _confirmRetry = null;
                _selectedLiveRecovery = null;
                SetLiveSubject(subject.Id);
            }
            UpdateLiveEntry();
            LiveSelectionChangedByUser?.Invoke();
        }, value => Editing && !IsEditingBoardCard && !LiveEditLocked && value is LiveEntrySubject subject && LiveSubjects.Contains(subject));
        SelectLiveChoiceCommand = Command(value =>
        {
            if (!FlushDrafts()) return;
            var row = (EntryRow)value!;
            if (NeedsCredentialConfirmation(row.LiveChoice!))
            {
                // The legacy file has no version. Allow its original cached class to be
                // selected offline, but never bypass a known credential change.
                if ((!_liveReachable || HasNoticeStatus) && _liveWorkspace!.Destination(row.LiveChoice!) is not null)
                {
                    SetFeedback("请联网核验班级后再选择。");
                    return;
                }
                if (!RunLocal(() => _liveWorkspace!.ConfirmDestination(row.LiveChoice!, _liveContext!.CredentialVersion))) return;
            }
            if (_liveSelected == row && !_choosingDestination) return;
            _choosingDestination = false;
            if (_liveSelected != row)
            {
                _confirmRetry = null;
                SetFeedback("");
                _selectedLiveRecovery = null;
                _liveDestinationToReview = null;
                _liveSelected = row;
            }
            UpdateLiveEntry();
            LiveSelectionChangedByUser?.Invoke();
        }, value => Editing && !IsEditingBoardCard && !LiveEditLocked && value is EntryRow row && LiveTargets.Contains(row));
        PublishLiveCommand = Command(_ =>
        {
            if (IsSchoolCardEditing) _ = SaveSchoolCardEditAsync();
            else if (IsEditingBoardCard) SaveLocalCardDraft();
            else if (_liveSelected?.LiveChoice is { } choice && FlushDrafts())
                _ = PublishLiveAsync(choice);
        }, _ => CanPublishLive);
        VerifyLiveCommand = Command(value =>
        {
            if (((EntryRow)value!).LiveOperation is { } original) _ = VerifyLiveAsync(original);
        }, value => _schoolNotices && Editing && !ShowLocalReview && !HasLiveJob && value is EntryRow { LiveOperation: { State: SchoolEntryState.Pending } operation } &&
            operation.RequestId == LiveRecovery?.LiveOperation?.RequestId);
        RetryLiveCommand = Command(value =>
        {
            if (value is not EntryRow { LiveOperation: { } original }) return;
            Guid requestId = original.RequestId;
            if (_confirmRetry != requestId)
            {
                _confirmRetry = requestId;
                _liveRecoveryDetail = null;
                UpdateLiveEntry();
                return;
            }
            if (!FlushDrafts()) return;
            _confirmRetry = null;
            _ = PublishLiveAsync(original.Choice, requestId);
        },
            value => _schoolNotices && Editing && !ShowLocalReview && !HasLiveJob && value is EntryRow { LiveOperation: { } operation } &&
                operation.RequestId == LiveRecovery?.LiveOperation?.RequestId && CanRetryLiveOperation(operation));
        CycleLiveRecoveryCommand = Command(_ => CycleLiveRecovery(),
            _ => _schoolNotices && Editing && !IsEditingBoardCard && !HasLiveJob && HasMultipleLiveRecoveries);
        SyncLiveBinding();
    }

    private void SyncLiveBinding()
    {
        var screen = EntryScreen;
        if (_liveScreen == screen) return;
        ResetTrash();
        _trashJournal = null;
        _homeworkCache?.Clear();
        _boardVerificationRequired = false;
        _homeworkCache = null;
        _homeworkContext = null;
        ExpireSchoolCardEditScope();
        if ((_liveWorkspace is not null || IsEditingBoardCard) && !FlushDrafts())
        {
            // Keep the dirty workspace for a later flush without displaying a revoked school's data.
            StopLiveContextRequest();
            CancelLivePublication();
            _checkedMissing = null;
            _selectedLiveRecovery = null;
            _liveSelected = null;
            _liveDestinationToReview = null;
            _liveContext = null;
            _liveSubjectId = null;
            _confirmRetry = null;
            SetFeedback("");
            SetLiveSaveNotice("");
            RebuildLiveChoices();
            SetLiveDraftStorageError("原学校的草稿尚未写入本机。请稍后重试。");
            UpdateLiveEntry();
            return;
        }
        StopLiveRequests();
        _lastClosedLiveDraft = null;
        _liveDestinationToReview = null;
        SetLiveSaveNotice("");
        if (EntryOpen)
        {
            _localCardEdit = null;
            ChangeSection(Section.Board);
        }
        _temporaryBook = null;
        _discoveredScope = null;
        _temporaryContext = _deferredCatalogue = null;
        _liveScreen = screen;
        _liveSubjectId = null;
        _liveReachable = false;
        ResetLiveContextRead();
        _liveContextRateLimited = false;
        _liveContext = null;
        SetFeedback("");
        _liveWorkspace = null;
        _checkedMissing = null;
        _selectedLiveRecovery = null;
        _confirmRetry = null;
        _liveRecoveryDetail = null;
        SyncSchoolEditWorkspace();
        RebuildLiveChoices();
        if (!_schoolNotices && screen is not null)
            ApplyLiveContext(screen, SchoolEntryPreview.Context);
        else if (screen is { Session: { } session })
            RunLocal(() => LoadEntryCache(screen, session),
                clearFeedback: false);
        UpdateLiveEntry();
    }

    private void StopLiveContextRequest()
    {
        var request = _liveRead;
        _liveRead = null;
        request?.Cancel();
    }

    private void StopLiveRequests()
    {
        StopLiveContextRequest();
        ResetTrash();
        ResetSchoolCardEditor();
        _saveNoticeTimer.Stop();
        CancelLivePublication();
    }

    private void CancelLivePublication()
    {
        var job = _liveJob;
        _liveJob = null;
        _liveJobWorkspace = null;
        _liveLookup = null;
        _liveRetry = null;
        _liveRecoveryDetail = null;
        job?.Cancel();
    }

    private async Task RefreshLiveContextAsync(bool force = false)
    {
        if (!_schoolNotices) return;
        SyncLiveBinding();
        if (SchoolBoardQuarantined && _noticeRequest is not null) return;
        if (_liveRead is not null || IsPublishingLive || _liveScreen is not { Session: { } session } saved ||
            saved != _noticeScreen || (!IsLiveContextReadDue() && (!force || _liveContextRateLimited))) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        _liveRead = request;
        try
        {
            var origin = new Uri(saved.Origin);
            var context = await _noticeClient.ReadEntryContextAsync(origin, session, request.Token);
            if (_liveRead != request || saved != _noticeScreen || IsPublishingLive ||
                _liveLookup is not null && _liveJobWorkspace is { } lookup &&
                context.Scope(origin, lookup.Scope.Date) != lookup.Scope) return;
            _liveReachable = ApplyVerifiedLiveContext(saved, session, context);
            if (_liveReachable) RecoverTrash();
            ScheduleLiveContextRead(TimeSpan.FromSeconds(_liveReachable ? 60 : 5));
            _liveContextRateLimited = false;
        }
        catch (SchoolNoticeException error) when (_liveRead == request && saved == _noticeScreen && error.IsBindingRevoked)
        {
            InvalidateNoticeScreen(saved);
        }
        catch (Exception error) when (IsNoticeReadError(error) || IsStorageError(error))
        {
            if (_liveRead != request) return;
            _liveReachable = false;
            _liveContextRateLimited = error is SchoolNoticeException { Status: HttpStatusCode.TooManyRequests };
            TimeSpan timeout = TimeSpan.FromSeconds(15);
            if (_liveContextRateLimited && error is SchoolNoticeException { RetryAfter: { } retry } && retry > timeout)
                timeout = retry;
            ScheduleLiveContextRead(timeout);
        }
        finally
        {
            if (_liveRead == request)
            {
                _liveRead = null;
                UpdateLiveEntry();
            }
        }
    }

    private void ScheduleLiveContextRead(TimeSpan delay)
    {
        long frequency = _schoolClock.TimestampFrequency > 0 ? _schoolClock.TimestampFrequency : TimeSpan.TicksPerSecond;
        double ticks = Math.Max(0, delay.TotalSeconds) * frequency;
        long offset = ticks >= long.MaxValue ? long.MaxValue : (long)Math.Ceiling(ticks);
        long now = _schoolClock.GetTimestamp();
        _liveNextContextReadAt = now > long.MaxValue - offset ? long.MaxValue : now + offset;
    }

    internal void ResetLiveContextRead()
    {
        _liveNextContextReadAt = _schoolClock.GetTimestamp();
    }

    private bool IsLiveContextReadDue() => _schoolClock.GetElapsedTime(_liveNextContextReadAt) >= TimeSpan.Zero;

    private bool ApplyVerifiedLiveContext(SavedNoticeScreen saved, SchoolScreenSession session, SchoolEntryContext context)
    {
        BindHomeworkCache(saved, context);
        if (TemporaryEntry && Editing && context.SupportsPublication)
        {
            // Never replace the active text box when the connection flickers back.
            RunLocal(() => SchoolEntryContextCache.Save(_entryProfile, saved.Origin, session, context), clearFeedback: false);
            _deferredCatalogue = context;
            UpdateBoard();
            return false;
        }
        _deferredCatalogue = null;
        if (!ApplyLiveContext(saved, context))
        {
            UpdateBoard();
            return false;
        }
        UpdateBoard();
        RunLocal(() => SchoolEntryContextCache.Save(_entryProfile, saved.Origin, session, context), clearFeedback: false);
        return true;
    }

    private bool ApplyLiveContext(SavedNoticeScreen saved, SchoolEntryContext? context)
    {
        if (saved != EntryScreen) return false;
        if (_liveWorkspace is { } workspace && !FlushDrafts() &&
            context?.Scope(new Uri(saved.Origin), workspace.Scope.Date) != workspace.Scope)
            return false;
        if (_schoolCardEdit is { } edit && context?.Scope(edit.Original.Origin, edit.Workspace.Scope.Date) != edit.Workspace.Scope)
            ExpireSchoolCardEditScope();
        var className = ClassName;
        var previous = _liveContext;
        if (context is null || previous is null || previous.CredentialVersion != context.CredentialVersion ||
            previous.Scope(new Uri(saved.Origin), default) != context.Scope(new Uri(saved.Origin), default)) ResetTrash();
        _liveContext = context;
        if (_schoolNotices && context is not null && context != _temporaryContext) BindTrash(saved, context);
        if (previous is { SupportsPublication: false } && context is { SupportsPublication: true } &&
            _liveWorkspace?.Scope == context.Scope(new Uri(saved.Origin), _boardDate))
            RefreshTemporaryBook();
        if (ClassName != className) Changed(nameof(ClassName));
        UpdateLiveDate();
        if (_liveWorkspace is not null && (previous is null || context is null ||
            previous.CredentialVersion != context.CredentialVersion || !previous.Choices.SequenceEqual(context.Choices)))
            RebuildLiveChoices();
        if (context is null && EntryOpen && !IsSchoolCardEditing)
            ChangeSection(Section.Board);
        return true;
    }

    private void UpdateLiveDate()
    {
        if (!Editing && _deferredCatalogue is { } ready && _liveScreen is { Session: not null } saved && saved == _noticeScreen)
        {
            _deferredCatalogue = null;
            if (ApplyLiveContext(saved, ready)) UpdateBoard();
            return;
        }
        if (_liveContext is null || _liveScreen is null)
        {
            _liveWorkspace = null;
            _liveSelected = null;
            _selectedLiveRecovery = null;
            _liveDestinationToReview = null;
            RebuildLiveChoices();
        }
        else
        {
            var origin = new Uri(_liveScreen.Origin);
            // Only a draft editor pins a workspace. The board picker follows the board day.
            DateOnly date = Editing && _liveWorkspace is { } editing &&
                _liveContext.Scope(origin, editing.Scope.Date) == editing.Scope ? editing.Scope.Date : _boardDate;
            var scope = _liveContext.Scope(origin, date);
            if (_liveWorkspace?.Scope != scope)
            {
                // The board may already be on tomorrow while the open editor still owns yesterday.
                // Re-read the closing day's final on-disk state after that workspace is released.
                _discoveredScope = null;
                bool closeOldEditor = Editing && _liveWorkspace is not null && !IsSchoolCardEditing;
                _liveSelected = null;
                _liveDestinationToReview = null;
                _liveWorkspace = null;
                var initialDrafts = _liveScreen == SchoolEntryPreview.LocalScreen && date == TrialBoard.Scope.Date
                    ? _legacyDemo.Drafts : null;
                RunLocal(() => _liveWorkspace = _liveJobWorkspace?.Scope == scope
                    ? _liveJobWorkspace : new SchoolEntryWorkspace(_entryProfile, scope, initialDrafts), clearFeedback: false);
                RefreshTemporaryBook();
                _checkedMissing = null;
                _selectedLiveRecovery = null;
                _confirmRetry = null;
                _liveRecoveryDetail = null;
                RebuildLiveChoices();
                if (closeOldEditor) ChangeSection(Section.Board);
            }
        }
        SyncSchoolEditWorkspace();
        UpdateLiveEntry();
    }

    private void RebuildLiveChoices()
    {
        var selected = _liveSelected?.LiveChoice;
        LiveChoices = (_liveContext?.Choices ?? []).Select(NewLiveRow).ToArray();
        LiveSubjects = LiveChoices.GroupBy(row => row.SubjectInfo.Id, StringComparer.Ordinal)
            .Select(group => new LiveEntrySubject(group.Key, group.First().Subject, group.Count())).ToArray();
        // A capability outage empties the catalogue. Resume only the exact
        // previous target on the first verified catalogue after that outage.
        if (_heldForCapabilityLoss && _liveContext is { SupportsPublication: true })
        {
            _heldForCapabilityLoss = false;
            if (_liveDestinationToReview is { } held && IsLiveDestinationAvailable(held))
            {
                selected = held;
                _liveDestinationToReview = null;
            }
        }
        if (_liveWorkspace is { } workspace && selected is not null &&
            (Editing || _lastClosedLiveDraft == (workspace.Scope, selected.SubjectId, selected.TargetId)) &&
            !LiveChoices.Any(row => SameLiveDestination(row.LiveChoice!, selected)))
        {
            _liveDestinationToReview = selected;
            _heldForCapabilityLoss = _liveContext is { SupportsPublication: false };
        }

        string? subjectId = HasHeldDestination || LiveSubjects.Any(subject => subject.Id == _liveSubjectId)
            ? _liveSubjectId : LiveSubjects.Count == 1 ? LiveSubjects[0].Id : null;
        SetLiveSubject(subjectId, selected);
        Changed(nameof(LiveChoices));
        Changed(nameof(LiveSubjects));
        Changed(nameof(LiveSubjectColumns));
    }

    private void SetLiveSubject(string? subjectId, SchoolEntryChoice? selected = null)
    {
        _liveSubjectId = subjectId;
        LiveTargets = LiveChoices.Where(row => row.SubjectInfo.Id == subjectId).ToArray();
        _liveSelected = HasHeldDestination ? null
            : LiveTargets.FirstOrDefault(row => selected is not null && SameLiveDestination(row.LiveChoice!, selected)) ??
                (LiveTargets.Count == 1 ? LiveTargets[0] : null);
        if (_liveSelected?.LiveChoice is { } candidate && NeedsCredentialConfirmation(candidate))
        {
            _liveDestinationToReview = candidate;
            _liveSelected = null;
            _comparison = null;
            _lastClosedLiveDraft = null;
        }
        foreach (string property in new[] { nameof(LiveTargets), nameof(HasSingleLiveTarget),
            nameof(HasMultipleLiveTargets), nameof(SingleLiveTargetPrefix), nameof(SingleLiveTargetLabel), nameof(SingleLiveTargetDescription), nameof(SingleLiveTargetSuffix), nameof(LiveTargetColumns) })
            Changed(property);
    }

    private bool NeedsCredentialConfirmation(SchoolEntryChoice choice)
    {
        if (!_schoolNotices || TemporaryEntry || _liveWorkspace is not { } book || book.HasUnresolvedFor(choice))
            return false;
        return book.Destination(choice) is { } saved
            ? saved.CredentialVersion != _liveContext?.CredentialVersion
            : DraftFor(choice) is not null;
    }

    private static bool SameLiveDestination(SchoolEntryChoice left, SchoolEntryChoice right) =>
        left.SubjectId == right.SubjectId && left.TargetId == right.TargetId;

    private bool IsLiveDestinationAvailable(SchoolEntryChoice choice) =>
        _liveContext?.Choices.Any(candidate => SameLiveDestination(candidate, choice)) == true;

    private bool CanRetryLiveOperation(SchoolEntryOperation operation) =>
        !operation.RequestConflict && !SchoolBoardQuarantined && _liveContext is { SupportsPublication: true } && IsLiveDestinationAvailable(operation.Choice) &&
        (operation.State == SchoolEntryState.Unsent ||
            operation.State == SchoolEntryState.Pending && _checkedMissing == operation.RequestId);

    private static EntryRow NewLiveRow(SchoolEntryChoice choice) => new(new Subject(choice.SubjectId, choice.Subject,
        choice.TargetId, (choice.IsCourseGroup ? "走班 · " : "行政班 · ") + choice.Target)) { LiveChoice = choice };

    private SchoolEntryDraft? ReadSelectedLive()
    {
        if (!CanEditLiveDraft) return null;
        if (IsEditingBoardCard) return CardEditDraft;
        if (_liveSelected?.LiveChoice is not { } choice) return null;
        return DraftFor(choice) ?? new(choice.SubjectId, choice.TargetId, "", "", "", "");
    }

    private SchoolEntryDraft? DraftFor(SchoolEntryChoice choice) => _liveWorkspace?.Drafts.SingleOrDefault(draft =>
        draft.SubjectId == choice.SubjectId && draft.TargetId == choice.TargetId);

    private bool FlushLiveDrafts()
    {
        try
        {
            if (_schoolCardEdit is { } edit) edit.Workspace.Flush();
            else if (IsEditingBoardCard) _localBoardEdits?.Flush();
            else _liveWorkspace?.Flush();
        }
        catch (Exception error) when (IsStorageError(error))
        {
            SetLiveDraftStorageError("草稿未保存到本机。请检查存储后重试，输入仍保留在当前窗口。");
            return false;
        }
        SetLiveDraftStorageError("");
        return true;
    }

    private void SetLiveDraftStorageError(string message)
    {
        if (_liveDraftStorageError == message) return;
        _liveDraftStorageError = message;
        if (HasLiveDraftStorageError) LeaveExistingPicker();
        Changed(nameof(ShowBoardEditAction));
        Changed(nameof(LiveDraftStorageError));
        Changed(nameof(LiveFooterDestination));
        Changed(nameof(HasLiveDraftStorageError));
        Changed(nameof(ShowExistingAction));
        Changed(nameof(ShowLiveChooseTargetHint));
        Changed(nameof(ShowLiveFooterStatus));
        RaiseCommandStates();
    }

    internal void SetCustomDueAt(DateOnly date, int hour, int minute)
    {
        var dueAt = new DateTimeOffset(date.Year, date.Month, date.Day, Math.Clamp(hour, 0, 23),
            Math.Clamp(minute, 0, 59), 0, HomeworkQuickDeadlines.SchoolOffset);
        DueAtText = HomeworkQuickDeadlines.FormatUtcIso(dueAt);
    }

    private void StageLive(SchoolEntryDraft draft)
    {
        if (IsSchoolCardEditing)
        {
            StageSchoolCardDraft(draft);
            return;
        }
        if (IsEditingBoardCard)
        {
            StageLocalCardDraft(draft);
            return;
        }
        if (_liveWorkspace is null || !CanEditLiveDraft || DraftFor(_liveSelected!.LiveChoice!) == draft) return;
        var previous = DraftFor(_liveSelected.LiveChoice!);
        bool wasLocal = LocalDraftOnly;
        _liveWorkspace.Stage(draft, _liveSelected.LiveChoice, _liveContext!.CredentialVersion,
            localOnly: _schoolNotices && (TemporaryEntry || !_liveReachable || HasNoticeStatus));
        if (!TemporaryEntry && _temporaryBook is { } local && (local.Drafts.Count > 0 || local.Displays.Count > 0))
            Changed(nameof(TemporaryDestinationText));
        if (!HasLiveRecovery) SetFeedback("");
        _draftTimer.Stop();
        _draftTimer.Start();
        if (_confirmRetry is not null)
        {
            _confirmRetry = null;
            UpdateLiveEntry();
        }
        else if (wasLocal != LocalDraftOnly || !TryNotifySteadyDraftEdit(previous, draft)) UpdateLiveEntry();
    }

    // Keystrokes usually only change text. Skip the full 70-property/completion fan-out unless an
    // observable boundary (empty state, validity, bring-date state, save affordance) actually flips.
    private bool TryNotifySteadyDraftEdit(SchoolEntryDraft? previous, SchoolEntryDraft? next)
    {
        if (previous is null || next is null || _feedback.Length > 0) return false;
        if (SelectedDisplay is { } shown && (previous == shown.Draft) != (next == shown.Draft)) return false;
        if (!HomeworkQuickDeadlines.AreEqual(previous.DueAt, next.DueAt) ||
            HasLiveDueAtWarning != HasDueAtWarning(next.DueAt)) return false;
        if (previous.HasInput != next.HasInput ||
            previous.IsValid != next.IsValid ||
            string.IsNullOrWhiteSpace(previous.Optional) != string.IsNullOrWhiteSpace(next.Optional) ||
            string.IsNullOrWhiteSpace(previous.Bring) != string.IsNullOrWhiteSpace(next.Bring) ||
            previous.IsBringDateValid != next.IsBringDateValid ||
            string.IsNullOrWhiteSpace(previous.Body) != string.IsNullOrWhiteSpace(next.Body) ||
            string.IsNullOrEmpty(previous.Body) != string.IsNullOrEmpty(next.Body) ||
            string.IsNullOrEmpty(previous.Optional) != string.IsNullOrEmpty(next.Optional))
            return false;

        if (IsSchoolCardEditing)
        {
            if (_schoolEditBaseline is not { } baseline ||
                SchoolPublicationEditWorkspace.HasDraftChanges(baseline, previous) !=
                SchoolPublicationEditWorkspace.HasDraftChanges(baseline, next))
                return false;
        }
        else if (IsEditingBoardCard)
        {
            if (_localCardEdit is not { } edit || (previous != edit.Original) != (next != edit.Original))
                return false;
        }
        else
        {
            // Quick-entry text getters read the selected row before the workspace draft.
            _liveSelected?.UpdateDraftText(next);
        }

        if (!string.Equals(previous.Body, next.Body, StringComparison.Ordinal))
        {
            _editorText = next.Body;
            Changed(nameof(EditorText));
        }
        if (!string.Equals(previous.Optional, next.Optional, StringComparison.Ordinal))
            Changed(nameof(OptionalText));
        if (!string.Equals(previous.Bring, next.Bring, StringComparison.Ordinal))
            Changed(nameof(BringText));
        if (!string.Equals(previous.BringDate, next.BringDate, StringComparison.Ordinal))
        {
            Changed(nameof(BringDateText));
            Changed(nameof(BringDateValue));
        }

        // Keep only the publish affordance authoritative; the remaining commands cannot change here.
        Changed(nameof(CanPublishLive));
        if (PublishLiveCommand is UiCommand publish) publish.Notify();
        if (DisplayLocalCommand is UiCommand display) display.Notify();
        if (ReviewLocalCommand is UiCommand review) review.Notify();
        return true;
    }

    private void CycleLiveRecovery()
    {
        var unresolved = _liveWorkspace?.Results
            .Where(item => item.State is SchoolEntryState.Pending or SchoolEntryState.Unsent)
            .ToArray();
        if (unresolved is not { Length: > 1 }) return;
        int current = Array.FindIndex(unresolved, item => item.RequestId == _selectedLiveRecovery);
        _selectedLiveRecovery = unresolved[(current + 1) % unresolved.Length].RequestId;
        _confirmRetry = null;
        UpdateLiveEntry();
    }

    private EntryRow? FindLiveRecovery()
    {
        var unresolved = (_liveScreen == EntryScreen ? _liveWorkspace : null)?.Results
            .Where(item => item.State is SchoolEntryState.Pending or SchoolEntryState.Unsent)
            .ToArray();
        LiveRecoveryCount = unresolved?.Length ?? 0;
        var operation = unresolved is { Length: > 0 }
            ? (_selectedLiveRecovery is { } pinned
                ? unresolved.FirstOrDefault(item => item.RequestId == pinned)
                : null)
              ?? (_liveSelected?.LiveChoice is { } selected
                  ? unresolved.FirstOrDefault(item => SameLiveDestination(item.Choice, selected))
                  : null)
              ?? unresolved.FirstOrDefault(item => item.State == SchoolEntryState.Pending && IsLiveDestinationAvailable(item.Choice))
              ?? unresolved.FirstOrDefault(item => item.State == SchoolEntryState.Pending)
              ?? unresolved[0]
            : null;
        if (_confirmRetry != operation?.RequestId) _confirmRetry = null;
        if (operation is null)
        {
            _selectedLiveRecovery = null;
            LiveRecoveryCycleLabel = "";
            return null;
        }
        _selectedLiveRecovery = operation.RequestId;
        int index = Array.IndexOf(unresolved!, operation);
        LiveRecoveryCycleLabel = unresolved!.Length > 1 ? $"切换 ({index + 1}/{unresolved.Length})" : "";
        bool mayRetry = CanRetryLiveOperation(operation);
        if (!mayRetry && _confirmRetry == operation.RequestId)
        {
            _confirmRetry = null;
            _liveRecoveryDetail = null;
        }
        var row = NewLiveRow(operation.Choice);
        row.UpdateLive(operation.Draft, false, operation, mayRetry, operation.RequestId == _confirmRetry);
        return row;
    }

    private void UpdateLiveEntry()
    {
        // A pending receipt can settle after credentials change. Recheck before
        // allowing the previously locked draft to become editable again.
        if (_liveSelected?.LiveChoice is { } choiceToCheck && NeedsCredentialConfirmation(choiceToCheck))
            SetLiveSubject(choiceToCheck.SubjectId, choiceToCheck);
        if (!Editing || IsEditingBoardCard || LiveDestinationNeedsConfirmation || _liveSelected is null ||
            _liveContext is not { SupportsPublication: true })
            _choosingDestination = false;
        foreach (var row in LiveChoices)
        {
            var choice = row.LiveChoice!;
            var held = _liveWorkspace?.Results.FirstOrDefault(item =>
                item.State is SchoolEntryState.Pending or SchoolEntryState.Unsent && SameLiveDestination(item.Choice, choice));
            row.UpdateLive(DraftFor(choice), row == _liveSelected, held);
        }
        foreach (var subject in LiveSubjects)
            subject.Update(subject.Id == _liveSubjectId, LiveChoices.Any(row =>
                row.SubjectInfo.Id == subject.Id && row.HasLiveDraft));
        _editorText = IsSchoolCardEditing ? ReadableSchoolCardDraft?.Body ?? "" : LocalCardDraft?.Body ?? _liveSelected?.Body ?? ReviewedLiveDraft?.Body ?? "";
        _lastDueBeforeNow = IsNewSchoolEntryDueBeforeNow;
        LiveRecovery = FindLiveRecovery();
        NotifyOffline();
        foreach (string property in new[] { nameof(EditorText), nameof(OptionalText), nameof(BringText),
            nameof(HasBringText), nameof(BringDateText), nameof(BringDateValue),
            nameof(LiveQuickDeadlines), nameof(DueAtText), nameof(LiveDueAtDisplay), nameof(HasLiveDueAt), nameof(HasLiveDeadlineInput),
            nameof(LiveDueAtWarning), nameof(HasLiveDueAtWarning), nameof(CanEditLiveDraft), nameof(CanPublishLive),
            nameof(CanReadLiveBody), nameof(CanReadLiveDraftFields), nameof(ShowLiveDraftReview), nameof(ShowLiveFieldActions), nameof(ReviewedDeadline), nameof(LiveDestinationNeedsConfirmation), nameof(LiveDestinationReview),
            nameof(ShowLiveQuickKeys), nameof(ShowLiveWriting), nameof(CanSwitchLiveDestination), nameof(SwitchDestinationLabel),
            nameof(LiveComposerWidth), nameof(LiveSubjectColumns), nameof(LiveTargetColumns), nameof(LiveWordColumns),
            nameof(IsEditingBoardCard), nameof(ShowLiveSubjectPicker), nameof(LiveComposerHeading),
            nameof(ShowSingleLiveTarget), nameof(ShowLiveTargetPicker), nameof(LiveTargetMinHeight), nameof(SingleLiveTargetPrefix),
            nameof(SingleLiveTargetLabel), nameof(SingleLiveTargetDescription), nameof(SingleLiveTargetSuffix),
            nameof(LiveDestinationPickerLabel), nameof(LiveTargetHint), nameof(LiveBodyHeading), nameof(ShowLiveDestinationReviewHint),
            nameof(LiveDestinationReviewHint),
            nameof(LiveEntryDateText), nameof(LiveSaveDestination), nameof(LiveFooterDestination), nameof(CanChooseLiveBringDate),
            nameof(LiveNeedsBringDate), nameof(ShowLiveBringDateLink), nameof(ShowLiveBodyLink), nameof(ShowLiveDeadlineLink),
            nameof(ShowLiveBodyCaption), nameof(HasLiveOptionalText), nameof(LiveBodyCaption), nameof(LivePublishLabel),
            nameof(LiveFooterStatus), nameof(ShowLiveFooterStatus), nameof(ShowLiveChooseTargetHint), nameof(HasLiveJob),
            nameof(LiveRecovery), nameof(HasMultipleLiveRecoveries), nameof(LiveRecoveryCycleLabel),
            nameof(ShowLiveRecovery), nameof(LiveRecoveryTitle), nameof(LiveRecoveryRecord), nameof(LiveRecoveryDetail),
            nameof(ShowEntryAction), nameof(EntryActionLabel), nameof(SyncLabel), nameof(ActiveSubject),
            nameof(ShowDeleteHomework), nameof(DeleteHomeworkLabel), nameof(ShowTrashMenu), nameof(TrashMenuLabel),
            nameof(IsSchoolCardEditing), nameof(SchoolEditLoading), nameof(ShowSchoolEditRecovery), nameof(SchoolEditStatus),
            nameof(HasSchoolEditStatus), nameof(SchoolEditRequestNumber), nameof(SchoolEditReloadLabel), nameof(CanVerifySchoolEdit),
            nameof(CanRetrySchoolEdit), nameof(CanReloadSchoolEditVersion), nameof(ShowSchoolEditReload), nameof(ShowSchoolEditReview),
            nameof(SchoolEditReviewFields), nameof(CanOpenSchoolEditEntries), nameof(SchoolEditDraftUnavailable), nameof(CanDiscardSchoolEditDraft),
            nameof(HasSchoolEditRecoveries), nameof(HasUnreadableSchoolEditWorkspaces), nameof(UnreadableSchoolEditWorkspaces),
            nameof(SchoolEditDiscoveryStatus),
            nameof(LiveValidationText), nameof(HasLiveValidationText) })
            Changed(property);
        if (PickingExisting && !MayPickExisting) LeaveExistingPicker();
        Changed(nameof(ShowBoardEditAction));
        Changed(nameof(ShowExistingAction));
        UpdateBoardRecovery();
        RaiseCommandStates();
    }

    public string LiveValidationText
    {
        get
        {
            if (ShowLiveBodyLink) return "请填写作业内容。";
            if (!IsEditingBoardCard)
            {
                if (_liveContext is { SupportsPublication: false }) return "学校当前不支持录入作业，原草稿已保留。";
                if (LiveDestinationNeedsConfirmation) return "待重新选择去向";
                if (HasMultipleLiveTargets && _liveSelected is null) return "请选择发布到哪个教学班。";
            }
            if (HasLiveDueAtWarning) return LiveDueAtWarning;
            return LiveNeedsBringDate ? "有需带物品时，请填写有效携带日期（YYYY-MM-DD）。" : "";
        }
    }

    private async Task PublishLiveAsync(SchoolEntryChoice choice, Guid? retry = null, LocalCheck? confirmed = null)
    {
        if (!_schoolNotices || HasLiveJob || _liveScreen is not { Session: { } session } saved || saved != _noticeScreen ||
            _liveWorkspace is not { } workspace || _liveContext is not { SupportsPublication: true } original) return;
        if (TemporaryEntry || SchoolBoardQuarantined) return;
        var pinned = retry is null ? SelectedDisplay : null;
        var retryItem = retry is null ? null : workspace.Results.SingleOrDefault(r => r.RequestId == retry);
        if (confirmed != _comparison || retry is not null && (retryItem is null || !SameLiveDestination(retryItem.Choice, choice) ||
            LiveRecovery?.LiveOperation != retryItem || !CanRetryLiveOperation(retryItem))) return;
        var reviewDraft = retryItem?.Draft ?? (pinned is not null || confirmed is not null || LocalDraftOnly
            ? DraftFor(choice) : null);
        if (retry is null && NeedsCredentialConfirmation(choice)) return;
        if (pinned is not null && (!SameLiveDestination(pinned.Choice, choice) || pinned.Draft != DraftFor(choice)))
        {
            SetFeedback("作业有改动，请先更新本机展示。");
            return;
        }
        StopLiveContextRequest();
        long editor = _entrySession;
        using var operation = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        _liveJob = operation;
        _liveJobWorkspace = workspace;
        _liveRetry = retry;
        _liveRecoveryDetail = null;
        bool sent = false;
        Guid? postedId = null;
        SetFeedback("");
        UpdateLiveEntry();
        bool IsCurrent() => _liveJob == operation && saved == _noticeScreen;
        bool IsVisible() => workspace == _liveWorkspace;
        try
        {
            Uri origin = new(saved.Origin);
            SchoolEntryContext fresh = await _noticeClient.ReadEntryContextAsync(origin, session, operation.Token);
            if (!IsCurrent()) return;
            if (!ApplyVerifiedLiveContext(saved, session, fresh)) return;
            if (!fresh.SupportsPublication || fresh.Scope(origin, workspace.Scope.Date) != workspace.Scope ||
                fresh.CredentialVersion != original.CredentialVersion)
            {
                string message = fresh.SupportsPublication ? "发布范围已变化，草稿已保留。"
                    : "学校当前不支持录入作业，原草稿已保留。";
                if (IsVisible())
                {
                    if (retry is { } id) _liveRecoveryDetail = (id, message);
                    if (editor == _entrySession) SetFeedback(message);
                }
                return;
            }
            var currentChoice = fresh.Choices.FirstOrDefault(candidate => SameLiveDestination(candidate, choice));
            if (currentChoice is null)
            {
                const string message = "原去向已失效，草稿已保留。";
                if (retry is { } stale && workspace.Results.Any(item => item.RequestId == stale && item.State == SchoolEntryState.Unsent))
                    workspace.Reject(stale, message);
                if (IsVisible() && editor == _entrySession) SetFeedback(message);
                return;
            }

            _liveReachable = true;
            string? fingerprint = null;
            if (reviewDraft is not null)
            {
                bool StillReviewing() => IsCurrent() && IsVisible() && editor == _entrySession && Editing &&
                    _liveContext?.CredentialVersion == fresh.CredentialVersion && IsLiveDestinationAvailable(currentChoice) &&
                    _comparison == confirmed && (retryItem is not null
                        ? LiveRecovery?.LiveOperation == retryItem && CanRetryLiveOperation(retryItem)
                        : _liveSelected?.LiveChoice == currentChoice && SelectedDisplay == pinned && DraftFor(currentChoice) == reviewDraft);
                if (!StillReviewing()) return;
                var snapshot = await _noticeClient.ReadAsync(origin, session, workspace.Scope.Date, operation.Token);
                if (!StillReviewing()) return;
                if (snapshot.Date != workspace.Scope.Date || !snapshot.WorkspaceIds.Contains(currentChoice.TargetId))
                {
                    SetFeedback("班级或日期已变化，请返回核对。");
                    return;
                }
                var matches = snapshot.Assignments.Where(a => snapshot.MatchesTarget(a, currentChoice))
                    .OrderBy(a => a.Id, StringComparer.Ordinal).ToArray();
                var check = new LocalCheck(workspace.Scope, fresh.CredentialVersion, currentChoice, reviewDraft, pinned?.Id, matches, retry);
                fingerprint = check.Fingerprint;
                bool reviewed = confirmed is not null ? SameComparison(confirmed, check)
                    : retryItem?.ReviewFingerprint == fingerprint;
                if (!reviewed)
                {
                    _comparison = check;
                    if (confirmed is not null) SetFeedback("学校作业已变化，请重新核对。");
                    return;
                }
                if (retryItem is { State: SchoolEntryState.Pending })
                {
                    // The lost reply may have arrived during review. Prefer it to another POST.
                    var receipt = await _noticeClient.FindEntryAsync(origin, session, retryItem.RequestId, operation.Token);
                    if (!StillReviewing()) return;
                    if (receipt is not null)
                    {
                        sent = ApplyLiveReceipt(workspace, retryItem, receipt, editor);
                        return;
                    }
                }
            }
            if (SchoolBoardQuarantined || retry is null && HasDueAtWarning(DraftFor(currentChoice)?.DueAt)) return;
            var item = retryItem ?? workspace.Queue(currentChoice, confirmed?.Draft, fingerprint);
            var sending = workspace.Begin(item.RequestId, fingerprint);
            _comparison = null;
            // A missing receipt only authorizes one attempt. A lost reply to
            // that attempt must be reconciled against the same request ID.
            _checkedMissing = null;
            postedId = item.RequestId;
            if (IsVisible() && editor == _entrySession) _selectedLiveRecovery = item.RequestId;
            UpdateLiveEntry();
            try
            {
                var publicationId = await _noticeClient.SubmitEntryAsync(origin, session, workspace.Scope, sending, operation.Token,
                    fresh.SupportsTerminalRejection);
                if (!IsCurrent()) return;
                workspace.Accept(item.RequestId, publicationId: publicationId, acceptedAt: _schoolClock.GetUtcNow());
                sent = true;
                if (IsVisible())
                {
                    string message = $"{currentChoice.Subject}已保存到{currentChoice.Target}";
                    CompleteLiveSave(item, message, editor);
                }
            }
            catch (SchoolNoticeException error) when (fresh.SupportsTerminalRejection && error.IsKvFailure &&
                error.Status == HttpStatusCode.Conflict && error.Code == "SCREEN_PUBLICATION_DUPLICATE_FINAL")
            {
                if (!IsCurrent()) return;
                var receipt = await _noticeClient.FindEntryAsync(origin, session, item.RequestId, operation.Token);
                if (IsCurrent()) sent = ApplyLiveReceipt(workspace, item, receipt, editor);
            }
            catch (SchoolNoticeException error) when (IsDefinitiveRejection(error))
            {
                if (!IsCurrent()) return;
                if (error is { Status: HttpStatusCode.Conflict, Code: "PUBLICATION_REQUEST_CONFLICT" })
                {
                    workspace.MarkRequestConflict(item.RequestId);
                    if (IsVisible()) _liveRecoveryDetail = (item.RequestId, RequestConflictHint);
                }
                else if (item.State == SchoolEntryState.Pending)
                {
                    if (IsVisible()) _liveRecoveryDetail = (item.RequestId, "学校拒绝了本次发送，原提交结果仍待核实。");
                }
                else
                {
                    string message = error.IsBindingRevoked
                        ? "大屏绑定当前不可用，学校未保存这条作业。原草稿已保留。"
                        : DescribeRejection(error.Code);
                    workspace.Reject(item.RequestId, message);
                    if (IsVisible() && editor == _entrySession) SetFeedback(message);
                }
            }
        }
        catch (SchoolNoticeException error) when (error.IsBindingRevoked && IsCurrent())
        {
            InvalidateNoticeScreen(saved);
        }
        catch (Exception error) when (IsNoticeReadError(error) || IsStorageError(error))
        {
            if (!IsCurrent() || !IsVisible()) return;
            if (postedId is { } id) _liveRecoveryDetail = (id, error is SchoolNoticeException { IsBrowserScreenRetired: true }
                ? BrowserOriginHint + "原编号已保留。" : "未能确认保存结果。");
            else if (retry is { } originalId) _liveRecoveryDetail = (originalId, "暂时无法发送，原操作已保留。");
            else if (editor == _entrySession) SetFeedback("暂时无法发布，草稿已保留。");
            if (ShowLocalReview && editor == _entrySession) SetFeedback("暂时无法核对学校作业，请稍后再试。");
        }
        finally
        {
            if (_liveJob == operation)
            {
                _liveJob = null;
                if (workspace != _liveWorkspace) _discoveredScope = null;
                _liveJobWorkspace = null;
                _liveRetry = null;
                UpdateBoard();
                if (sent) RequestLiveBoardRefresh();
                UpdateLiveEntry();
            }
        }
    }

    private async Task VerifyLiveAsync(SchoolEntryOperation item)
    {
        if (_liveJob is not null || _liveScreen is not { Session: { } session } saved || saved != _noticeScreen ||
            _liveWorkspace is not { } workspace || item.State != SchoolEntryState.Pending) return;
        long editor = _entrySession;
        using var operation = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        _liveJob = operation;
        _liveJobWorkspace = workspace;
        _liveLookup = item.RequestId;
        _confirmRetry = null;
        _checkedMissing = null;
        _liveRecoveryDetail = null;
        SetFeedback("");
        UpdateLiveEntry();
        try
        {
            var receipt = await _noticeClient.FindEntryAsync(new Uri(saved.Origin), session, item.RequestId, operation.Token);
            if (_liveJob != operation || saved != _noticeScreen) return;
            if (ApplyLiveReceipt(workspace, item, receipt, editor))
                RequestLiveBoardRefresh();
        }
        catch (SchoolNoticeException error) when (error.IsBindingRevoked && _liveJob == operation && saved == _noticeScreen)
        {
            InvalidateNoticeScreen(saved);
        }
        catch (Exception error) when (IsNoticeReadError(error) || IsStorageError(error))
        {
            if (_liveJob == operation && saved == _noticeScreen && workspace == _liveWorkspace)
                _liveRecoveryDetail = (item.RequestId, error is SchoolNoticeException { IsBrowserScreenRetired: true }
                    ? BrowserOriginHint : "暂时无法查询原回执，请重试。");
        }
        finally
        {
            if (_liveJob == operation)
            {
                _liveJob = null;
                if (workspace != _liveWorkspace) _discoveredScope = null;
                _liveJobWorkspace = null;
                _liveLookup = null;
                UpdateBoard();
                UpdateLiveEntry();
            }
        }
    }

    private const string RequestConflictHint = "编号已被其他请求占用。请查原回执，并人工核对学校作业。";
    private const string RequestConflictReview = "编号冲突，回执不能证明本稿已保存。请人工核对学校作业，草稿已保留。";

    private bool ApplyLiveReceipt(SchoolEntryWorkspace workspace, SchoolEntryOperation item, SchoolEntryReceipt? receipt, long editor)
    {
        bool visible = workspace == _liveWorkspace;
        // KV receipts identify the destination, not the body that won a request-id conflict.
        if (item.RequestConflict)
        {
            if (receipt is null || !receipt.Matches(workspace.Scope, item))
            {
                if (visible) _liveRecoveryDetail = (item.RequestId, RequestConflictHint);
                return false;
            }
            workspace.Reject(item.RequestId, RequestConflictReview);
            if (visible && editor == _entrySession) SetFeedback(RequestConflictReview);
            return false;
        }
        if (receipt?.Matches(workspace.Scope, item) != true)
        {
            if (visible)
            {
                _checkedMissing = receipt is null ? item.RequestId : null;
                _liveRecoveryDetail = receipt is null ? null : (item.RequestId, "回执范围与原提交不一致。请继续核实原编号。");
            }
            return false;
        }

        if (receipt.IsRejected)
        {
            const string message = "学校已确认未保存这条相似作业，原草稿已保留。";
            workspace.Reject(item.RequestId, message);
            if (visible)
            {
                _checkedMissing = null;
                if (editor == _entrySession) SetFeedback(message);
            }
            return false;
        }

        workspace.Accept(item.RequestId, recovered: true, publicationId: receipt.PublicationId, acceptedAt: _schoolClock.GetUtcNow());
        if (visible)
        {
            _checkedMissing = null;
            string message = $"{item.Choice.Subject}已保存到{item.Choice.Target} · 原编号已查回";
            CompleteLiveSave(item, message, editor);
        }
        return true;
    }

    private bool IsEditingAnotherDraft(SchoolEntryOperation item) =>
        LiveDestinationNeedsConfirmation || _liveSelected?.LiveChoice is not { } selected ||
        !SameLiveDestination(selected, item.Choice);

    private void CompleteLiveSave(SchoolEntryOperation item, string message, long editor)
    {
        if (editor != _entrySession || IsEditingBoardCard)
        {
            // The result is already stored on its original request. Keep a newer editor's feedback intact.
            if (!EntryOpen) SetLiveSaveNotice(message);
            return;
        }
        if (IsEditingAnotherDraft(item) || _liveWorkspace?.Results.Any(other =>
                other.State is SchoolEntryState.Pending or SchoolEntryState.Unsent &&
                IsLiveDestinationAvailable(other.Choice)) == true)
        {
            SetFeedback(message);
            return;
        }

        SetFeedback("");
        if (ShowLiveComposer)
        {
            ChangeSection(Section.Board);
            UpdateLiveDate();
        }
        SetLiveSaveNotice(message);
    }

    private void SetLiveSaveNotice(string message)
    {
        _saveNoticeTimer.Stop();
        _liveSaveNotice = message;
        Changed(nameof(LiveSaveNotice));
        Changed(nameof(ShowLiveSaveNotice));
        if (message.Length > 0) _saveNoticeTimer.Start();
    }

    private void RequestLiveBoardRefresh()
    {
        // A read begun before the saved write may return an older board.
        if (!_noticeConnectionOpen && _noticeRequest is not null) CancelNoticeRequest();
        if (!NoticeRateLimited) ResetNoticeNextRead();
        if (CanRefreshNotices()) _ = ReadNoticesAsync();
    }

    private static bool IsDefinitiveRejection(SchoolNoticeException error) =>
        error.IsBindingRevoked || error.IsKvFailure && (error.Status, error.Code) is
            (HttpStatusCode.Forbidden, "SCREEN_TARGET_FORBIDDEN") or
            (HttpStatusCode.UnprocessableEntity, "SCREEN_SINGLE_TARGET_REQUIRED") or
            (HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, "PUBLICATION_VALIDATION_FAILED") or
            (HttpStatusCode.Conflict, "DUPLICATE_ASSIGNMENT_SUSPECTED" or "PUBLICATION_REQUEST_CONFLICT" or "PUBLICATION_COURSE_GROUP_CHANGED");

    private static string DescribeRejection(string code) => code switch
    {
        "DUPLICATE_ASSIGNMENT_SUSPECTED" => "学校发现相似作业，请核对板面。",
        "SCREEN_TARGET_FORBIDDEN" or "PUBLICATION_COURSE_GROUP_CHANGED" => "学校录入范围已变化。",
        "PUBLICATION_REQUEST_CONFLICT" => "原编号与学校记录不一致。",
        "PUBLICATION_VALIDATION_FAILED" => "学校无法保存这条作业。请检查正文、选做、需带或截止时间，原草稿已保留。",
        _ => "学校未保存这条作业，原草稿已保留。"
    };
}
