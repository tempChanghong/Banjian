using System.Windows.Input;
using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    // A profile from an older build can have a valid login but no target catalogue.
    // These labels never grant publication authority. They are isolated per saved session.
    private SchoolEntryContext? _temporaryContext;
    private SchoolEntryContext? _deferredCatalogue;
    private SchoolEntryWorkspace? _temporaryBook;
    private string? _requestedTemporarySubject;
    private bool _showAllTemporary;
    private bool _entryCacheUnreadable;
    private SchoolHomeworkCache? _homeworkCache;
    private SchoolEntryContext? _homeworkContext;
    private bool _boardVerificationRequired;
    private bool SchoolBoardQuarantined => _boardVerificationRequired || _homeworkCache?.Quarantined == true;
    private CachedHomework? OfflineHomework => _schoolNotices && _noticeScreen is not null &&
        !SchoolBoardQuarantined && _noticeSnapshot?.Date != _boardDate ? _homeworkCache?.Find(_boardDate) : null;

    // Bind to the school's catalogue, never to a temporary workspace opened to edit a local card.
    private void BindHomeworkCache(SavedNoticeScreen saved, SchoolEntryContext context)
    {
        if (!_schoolNotices || saved != _noticeScreen || !saved.HasCompleteSession) return;
        var previous = _homeworkContext;
        _homeworkContext = context;
        bool changedScope = previous is not null && previous != _temporaryContext &&
            (previous.SchoolId != context.SchoolId || previous.BindingId != context.BindingId ||
             previous.ClassId != context.ClassId || previous.TermId != context.TermId ||
             previous.CredentialVersion != context.CredentialVersion);
        if (changedScope)
        {
            CancelNoticeRequest();
            if (!NoticeRateLimited) ResetNoticeNextRead();
            _noticeSnapshot = null;
            _expiredBoardDate = null;
            SetNoticeStatus("正在重新读取学校作业板");
            UpdateNoticeList();
        }
        if (!context.SupportsPublication && !context.LegacyReadOnly)
        {
            _homeworkCache?.Clear();
            _homeworkCache = null;
            return;
        }
        if (_homeworkCache is not null && !changedScope && previous != _temporaryContext)
            return;
        if (changedScope) _homeworkCache?.Clear();
        _homeworkCache = new(_entryProfile, saved, context, SchoolToday);
        if (_boardVerificationRequired) _homeworkCache.Quarantine();
        // A first feed may have arrived before the verified catalogue.
        if (_noticeSnapshot is { } snapshot) RememberHomework(snapshot);
    }

    private void RememberHomework(SchoolBoardSnapshot snapshot)
    {
        _homeworkCache?.RollTo(SchoolToday);
        _homeworkCache?.Remember(new(snapshot.Date, snapshot.ObservedAt, snapshot.Assignments.Select(SchoolCard).ToArray(),
            snapshot.WorkspaceIds.Order(StringComparer.Ordinal).ToArray()));
    }

    public bool TemporaryEntry => _temporaryContext is not null && _liveContext == _temporaryContext;
    private LocalCheck? _comparison;
    private sealed record LocalCheck(SchoolEntryScope Scope, long Credential, SchoolEntryChoice Choice,
        SchoolEntryDraft Draft, Guid? DisplayId, SchoolAssignment[] Matches, Guid? RetryId)
    {
        // Persist only a digest of the reviewed school rows, never a second copy of their contents.
        public string Fingerprint { get; } = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { Credential, Matches })));
    }

    public ICommand DisplayLocalCommand { get; private set; } = null!;
    public ICommand ReviewLocalCommand { get; private set; } = null!;
    public ICommand WithdrawLocalCommand { get; private set; } = null!;
    public ICommand KeepLocalCommand { get; private set; } = null!;
    public ICommand AppendLocalCommand { get; private set; } = null!;
    public ICommand ImportLocalCommand { get; private set; } = null!;
    public ICommand ToggleTemporaryListCommand { get; private set; } = null!;
    public ICommand DismissWaitingCommand { get; private set; } = null!;
    private LocalDisplay? WaitingDetail => Detail is { } card
        ? CurrentDisplays().FirstOrDefault(d => d.Accepted && card.RecordId == $"local:{d.Id:N}") : null;
    public bool ShowWaitingActions => !PreviewReadOnly && !IsStudyCompanion && !IsStudyEdit &&
        WaitingDetail is { } display && NeedsManualCheck(display);
    private DateTimeOffset? _nextDisplayCheck;
    private static readonly TimeSpan DisplayGrace = TimeSpan.FromMinutes(2);
    private bool NeedsManualCheck(LocalDisplay item)
    {
        if (!item.Accepted) return false;
        if (item.AcceptedAt is not { } since) return true;
        var age = _schoolClock.GetUtcNow() - since;
        return age < TimeSpan.Zero || age >= DisplayGrace;
    }
    public bool ShowLocalReview => _comparison is not null && Editing;
    public bool ShowRegularComposer => !TrashOpen && !PickingExisting && !ShowLocalReview;
    public bool ShowLocalActions => _schoolNotices && !PreviewReadOnly && !IsStudyCompanion &&
        Editing && !PickingExisting && !IsEditingBoardCard && ShowLiveWriting && _liveSelected?.LiveChoice is { } c &&
        _liveScreen == _noticeScreen && _liveScreen is not null && _liveContext is { SupportsPublication: true } &&
        _liveWorkspace is not null && IsLiveDestinationAvailable(c);
    private LocalDisplay? SelectedDisplay => _liveSelected?.LiveChoice is { } choice
        ? _liveWorkspace?.Displays.FirstOrDefault(d => !d.Accepted && d.CredentialVersion == _liveContext?.CredentialVersion && SameLiveDestination(d.Choice, choice)) : null;
    public bool HasLocalDisplay => ShowLocalActions && SelectedDisplay is not null;
    private bool LocalDraftOnly => _liveSelected?.LiveChoice is { } c && _liveWorkspace?.Destination(c)?.LocalOnly == true;
    public bool ShowDraftReviewAction => ShowLocalActions && !TemporaryEntry && !HasLocalDisplay && LocalDraftOnly;
    public bool RetryReview => _comparison?.RetryId is not null;
    public bool ShowComparisonDeadlineWarning => ShowLocalReview && !RetryReview && HasLiveDueAtWarning;
    public string ComparisonAction => RetryReview ? "按原编号重发" : "追加发布";
    public string ComparisonHint => RetryReview ? "重发只会使用原编号和原内容，不会提交其他草稿。"
        : "追加会新增一条学校作业。撤下只影响这台大屏，草稿仍会保留。";
    public string ComparisonLocalLabel => RetryReview ? "原提交" : _comparison?.DisplayId is null ? "本机草稿" : "本机展示";
    public bool PreferLocalDisplay => PreferLocalSchoolEdit || ShowLocalActions && !HasLiveJob && (TemporaryEntry ||
        SelectedDisplay is { } shown && shown.Draft != DraftFor(shown.Choice) ||
        !HasLocalDisplay && (LocalDraftOnly || !_liveReachable || HasNoticeStatus));
    public string DisplayLocalLabel => IsSchoolCardEditing ? "仅本机修改" : HasLocalDisplay ? "更新本机展示" : "在本机展示";
    public string TemporaryHelp => !TemporaryEntry ? "" : _entryCacheUnreadable
        ? "暂时无法核实学校设置，作业仅保存在本机。联网后请重新核对。"
        : "本机还没有学校科目。联网后请选好科目和班级，再带入本机作业。";
    public string LocalHelp => TemporaryEntry ? TemporaryHelp
        : HasLocalDisplay ? "编辑不会改变大屏。更新展示后，可核对并发布到学校。"
        : ShowDraftReviewAction ? "草稿只保存在本机。发布前请核对学校作业。"
        : "仅在这台大屏显示。联网后由你确认发布。";
    public string ComparisonHeading => _comparison is { RetryId: not null } c
        ? $"核对原提交 · {c.Scope.Date:M月d日} {c.Choice.Subject} · {c.Choice.Target}" : $"核对作业 · {LiveSaveDestination}";
    public string ComparisonLocal => _comparison is { } check ? Describe(check.Draft) : "";
    public string ComparisonSchool => _comparison is not { } check ? "" : check.Matches.Length == 0
        ? "未查到同科作业" : string.Join("\n\n", check.Matches.Select(a =>
            JoinDetails(a.Title, a.CourseGroups, a.NoHomework ? "无作业" : "", a.Content,
                Field("选做", a.Optional), Field("需带", a.Bring, a.BringDate?.ToString("yyyy-MM-dd")),
                Field("提交", a.Submission), Field("更正", a.Correction),
                Field("截止", a.DueAt?.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm")))));
    private static string JoinDetails(params string[] parts) => string.Join("\n", parts.Where(s => !string.IsNullOrWhiteSpace(s)));
    private static string Field(string label, string? value, string? date = null) =>
        string.IsNullOrWhiteSpace(value) ? "" : string.IsNullOrEmpty(date) ? $"{label} {value}" : $"{label} {date} {value}";
    private static string Describe(SchoolEntryDraft d) => JoinDetails(d.Body, Field("选做", d.Optional),
        Field("需带", d.Bring, d.BringDate), Field("截止", HomeworkQuickDeadlines.FormatDisplay(d.DueAt)));

    private void InitializeOffline()
    {
        DismissWaitingCommand = Command(_ =>
        {
            if (WaitingDetail is not { } display || _liveWorkspace is not { } book ||
                !RunLocal(() => book.RetireAcceptedDisplays([display.Id]))) return;
            CloseDetail();
            UpdateBoard();
        }, card => ReferenceEquals(card, Detail) && ShowWaitingActions);
        DisplayLocalCommand = Command(_ =>
        {
            if (IsSchoolCardEditing) DisplaySchoolEdit();
            else ChangeDisplay(false);
        }, _ => IsSchoolCardEditing ? CanDisplaySchoolEdit : ShowLocalActions && !ShowLocalReview && CanSaveLocally);
        ReviewLocalCommand = Command(_ =>
        {
            if (_liveSelected?.LiveChoice is { } choice && FlushDrafts()) _ = PublishLiveAsync(choice);
        }, _ => !SchoolBoardQuarantined && ShowDraftReviewAction && !ShowLocalReview && CanSaveLocally);
        WithdrawLocalCommand = Command(_ => ChangeDisplay(true), _ => HasLocalDisplay && !HasLiveJob);
        KeepLocalCommand = Command(_ => CloseEntry(), _ => ShowLocalReview && !RetryReview && !HasLiveJob);
        AppendLocalCommand = Command(_ =>
        {
            if (_comparison is { } check && FlushDrafts()) _ = PublishLiveAsync(check.Choice, check.RetryId, check);
        }, _ => !SchoolBoardQuarantined && ShowLocalReview && !HasLiveJob && !TemporaryEntry &&
            (RetryReview ? LiveRecovery?.LiveOperation is { } op && op.RequestId == _comparison?.RetryId &&
                CanRetryLiveOperation(op) : CanSaveLocally));
        ImportLocalCommand = Command(value => ImportTemporary((TemporaryItem)value!),
            value => CanImportTemporary && value is TemporaryItem item && TemporaryItems.Contains(item));
        ToggleTemporaryListCommand = Command(_ =>
        {
            _showAllTemporary = !_showAllTemporary;
            Changed(nameof(VisibleTemporaryItems));
            Changed(nameof(TemporaryListLabel));
        }, _ => ShowTemporaryItems && HasMoreTemporaryItems);
    }

    private void LoadEntryCache(SavedNoticeScreen saved, SchoolScreenSession session)
    {
        _temporaryContext = SchoolEntryContextCache.LocalCatalogue(saved.Origin, session);
        SchoolEntryContext? cached = null;
        _entryCacheUnreadable = !RunLocal(() => cached = SchoolEntryContextCache.Load(_entryProfile, saved.Origin, session), clearFeedback: false);
        if (!_entryCacheUnreadable) BindHomeworkCache(saved, cached ?? _temporaryContext);
        ApplyLiveContext(saved, cached ?? _temporaryContext);
    }

    private void RefreshTemporaryBook()
    {
        _temporaryBook = null;
        if (_temporaryContext is not { } local || _liveScreen is not { } saved || saved != _noticeScreen ||
            _liveWorkspace is not { } book || _liveContext is not { SupportsPublication: true }) return;
        var scope = local.Scope(new Uri(saved.Origin), book.Scope.Date);
        RunLocal(() => _temporaryBook = TemporaryEntry ? book : new SchoolEntryWorkspace(_entryProfile, scope), clearFeedback: false);
    }

    internal sealed record TemporaryItem(SchoolEntryScope Source, SchoolEntryDraft Draft, SchoolEntryDraft? Display,
        SchoolEntryScope Destination, SchoolEntryChoice Choice, long Credential)
    {
        public string Subject => Draft.SubjectId.Replace("local:", "", StringComparison.Ordinal);
        public string Label => $"本机 {Source.Date:M月d日} {Subject}　{Describe(Draft).Replace('\r', ' ').Replace('\n', ' ')}";
        public string Action => $"带入{Choice.Subject} · {Choice.Target}";
        public string Details => Display is null || Display == Draft ? Describe(Draft)
            : $"临时草稿\n{Describe(Draft)}\n\n当前展示\n{Describe(Display)}";
        public bool HasSeparateDisplay => Display is not null && Display != Draft;
    }
    public IReadOnlyList<TemporaryItem> TemporaryItems
    {
        get
        {
            if (TemporaryEntry || _temporaryBook is not { } book || _liveSelected?.LiveChoice is not { } choice ||
                _liveWorkspace is not { } target || _liveContext is not { SupportsPublication: true } context ||
                book.Scope.Date != target.Scope.Date || _liveScreen != _noticeScreen) return [];
            return book.Drafts.Concat(book.Displays.Select(d => d.Draft)).DistinctBy(d => d.SubjectId)
                .Select(d => new TemporaryItem(book.Scope, d, book.Displays.FirstOrDefault(x => x.Choice.SubjectId == d.SubjectId)?.Draft,
                    target.Scope, choice, context.CredentialVersion))
                .OrderByDescending(item => item.Draft.SubjectId == _requestedTemporarySubject)
                .ThenByDescending(item => item.Subject == choice.Subject)
                .ToArray();
        }
    }
    public bool ShowTemporaryItems => ShowLocalActions && !ShowLocalReview && !TemporaryEntry && !HasLiveJob &&
        CanEditLiveDraft && TemporaryItems.Count > 0;
    public bool HasMoreTemporaryItems => ShowTemporaryItems && TemporaryItems.Count > 1;
    public string TemporaryListLabel => _showAllTemporary ? "收起其他临时作业" : $"查看全部临时作业（{TemporaryItems.Count}）";
    public IEnumerable<TemporaryItem> VisibleTemporaryItems => _showAllTemporary ? TemporaryItems : TemporaryItems.Take(1);
    private LocalDisplay? ImportTargetDisplay => _liveSelected?.LiveChoice is { } selected
        ? _liveWorkspace?.Displays.FirstOrDefault(d => SameLiveDestination(d.Choice, selected)) : null;
    public bool CanImportTemporary => ShowTemporaryItems && !HasSelectedLiveDraft && ImportTargetDisplay is null;
    public string TemporaryDestinationText
    {
        get
        {
            if (_liveSelected?.LiveChoice is not { } choice) return "";
            if (DraftFor(choice) is { } draft) return Describe(draft);
            if (ImportTargetDisplay is not { } display) return "";
            if (display.CredentialVersion != _liveContext?.CredentialVersion) return "请重新核对班级。";
            if (NeedsManualCheck(display)) return "学校已接收，请先在作业板核实。";
            return display.Accepted ? $"学校已接收，等待作业板更新\n{Describe(display.Draft)}" : Describe(display.Draft);
        }
    }

    private void ImportTemporary(TemporaryItem item)
    {
        if (_liveSelected?.LiveChoice is not { } choice || _temporaryBook is not { } source ||
            _liveWorkspace is not { } book || !CanImportTemporary || !TemporaryItems.Contains(item)) return;
        if (!RunLocal(() => source.TransferTo(book, item.Draft, choice, _liveContext!.CredentialVersion)))
        {
            RefreshTemporaryBook();
            UpdateLiveEntry();
            UpdateBoard();
            return;
        }
        SetFeedback("已带入本机作业。请确认科目和班级。");
        UpdateLiveEntry();
        UpdateBoard();
    }

    private void ChangeDisplay(bool withdraw)
    {
        if (!ShowLocalActions || HasLiveJob || _liveWorkspace is not { } book ||
            _liveSelected?.LiveChoice is not { } choice || !FlushDrafts()) return;
        if (withdraw)
        {
            if (SelectedDisplay is not { } display || !RunLocal(() => book.Withdraw(display))) return;
        }
        else if (!CanSaveLocally || !RunLocal(() => book.Display(choice, _liveContext!.CredentialVersion))) return;
        CloseEntry();
        UpdateBoard();
        SetLiveSaveNotice(withdraw ? "已从本机撤下，学校作业不变" : $"{choice.Subject}已在本机展示，尚未发布");
    }

    private IEnumerable<LocalDisplay> CurrentDisplays()
    {
        if (_liveScreen is null || _liveScreen != _noticeScreen || _liveWorkspace is not { } book ||
            book.Scope.Date != _boardDate || _liveContext is not { SupportsPublication: true } context ||
            book.Scope != context.Scope(new Uri(_liveScreen.Origin), _boardDate)) yield break;
        foreach (var item in book.Displays)
            if (item.CredentialVersion == context.CredentialVersion && IsLiveDestinationAvailable(item.Choice) &&
                !(_noticeSnapshot is { } snapshot && snapshot.Date == _boardDate && item.IsResolvedBy(snapshot)))
                yield return item;
        if (!TemporaryEntry && _temporaryBook is not null &&
            _temporaryBook.Scope == _temporaryContext?.Scope(new Uri(_liveScreen.Origin), _boardDate))
            foreach (var item in _temporaryBook.Displays) yield return item;
    }

    private BoardCard[] SchoolAndLocalCards()
    {
        _nextDisplayCheck = null;
        var official = _noticeSnapshot is { } snapshot && snapshot.Date == _boardDate
            ? snapshot.Assignments.Select(SchoolCard) : OfflineHomework?.Cards ?? [];
        return [..official.Select(WithDisplayedSchoolEdit), ..CurrentDisplays().Select(item =>
        {
            var draft = item.Draft;
            if (NeedsManualCheck(item))
                return new BoardCard($"local:{item.Id:N}", item.Choice.Subject, "",
                    "学校作业板暂未显示这条作业。点此核实。", "", $"学校已接收 · {item.Choice.Target}");
            if (item.Accepted && item.AcceptedAt is { } accepted)
            {
                var checkAt = accepted + DisplayGrace;
                if (_nextDisplayCheck is null || checkAt < _nextDisplayCheck) _nextDisplayCheck = checkAt;
            }
            string state = item.Accepted ? "学校已接收，正在核对作业板" :
                _liveWorkspace!.Displays.Contains(item) && _liveWorkspace.HasUnresolvedFor(item.Choice) ? "本机 · 待核实" : "仅本机";
            return new BoardCard($"local:{item.Id:N}", item.Choice.Subject, "", draft.Body,
                HomeworkQuickDeadlines.FormatDisplay(draft.DueAt), item.Choice.IsCourseGroup ? $"{state} · {item.Choice.Target}" : state,
                draft.Optional, draft.Bring, BringDate: draft.BringDate)
            {
                CourseId = draft.SubjectId,
                DueAt = HomeworkQuickDeadlines.TryParseDueAt(draft.DueAt, out var due) ? due : null
            };
        })];
    }

    private bool OpenDisplay(BoardCard card)
    {
        if (CurrentDisplays().FirstOrDefault(d => $"local:{d.Id:N}" == card.RecordId) is not { Accepted: false } display ||
            HasLiveJob || _liveWorkspace is not { } book) return false;
        if (!book.Displays.Contains(display))
        {
            // The first catalogue may have arrived after an offline display was created.
            // Tapping that card must still allow editing or withdrawing the temporary copy.
            if (_temporaryBook?.Displays.Contains(display) != true || _temporaryContext is null ||
                _liveScreen is not { } saved || _liveContext is not { } current ||
                !ApplyLiveContext(saved, _temporaryContext)) return false;
            _deferredCatalogue = current;
            if (_liveWorkspace is not { } temporary || !temporary.Displays.Contains(display)) return false;
            book = temporary;
        }
        _liveDestinationToReview = null;
        _choosingDestination = false;
        SetLiveSubject(display.Choice.SubjectId, display.Choice);
        if (DraftFor(display.Choice) is null) book.Stage(display.Draft, display.Choice);
        OpenEntry();
        return true;
    }

    private static bool SameComparison(LocalCheck a, LocalCheck b) =>
        a.Scope == b.Scope && a.Credential == b.Credential && a.Choice == b.Choice &&
        a.Draft == b.Draft && a.DisplayId == b.DisplayId && a.RetryId == b.RetryId && a.Fingerprint == b.Fingerprint;

    private void NotifyOffline()
    {
        if (_comparison is { } c && (_liveWorkspace?.Scope != c.Scope || _liveContext?.CredentialVersion != c.Credential ||
            !IsLiveDestinationAvailable(c.Choice) || (c.RetryId is { } retry
                ? LiveRecovery?.LiveOperation is not { } op || op.RequestId != retry || !CanRetryLiveOperation(op)
                : !ShowLocalActions || _liveSelected?.LiveChoice != c.Choice ||
                    SelectedDisplay?.Id != c.DisplayId || DraftFor(c.Choice) != c.Draft))) _comparison = null;
        foreach (var property in new[] { nameof(ShowLocalReview), nameof(ShowRegularComposer), nameof(ShowLocalActions),
            nameof(PreferLocalDisplay), nameof(HasLocalDisplay), nameof(DisplayLocalLabel), nameof(LocalHelp), nameof(ComparisonHeading),
            nameof(ShowDraftReviewAction), nameof(ComparisonLocalLabel), nameof(ComparisonLocal), nameof(ComparisonSchool),
            nameof(RetryReview), nameof(ComparisonAction), nameof(ComparisonHint), nameof(ShowComparisonDeadlineWarning),
            nameof(TemporaryEntry), nameof(TemporaryHelp), nameof(TemporaryItems), nameof(ShowTemporaryItems), nameof(CanImportTemporary),
            nameof(TemporaryDestinationText), nameof(VisibleTemporaryItems), nameof(HasMoreTemporaryItems), nameof(TemporaryListLabel) })
            Changed(property);
    }
}
