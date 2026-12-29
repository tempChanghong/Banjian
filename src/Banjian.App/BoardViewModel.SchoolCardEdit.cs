using System.Globalization;
using System.Net;
using System.Windows.Input;
using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    private sealed record SchoolCardEdit(SavedNoticeScreen Screen, SchoolPublicationEditWorkspace Workspace,
        SchoolPublicationIdentity Original, SchoolEntryChoice Choice);
    private enum SchoolEditAccess { Unchecked, Available, Unavailable, Moved }
    internal sealed record SchoolEditEntry(SchoolEntryScope Scope, string PublicationId, string TargetId,
        Guid? RequestId, string SubjectLabel, string TargetLabel)
    {
        public string DateLabel => Scope.Date.ToString("M月d日", CultureInfo.InvariantCulture);
        public bool IsPending => RequestId is not null;
        public string StatusLabel => IsPending ? "待核对" : "未发送";
        public string AutomationId => IsPending ? $"SchoolEditPendingEntry-{RequestId:N}" : $"SchoolEditDraftEntry-{PublicationId}-{TargetId}";
        public string AccessibleLabel => $"{DateLabel}，{SubjectLabel}，{TargetLabel}，{StatusLabel}";
    }
    private sealed class SchoolEditScopeChangedException(SchoolEntryContext context) : Exception
    {
        public SchoolEntryContext Context { get; } = context;
    }
    private sealed class SchoolEditReceiptUnavailableException(SchoolEntryContext context) : Exception
    {
        public SchoolEntryContext Context { get; } = context;
    }

    private SchoolPublicationEditWorkspace? _schoolEditWorkspace;
    private IReadOnlyList<SchoolPublicationEditWorkspace> _otherSchoolEditWorkspaces = [];
    private IReadOnlyList<UnreadableSchoolPublicationEditWorkspace> _unreadableSchoolEditWorkspaces = [];
    private SchoolEntryScope? _schoolEditScannedScope;
    private SchoolCardEdit? _schoolCardEdit;
    private SchoolPublicationVersion? _schoolEditBaseline;
    private SchoolEditReview? _schoolEditReview;
    private CancellationTokenSource? _schoolEditJob;
    private SchoolEditAccess _schoolEditAccess;
    private bool _schoolEditConflictReviewed;
    private bool _schoolEditScopeExpired;
    private bool _schoolEditDiscardConfirmationOpen;
    private string _schoolEditDiscardError = "";
    private string _schoolEditMessage = "";
    private (SchoolEntryScope? Scope, bool Capability, string Targets) _schoolEditAvailability;

    internal int SchoolEditAvailabilityVersion { get; private set; }
    public bool IsSchoolCardEditing => _schoolCardEdit is not null;
    public bool SchoolEditLoading => _schoolEditJob is not null;
    public IReadOnlyList<SchoolEditEntry> SchoolEditEntries { get; private set; } = [];
    public IReadOnlyList<UnreadableSchoolPublicationEditWorkspace> UnreadableSchoolEditWorkspaces => _unreadableSchoolEditWorkspaces;
    public bool HasUnreadableSchoolEditWorkspaces => _unreadableSchoolEditWorkspaces.Count > 0;
    public bool HasSchoolEditRecoveries => HasSchoolEditEntries || HasUnreadableSchoolEditWorkspaces;
    public string SchoolEditDiscoveryStatus
    {
        get
        {
            if (_unreadableSchoolEditWorkspaces.Count == 0) return "";
            string dates = string.Join("、", _unreadableSchoolEditWorkspaces
                .Select(item => item.Date.ToString("M月d日", CultureInfo.InvariantCulture))
                .Distinct(StringComparer.Ordinal));
            bool corrupt = _unreadableSchoolEditWorkspaces.Any(item => !item.IsTransient);
            return corrupt
                ? $"{dates} 的本机修改记录损坏，已保留原文件；其他日期仍可继续处理。"
                : $"{dates} 的本机修改暂时无法读取（可能被占用），稍后会自动重试。";
        }
    }
    public bool HasPendingSchoolEdit => SchoolEditEntries.Any(item => item.IsPending);
    public bool HasSchoolEditEntries => SchoolEditEntries.Count > 0;
    public bool CanOpenSchoolEditEntries => HasSchoolEditRecoveries && !EntryOpen && !NoticeCenterOpen && !HistoryOpen && !HasLiveJob;
    public bool SchoolEditDraftUnavailable => CurrentSchoolEditScope && !ShowSchoolEditRecovery &&
        _schoolEditAccess is SchoolEditAccess.Unavailable or SchoolEditAccess.Moved;
    public bool ShowSchoolEditRecovery => CurrentSchoolEditScope && IsPendingSchoolEdit(CurrentSchoolEditResult);
    public bool HasSchoolEditStatus => SchoolEditStatus.Length > 0;
    public string SchoolEditStatus => _schoolEditMessage.Length > 0 ? _schoolEditMessage : CurrentSchoolEditResult?.State switch
    {
        SchoolPublicationEditState.Pending when CurrentSchoolEditResult.RequestConflict => RequestConflictHint,
        SchoolPublicationEditState.Pending => "修改结果待核实。请按原编号查询。",
        SchoolPublicationEditState.NotFound => "学校暂未找到原回执，可以按原编号再发。",
        SchoolPublicationEditState.Rejected when SchoolEditConflictNeedsReview => CurrentSchoolEditResult?.Error ?? "",
        _ when IsSchoolCardEditing && _schoolEditBaseline is { } version && !SchoolEditLoading =>
            version.IsCertified || version.TeacherManaged ? "教师发布或已确认的作业，请联系教师删除。" :
            !SupportsTrash ? "学校暂未开放大屏删除。" : "",
        _ => ""
    };
    public string SchoolEditRequestNumber => ShowSchoolEditRecovery ? CurrentSchoolEditResult!.Operation.RequestId.ToString("N") : "";
    public bool CanVerifySchoolEdit => ShowSchoolEditRecovery && !SchoolEditLoading && CurrentSchoolEditScope;
    public bool CanRetrySchoolEdit => !SchoolBoardQuarantined && CanVerifySchoolEdit && CurrentSchoolEditResult?.State == SchoolPublicationEditState.NotFound &&
        _liveContext is { SupportsPublicationEditReceiptLookup: true } &&
        _schoolCardEdit is { } edit && IsLiveDestinationAvailable(edit.Choice);
    public bool CanReloadSchoolEditVersion => IsSchoolCardEditing && !SchoolEditLoading && !ShowSchoolEditRecovery &&
        !SchoolEditDiscardConfirmationOpen && CurrentSchoolEditScope && _schoolEditAccess != SchoolEditAccess.Moved &&
        (_schoolEditReview?.IsResolved ?? (_schoolEditAccess != SchoolEditAccess.Available || SchoolEditConflictNeedsReview));
    public bool ShowSchoolEditReload => ShowSchoolEditReview || CanReloadSchoolEditVersion;
    public string SchoolEditReloadLabel => _schoolEditReview is null ? "刷新原作业" : "应用到草稿";
    public bool ShowSchoolEditReview => CurrentSchoolEditScope && _schoolEditReview is not null;
    public SchoolEditReviewField[] SchoolEditReviewFields => ShowSchoolEditReview ? _schoolEditReview!.Fields : [];
    public string? SchoolEditFocusPublicationId { get; private set; }
    public bool SchoolEditDiscardConfirmationOpen => _schoolEditDiscardConfirmationOpen;
    public string SchoolEditDiscardError => _schoolEditDiscardError;
    public bool CanDiscardSchoolEditDraft => EntryOpen && CurrentSchoolEditScope && !SchoolEditLoading && _schoolCardEdit is { } edit &&
        edit.Workspace.UnsentDrafts.Any(draft => draft.Baseline.EditIdentity?.PublicationId == edit.Original.PublicationId &&
            draft.Draft.TargetId == edit.Choice.TargetId);

    public ICommand OpenSchoolEditEntryCommand { get; private set; } = null!;
    public ICommand RetrySchoolEditDiscoveryCommand { get; private set; } = null!;
    public ICommand VerifySchoolEditCommand { get; private set; } = null!;
    public ICommand RetrySchoolEditCommand { get; private set; } = null!;
    public ICommand ReloadSchoolEditVersionCommand { get; private set; } = null!;
    public ICommand KeepSchoolEditDraftFieldCommand { get; private set; } = null!;
    public ICommand UseSchoolEditLatestFieldCommand { get; private set; } = null!;
    public ICommand RequestSchoolEditDiscardCommand { get; private set; } = null!;
    public ICommand CancelSchoolEditDiscardCommand { get; private set; } = null!;
    public ICommand ConfirmSchoolEditDiscardCommand { get; private set; } = null!;

    private SchoolPublicationEditDraft? PersistedSchoolCardDraft => _schoolCardEdit is { } edit
        ? edit.Workspace.FindDraft(edit.Original.PublicationId, edit.Choice.TargetId) : null;
    private SchoolEntryDraft? SchoolCardDraft => PersistedSchoolCardDraft?.Draft ??
        (_schoolCardEdit is { } edit && _schoolEditBaseline is { } baseline ? DraftFromSchoolVersion(baseline, edit.Choice) : null);
    private SchoolPublicationEditResult? CurrentSchoolEditResult => _schoolCardEdit is { } edit
        ? edit.Workspace.FindResult(edit.Original.PublicationId, edit.Choice.TargetId) : null;
    private bool CurrentSchoolEditScope => _schoolCardEdit is { } edit && SchoolEditScopeIsCurrent(edit);
    private SchoolEntryDraft? ReadableSchoolCardDraft => CurrentSchoolEditScope ? SchoolCardDraft : null;
    private bool CanReadSchoolCardDraft => ReadableSchoolCardDraft is not null;
    private bool CanEditSchoolCardDraft => !TrashOpen && CanReadSchoolCardDraft && !SchoolEditLoading && !SchoolEditDraftUnavailable &&
        !ShowSchoolEditRecovery && !ShowSchoolEditReview && !SchoolEditDiscardConfirmationOpen;
    private bool SchoolEditConflictNeedsReview => !_schoolEditConflictReviewed && CurrentSchoolEditResult is
        { State: SchoolPublicationEditState.Rejected } rejected &&
        (_schoolEditBaseline is null || _schoolEditBaseline.Revision <= rejected.Operation.Original.Revision);
    private bool CanSaveSchoolCardDraft => !SchoolBoardQuarantined && CanEditSchoolCardDraft && _schoolEditAccess == SchoolEditAccess.Available && !SchoolEditConflictNeedsReview &&
        _schoolEditBaseline is { } baseline && SchoolCardDraft is { IsValid: true } draft &&
        SchoolPublicationEditWorkspace.HasDraftChanges(baseline, draft);

    private bool PreferLocalSchoolEdit => CanEditSchoolCardDraft && _schoolEditAccess == SchoolEditAccess.Unchecked &&
        !SchoolEditConflictNeedsReview && _schoolCardEdit is { } edit && _schoolEditBaseline is { } baseline &&
        edit.Original.WorkspaceIds.Count == 1 && IsLiveDestinationAvailable(edit.Choice) &&
        AllCards.Any(card => card.RecordId == edit.Original.PublicationId && card.SchoolTargetId == edit.Choice.TargetId &&
            card.SchoolRevision == baseline.Revision && card.CourseId == edit.Choice.SubjectId);

    private bool CanDisplaySchoolEdit => PreferLocalSchoolEdit && !HasLiveJob && !HasLiveDueAtWarning &&
        !ShowLiveKeyboardClose && CanDiscardSchoolEditDraft && SchoolCardDraft is { IsValid: true };

    private void DisplaySchoolEdit()
    {
        if (!CanDisplaySchoolEdit || _schoolCardEdit is not { } edit || _liveContext is not { } context ||
            !FlushDrafts() || !RunLocal(() => edit.Workspace.DisplayEdit(edit.Original.PublicationId,
                edit.Choice.TargetId, context.CredentialVersion))) return;
        CloseEntry();
        SetLiveSaveNotice("已更新本机展示，学校作业未更改");
    }

    private SchoolEntryDraft? DisplayedSchoolEdit(DateOnly date, string id, string? target, int? revision, string? subject)
    {
        if (target is null || revision is null || SchoolBoardQuarantined ||
            ActiveSchoolEditScope is not { } scope || _liveContext is not { } context) return null;
        var workspace = ResolveSchoolEditWorkspace(scope with { Date = date }, _schoolEditWorkspace, _otherSchoolEditWorkspaces);
        var draft = workspace?.DisplayedEdit(id, target, revision.Value, context.CredentialVersion);
        return draft is not null && draft.SubjectId == subject &&
            context.Choices.Any(c => c.TargetId == target && c.SubjectId == subject) ? draft : null;
    }

    private BoardCard WithDisplayedSchoolEdit(BoardCard card)
    {
        if (DisplayedSchoolEdit(_boardDate, card.RecordId, card.SchoolTargetId, card.SchoolRevision, card.CourseId)
            is not { } draft) return card;
        var day = CarryingDate(draft);
        return card with
        {
            Body = draft.Body, Optional = draft.Optional, Bring = draft.Bring, SchoolBringDate = day,
            BringDate = day?.ToString("M 月 d 日", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            DisplayedEditGroup = card.Group,
            Deadline = HomeworkQuickDeadlines.FormatDisplay(draft.DueAt),
            DueAt = HomeworkQuickDeadlines.TryParseDueAt(draft.DueAt, out var due) ? due : null,
            Group = card.Group.Length == 0 ? "仅本机修改" : $"仅本机修改 · {card.Group}",
            NoHomework = false, Title = card.NoHomework ? "" : card.Title, Correction = ""
        };
    }

    private void InitializeSchoolCardEdit()
    {
        OpenSchoolEditEntryCommand = Command(item => OpenSchoolEditEntry((SchoolEditEntry)item!),
            item => CanOpenSchoolEditEntries && item is SchoolEditEntry row && SchoolEditEntries.Contains(row));
        RetrySchoolEditDiscoveryCommand = Command(_ => RefreshSchoolEditWorkspaces(),
            _ => ActiveSchoolEditScope is not null && !SchoolEditLoading);
        VerifySchoolEditCommand = Command(_ => _ = VerifySchoolEditAsync(), _ => CanVerifySchoolEdit);
        RetrySchoolEditCommand = Command(_ => _ = SaveSchoolCardEditAsync(retry: true), _ => CanRetrySchoolEdit);
        ReloadSchoolEditVersionCommand = Command(_ => ReloadSchoolEditVersion(), _ => CanReloadSchoolEditVersion);
        KeepSchoolEditDraftFieldCommand = Command(value => ChooseSchoolEditField((SchoolEditReviewField)value!, true), CanChooseSchoolEditField);
        UseSchoolEditLatestFieldCommand = Command(value => ChooseSchoolEditField((SchoolEditReviewField)value!, false), CanChooseSchoolEditField);
        RequestSchoolEditDiscardCommand = Command(_ => SetSchoolEditDiscardConfirmation(true),
            _ => !SchoolEditDiscardConfirmationOpen && CanDiscardSchoolEditDraft);
        CancelSchoolEditDiscardCommand = Command(_ => SetSchoolEditDiscardConfirmation(false), _ => SchoolEditDiscardConfirmationOpen);
        ConfirmSchoolEditDiscardCommand = Command(_ => DiscardSchoolEditDraft(),
            _ => SchoolEditDiscardConfirmationOpen && CanDiscardSchoolEditDraft);
    }

    private bool CanChooseSchoolEditField(object? value) => !SchoolEditLoading && !SchoolEditDiscardConfirmationOpen &&
        value is SchoolEditReviewField { NeedsChoice: true } field && SchoolEditReviewFields.Contains(field);

    private void ChooseSchoolEditField(SchoolEditReviewField field, bool keepDraft)
    {
        field.Choose(keepDraft);
        if (_schoolEditReview?.IsResolved == true)
            _schoolEditMessage = "选择已就绪。应用到草稿后再保存。";
        UpdateLiveEntry();
    }

    private void SetSchoolEditDiscardConfirmation(bool open)
    {
        if (_schoolEditDiscardConfirmationOpen == open) return;
        _schoolEditDiscardConfirmationOpen = open;
        _schoolEditDiscardError = "";
        Changed(nameof(SchoolEditDiscardConfirmationOpen));
        Changed(nameof(SchoolEditDiscardError));
        UpdateLiveEntry();
    }

    private void DiscardSchoolEditDraft()
    {
        if (_schoolCardEdit is not { } edit) return;
        try
        {
            if (!edit.Workspace.DiscardUnsentDraft(edit.Original.PublicationId, edit.Choice.TargetId))
            {
                SetSchoolEditDiscardConfirmation(false);
                return;
            }
        }
        catch (Exception error) when (IsStorageError(error))
        {
            _schoolEditDiscardError = "本机暂时无法删除，草稿仍保留。";
            Changed(nameof(SchoolEditDiscardError));
            return;
        }

        CloseEntry();
        SetLiveSaveNotice("已放弃本机修改草稿");
    }

    private static bool IsPendingSchoolEdit(SchoolPublicationEditResult? result) =>
        result?.State is SchoolPublicationEditState.Pending or SchoolPublicationEditState.NotFound;

    // Midnight can advance the board while an existing publication is still open.
    // Only its date stays pinned. School, binding and term still come from the live context.
    private DateOnly SchoolEditDate => _schoolCardEdit?.Workspace.Scope.Date ?? _boardDate;

    private SchoolEntryScope? ActiveSchoolEditScope => !_schoolEditScopeExpired && _schoolNotices &&
        _noticeScreen is { Session: not null } screen && _liveScreen == screen && _liveContext is { } context
            ? context.Scope(new Uri(screen.Origin), SchoolEditDate) : null;

    private bool TrySchoolCardTarget(BoardCard card, out SchoolPublicationIdentity? publication, out SchoolEntryChoice? choice)
    {
        publication = ResolveSchoolPublication(card.SubjectId);
        choice = null;
        if (ActiveSchoolEditScope is not { } scope || scope.Date != _boardDate || _schoolEditWorkspace?.Scope != scope ||
            _liveContext is not { SupportsPublicationEditReceiptLookup: true })
            return false;
        // Older display-only caches lack a target. Never infer it from a subject name.
        if (publication is null && OfflineHomework is not null && _homeworkContext == _liveContext &&
            card is { SchoolRevision: > 0, SchoolTargetId.Length: > 0, CourseId.Length: > 0 } &&
            SchoolNoticeClient.IsPublicationRouteId(card.RecordId))
            publication = new(card.RecordId, card.CourseId, scope.Date, scope.SchoolId, scope.BindingId,
                [card.SchoolTargetId], card.SchoolRevision.Value) { Origin = new Uri(scope.Origin) };
        if (publication is null || publication.Revision != card.SchoolRevision || publication.SubjectId != card.CourseId)
            return false;
        var subjectId = publication.SubjectId;
        var originalWorkspaces = publication.WorkspaceIds;
        var matches = _liveContext.Choices.Where(item => item.SubjectId == subjectId &&
            originalWorkspaces.Contains(item.TargetId, StringComparer.Ordinal)).ToArray();
        choice = matches.Length == 1 ? matches[0] : null;
        return choice is not null;
    }

    private bool CanOpenSchoolCardEdit(BoardCard card) => TrySchoolCardTarget(card, out _, out _);

    private void OpenSchoolCardEdit(BoardCard card)
    {
        if (_noticeScreen is not { } screen || _schoolEditWorkspace is not { } workspace ||
            !TrySchoolCardTarget(card, out var publication, out var choice))
        {
            OpenDetailCommand.Execute(card);
            return;
        }
        var target = choice!;
        // The journal key is publication + target. A subject change can reuse both.
        if (workspace.FindDraft(publication!.PublicationId, target.TargetId) is { } stored &&
            stored.Draft.SubjectId != publication.SubjectId)
        {
            OpenDetailCommand.Execute(card);
            SetLiveSaveNotice("该条作业已换科目。请先从底栏核对原科目的修改草稿。");
            return;
        }
        if (workspace.FindResult(publication.PublicationId, target.TargetId) is { } pending && IsPendingSchoolEdit(pending))
        {
            ShowSchoolCardEditor(new(screen, workspace, pending.Operation.Original, target));
            return;
        }
        var copy = SchoolPublicationVersion.BoardCopy(publication, card.Title, card.Body, card.Optional,
            card.Bring, card.SchoolBringDate, card.Submission, card.DueAt);
        ShowSchoolCardEditor(new(screen, workspace, publication, target), copy);
    }

    private void OpenSchoolEditEntry(SchoolEditEntry item)
    {
        if (_noticeScreen is not { } screen) return;
        if (item.Scope.Date != _boardDate) SelectBoardDate(item.Scope.Date, followToday: false);
        if (ActiveSchoolEditScope != item.Scope || screen != _noticeScreen) return;
        var workspace = ResolveSchoolEditWorkspace(item.Scope, _schoolEditWorkspace, _otherSchoolEditWorkspaces);
        if (workspace is null) return;
        SchoolPublicationIdentity? original;
        if (item.RequestId is { } requestId)
        {
            var pending = workspace.FindResult(item.PublicationId, item.TargetId);
            if (pending is null || pending.Operation.RequestId != requestId || !IsPendingSchoolEdit(pending)) return;
            original = pending.Operation.Original;
        }
        else
        {
            original = workspace.UnsentDrafts.FirstOrDefault(draft => draft.Baseline.EditIdentity?.PublicationId == item.PublicationId &&
                draft.Draft.TargetId == item.TargetId)?.Baseline.EditIdentity;
        }
        if (original is null) return;

        var choice = _liveContext?.Choices.FirstOrDefault(candidate => candidate.SubjectId == original.SubjectId &&
            candidate.TargetId == item.TargetId) ?? new(original.SubjectId, item.SubjectLabel, item.TargetId,
            item.TargetLabel, item.TargetId != item.Scope.ClassId);
        ShowSchoolCardEditor(new(screen, workspace, original, choice));
    }

    internal static SchoolPublicationEditWorkspace? ResolveSchoolEditWorkspace(SchoolEntryScope scope,
        SchoolPublicationEditWorkspace? current, IReadOnlyList<SchoolPublicationEditWorkspace> others) =>
        (current is { } workspace && workspace.Scope == scope ? workspace : null) ??
        others.FirstOrDefault(workspace => workspace.Scope == scope);

    private void ShowSchoolCardEditor(SchoolCardEdit edit, SchoolPublicationVersion? copy = null)
    {
        SetSchoolEditDiscardConfirmation(false);
        _schoolCardEdit = edit;
        var draft = PersistedSchoolCardDraft;
        _schoolEditBaseline = draft?.Baseline ?? copy;
        _schoolEditReview = null;
        _schoolEditConflictReviewed = draft is null;
        _schoolEditAccess = SchoolEditAccess.Unchecked;
        // A date switch can display a cached board while its online feed is still in flight.
        bool offline = !_liveReachable || _noticeReadFailed || NoticeRateLimited || SchoolBoardQuarantined;
        bool pending = ShowSchoolEditRecovery;
        _schoolEditMessage = offline && !pending ? OfflineSchoolEditHint : "";
        SetFeedback("");
        OpenEntry();
        if (!pending && !offline) _ = ReadSchoolEditBaselineAsync();
    }

    private bool SchoolEditScopeIsCurrent(SchoolCardEdit edit) => !_schoolEditScopeExpired && _schoolNotices && _noticeScreen == edit.Screen &&
        edit.Screen.Session is { } session && _liveContext is { } context &&
        context.Scope(edit.Original.Origin, edit.Workspace.Scope.Date) == edit.Workspace.Scope &&
        session.BindingId == edit.Workspace.Scope.BindingId && session.SchoolId == edit.Workspace.Scope.SchoolId;

    private void ExpireSchoolCardEditScope()
    {
        if (!IsSchoolCardEditing || _schoolEditScopeExpired) return;
        _schoolEditScopeExpired = true;
        SetSchoolEditDiscardConfirmation(false);
        _schoolEditReview = null;
        _schoolEditMessage = "学校或日期范围已变化。原草稿留在原范围内。";
        _schoolEditJob?.Cancel();
        NotifySchoolEditAvailability();
        UpdateLiveEntry();
    }

    private void SyncSchoolEditWorkspace()
    {
        SchoolEntryScope? scope = _schoolNotices && _noticeScreen is { Session: not null } screen && _liveScreen == screen &&
            _liveContext is { } context ? context.Scope(new Uri(screen.Origin), SchoolEditDate) : null;
        if (_schoolCardEdit is { } edit && edit.Workspace.Scope != scope)
        {
            ExpireSchoolCardEditScope();
            if (!FlushDrafts()) return;
            ResetSchoolCardEditor();
            if (Editing) ChangeSection(Section.Board);
        }
        if (scope is null)
        {
            _schoolEditScannedScope = null;
            _schoolEditWorkspace = null;
            _otherSchoolEditWorkspaces = [];
            _unreadableSchoolEditWorkspaces = [];
            NotifySchoolEditAvailability();
            return;
        }

        if (_schoolEditScannedScope != scope)
        {
            _schoolEditScannedScope = scope;
            _schoolEditWorkspace = null;
            _otherSchoolEditWorkspaces = [];
            _unreadableSchoolEditWorkspaces = [];
        }

        bool keepCurrent = _schoolEditWorkspace is { } current && current.Scope == scope;
        SchoolPublicationEditDiscovery? discovery = null;
        if (!RunLocal(() => discovery = SchoolPublicationEditWorkspace.DiscoverRecoverableWorkspaces(_entryProfile, scope),
                clearFeedback: false))
        {
            NotifySchoolEditAvailability();
            return;
        }

        var healthy = discovery!.Workspaces;
        bool currentUnreadable = discovery.Unreadable.Any(item => item.Date == scope.Date);
        if (_schoolCardEdit is { } active && active.Workspace.Scope == scope)
            _schoolEditWorkspace = active.Workspace;
        else if (currentUnreadable)
            _schoolEditWorkspace = null;
        else if (healthy.FirstOrDefault(workspace => workspace.Scope == scope) is { } matched)
            _schoolEditWorkspace = matched;
        else if (!keepCurrent)
            RunLocal(() => _schoolEditWorkspace = new(_entryProfile, scope), clearFeedback: false);
        _otherSchoolEditWorkspaces = healthy.Where(workspace => workspace.Scope != scope).ToArray();
        _unreadableSchoolEditWorkspaces = discovery.Unreadable;
        NotifySchoolEditAvailability();
    }

    internal void RefreshSchoolEditWorkspaces()
    {
        if (ActiveSchoolEditScope is null) return;
        _discoveredScope = null;
        SyncSchoolEditWorkspace();
    }

    private void UpdateSchoolEditEntries()
    {
        SchoolEditEntry[] items = ActiveSchoolEditScope is { } scope
            ? ComposeSchoolEditEntries(scope, _schoolEditWorkspace, _otherSchoolEditWorkspaces).ToArray()
            : [];
        if (!SchoolEditEntries.SequenceEqual(items))
        {
            SchoolEditEntries = items;
            Changed(nameof(SchoolEditEntries));
            Changed(nameof(HasPendingSchoolEdit));
            Changed(nameof(HasSchoolEditEntries));
        }
        UpdateBoardRecovery();
        Changed(nameof(HasSchoolEditRecoveries));
        Changed(nameof(HasUnreadableSchoolEditWorkspaces));
        Changed(nameof(UnreadableSchoolEditWorkspaces));
        Changed(nameof(SchoolEditDiscoveryStatus));
        Changed(nameof(CanOpenSchoolEditEntries));
    }

    internal static IEnumerable<SchoolEditEntry> ComposeSchoolEditEntries(SchoolEntryScope scope,
        SchoolPublicationEditWorkspace? current, IReadOnlyList<SchoolPublicationEditWorkspace> others)
    {
        // A missing current-date workspace must never hide healthy recoveries from other dates.
        var workspaces = others.AsEnumerable();
        if (current is { } workspace && workspace.Scope == scope) workspaces = workspaces.Prepend(workspace);
        return workspaces
            .Where(workspace => (workspace.Scope with { Date = scope.Date }) == scope)
            .SelectMany(ListSchoolEditEntries)
            .OrderByDescending(item => item.IsPending).ThenByDescending(item => item.Scope.Date)
            .ThenBy(item => item.SubjectLabel, StringComparer.CurrentCulture)
            .ThenBy(item => item.TargetLabel, StringComparer.CurrentCulture).ThenBy(item => item.PublicationId, StringComparer.Ordinal);
    }

    private static IEnumerable<SchoolEditEntry> ListSchoolEditEntries(SchoolPublicationEditWorkspace workspace)
    {
        foreach (var result in workspace.Results.Where(IsPendingSchoolEdit))
            yield return Row(result.Operation.Original.PublicationId, result.Operation.TargetWorkspaceId,
                result.Operation.RequestId, result.SubjectLabel, result.TargetLabel);
        foreach (var draft in workspace.UnsentDrafts)
            yield return Row(draft.Baseline.EditIdentity!.PublicationId, draft.Draft.TargetId, null, draft.SubjectLabel, draft.TargetLabel);

        SchoolEditEntry Row(string publicationId, string targetId, Guid? requestId, string subject, string target) =>
            new(workspace.Scope, publicationId, targetId, requestId,
                string.IsNullOrWhiteSpace(subject) ? "原作业" : subject, string.IsNullOrWhiteSpace(target) ? "原班组" : target);
    }

    private void NotifySchoolEditAvailability()
    {
        UpdateSchoolEditEntries();
        var availability = (ActiveSchoolEditScope, _liveContext?.SupportsPublicationEditReceiptLookup == true,
            string.Join('\n', (_liveContext?.Choices ?? []).Select(item => $"{item.SubjectId}\t{item.TargetId}").Order(StringComparer.Ordinal)));
        if (availability == _schoolEditAvailability) return;
        _schoolEditAvailability = availability;
        RefreshEditOptions();
        SchoolEditAvailabilityVersion++;
        Changed(nameof(SchoolEditAvailabilityVersion));
    }

    private void ResetSchoolCardEditor()
    {
        var previous = _schoolEditJob;
        _schoolEditJob = null;
        _schoolCardEdit = null;
        _schoolEditBaseline = null;
        _schoolEditReview = null;
        _schoolEditConflictReviewed = false;
        _schoolEditAccess = SchoolEditAccess.Unchecked;
        _schoolEditScopeExpired = false;
        _schoolEditMessage = "";
        previous?.Cancel();
        SetSchoolEditDiscardConfirmation(false);
        UpdateSchoolEditEntries();
    }

    private static SchoolEntryDraft DraftFromSchoolVersion(SchoolPublicationVersion version, SchoolEntryChoice choice) =>
        new(choice.SubjectId, choice.TargetId, version.Content, version.Optional, version.Bring,
            version.BringDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
            version.DueAt is { } due ? HomeworkQuickDeadlines.FormatUtcIso(due) : "");

    private void StageSchoolCardDraft(SchoolEntryDraft draft)
    {
        if (!CanEditSchoolCardDraft || SchoolCardDraft == draft || _schoolCardEdit is not { } edit || _schoolEditBaseline is not { } baseline)
            return;
        var previous = SchoolCardDraft;
        edit.Workspace.Stage(baseline, draft, edit.Choice.Subject, edit.Choice.Target);
        _draftTimer.Stop();
        _draftTimer.Start();
        if (!TryNotifySteadyDraftEdit(previous, draft)) UpdateLiveEntry();
    }

    private const string OfflineSchoolEditHint = "修改仅保存在本机。联网后点「刷新原作业」核对，再提交。";

    private async Task ReadSchoolEditBaselineAsync()
    {
        if (_schoolCardEdit is not { } edit || ShowSchoolEditRecovery) return;
        string offline = SchoolCardDraft is null ? "暂时读不到原作业，请稍后刷新。" : OfflineSchoolEditHint;
        await RunSchoolEditNetworkAsync(edit, "正在读取原作业…", offline,
            async (session, request) =>
            {
                var context = await ReadFreshSchoolEditContextAsync(edit, session, request.Token);
                if (!SchoolEditRequestIsCurrent(edit, request)) return;
                if (!context.Choices.Any(choice => SameLiveDestination(edit.Choice, choice)))
                {
                    MarkSchoolEditUnavailable("原班组暂不可修改。可选中复制草稿。");
                    return;
                }
                var current = await _noticeClient.ReadPublicationInScopeAsync(edit.Original.Origin, session, edit.Original, request.Token);
                if (!SchoolEditRequestIsCurrent(edit, request)) return;
                ReplaceOrCompareSchoolBaseline(edit, current);
            }, timeoutSeconds: 6);
    }

    private const string SchoolEditMoved = "日期、科目或班组已变化。可复制草稿，收起后请从板面重新选择作业。";

    private void ReplaceOrCompareSchoolBaseline(SchoolCardEdit edit, SchoolPublicationVersion? current)
    {
        if (current is null)
        {
            MarkSchoolEditUnavailable(SchoolEditMoved, moved: true);
            return;
        }
        _schoolEditAccess = SchoolEditAccess.Available;
        if (PersistedSchoolCardDraft is { } saved && (saved.Baseline.Revision != current.Revision || SchoolEditConflictNeedsReview ||
            saved.Baseline.IsBoardCopy && SchoolPublicationEditWorkspace.HasDraftChanges(current, DraftFromSchoolVersion(saved.Baseline, edit.Choice))))
        {
            _schoolEditBaseline = saved.Baseline;
            _schoolEditReview = new(current, DraftFromSchoolVersion(saved.Baseline, edit.Choice), saved.Draft,
                DraftFromSchoolVersion(current, edit.Choice));
            _schoolEditMessage = _schoolEditReview.IsResolved ? "可将学校的改动合入草稿。" : "请为双方都改过的项目选一个版本。";
            return;
        }
        _schoolEditBaseline = current;
        _schoolEditReview = null;
        _schoolEditMessage = "";
    }

    private void MarkSchoolEditUnavailable(string message, bool moved = false)
    {
        _schoolEditAccess = moved ? SchoolEditAccess.Moved : SchoolEditAccess.Unavailable;
        _schoolEditReview = null;
        _schoolEditMessage = SchoolCardDraft is null ? "原作业或班组已不可修改。" : message;
    }

    private void ReloadSchoolEditVersion()
    {
        if (_schoolCardEdit is not { } edit) return;
        if (_schoolEditReview is not { IsResolved: true } review)
        {
            _ = ReadSchoolEditBaselineAsync();
            return;
        }
        var merged = review.ResolvedDraft();
        if (!RunLocal(() => edit.Workspace.Stage(review.Latest, merged, edit.Choice.Subject, edit.Choice.Target,
            persistImmediately: true)))
        {
            _schoolEditMessage = "合并未能保存到本机。原草稿和所选版本已保留，请重试。";
            UpdateLiveEntry();
            return;
        }
        _schoolEditBaseline = review.Latest;
        _schoolEditReview = null;
        _schoolEditConflictReviewed = true;
        _schoolEditMessage = !SchoolPublicationEditWorkspace.HasDraftChanges(review.Latest, merged)
            ? "已采用学校最新版，当前没有待保存的修改。"
            : "已合入草稿。点「保存修改」即可提交。";
        UpdateLiveEntry();
    }

    private async Task SaveSchoolCardEditAsync(bool retry = false)
    {
        if (_schoolCardEdit is not { } edit || (retry ? !CanRetrySchoolEdit : !CanSaveSchoolCardDraft) || !FlushDrafts()) return;
        var draft = SchoolCardDraft;
        var previous = retry ? CurrentSchoolEditResult : null;
        await RunSchoolEditNetworkAsync(edit, "正在保存作业修改…", "修改结果待核实，请按原编号查询。",
            async (session, request) =>
            {
                var context = await ReadFreshSchoolEditContextAsync(edit, session, request.Token);
                if (!SchoolEditRequestIsCurrent(edit, request)) return;
                if (!context.Choices.Any(choice => SameLiveDestination(choice, edit.Choice)))
                {
                    if (ShowSchoolEditRecovery) _schoolEditMessage = "原班组已不可修改。仍可查原回执。";
                    else MarkSchoolEditUnavailable("原班组暂不可修改。可选中复制草稿。");
                    return;
                }
                if (SchoolBoardQuarantined) return;
                var operation = previous is { } frozen ? edit.Workspace.BeginRetry(frozen.Operation.RequestId).Operation
                    : edit.Workspace.Queue(SchoolNoticeClient.PreparePublicationEdit(context, _schoolEditBaseline!, draft!, Guid.NewGuid())).Operation;
                _schoolEditConflictReviewed = false;
                NotifySchoolEditAvailability();
                UpdateLiveEntry();
                try
                {
                    var receipt = await _noticeClient.SubmitPublicationEditAsync(edit.Original.Origin, session, context, operation, request.Token);
                    if (SchoolEditRequestIsCurrent(edit, request)) FinishSchoolCardEdit(edit, operation.RequestId, receipt, recovered: false);
                }
                catch (SchoolNoticeException error) when (error is { IsKvFailure: true, Status: HttpStatusCode.Conflict,
                    Code: "SCREEN_PUBLICATION_EDIT_REQUEST_CONFLICT" } && SchoolEditRequestIsCurrent(edit, request))
                {
                    edit.Workspace.MarkRequestConflict(operation.RequestId);
                    _schoolEditMessage = RequestConflictHint;
                }
                catch (SchoolNoticeException error) when (error.IsKvFailure && IsSchoolEditRejected(error) && SchoolEditRequestIsCurrent(edit, request))
                {
                    if (retry)
                    {
                        _schoolEditMessage = "本次重发未成功，原修改仍待核实。请查原回执。";
                        return;
                    }
                    string message = error.Code switch
                    {
                        "PUBLICATION_VALIDATION_FAILED" => "学校无法保存这份内容。请检查正文、选做、需带或截止时间，草稿已保留。",
                        "DUPLICATE_ASSIGNMENT_SUSPECTED" => "学校发现相似作业，请核对板面。原编辑草稿已保留。",
                        _ => "学校版本或去向已变化，原编辑草稿已保留。"
                    };
                    edit.Workspace.Reject(operation.RequestId, message);
                    _schoolEditConflictReviewed = error.Code is "PUBLICATION_VALIDATION_FAILED" or "DUPLICATE_ASSIGNMENT_SUSPECTED";
                    NotifySchoolEditAvailability();
                    _schoolEditMessage = message;
                    if (error.Code == "PUBLICATION_REVISION_CONFLICT")
                    {
                        _schoolEditAccess = SchoolEditAccess.Unchecked;
                        var latest = await _noticeClient.ReadPublicationInScopeAsync(edit.Original.Origin, session, edit.Original, request.Token);
                        if (SchoolEditRequestIsCurrent(edit, request)) ReplaceOrCompareSchoolBaseline(edit, latest);
                    }
                    else if (error.Code is "SCREEN_PUBLICATION_EDIT_SCOPE_CHANGED" or "SCREEN_PUBLICATION_EDIT_SCOPE_REQUIRED" or
                        "SCREEN_TARGET_CHANGE_FORBIDDEN" or "PUBLICATION_COURSE_GROUP_CHANGED")
                        MarkSchoolEditUnavailable(SchoolEditMoved, moved: true);
                    else if (IsUnavailableSchoolPublication(error))
                        MarkSchoolEditUnavailable("原作业已不可修改。可选中复制草稿。");
                }
            });
    }

    private static bool IsSchoolEditRejected(SchoolNoticeException error) => IsUnavailableSchoolPublication(error) ||
        (error.Status, error.Code) is
            (HttpStatusCode.Conflict, "PUBLICATION_REVISION_CONFLICT" or "SCREEN_PUBLICATION_EDIT_SCOPE_CHANGED" or
                "DUPLICATE_ASSIGNMENT_SUSPECTED" or "PUBLICATION_COURSE_GROUP_CHANGED") or
            (HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, "PUBLICATION_VALIDATION_FAILED") or
            (HttpStatusCode.UnprocessableEntity, "SCREEN_PUBLICATION_EDIT_SCOPE_REQUIRED") or
            (HttpStatusCode.Forbidden, "SCREEN_TARGET_CHANGE_FORBIDDEN");

    private static bool IsUnavailableSchoolPublication(SchoolNoticeException error) => error.IsKvFailure &&
        (error.Status, error.Code) is (HttpStatusCode.NotFound, "PUBLICATION_NOT_FOUND") or
            (HttpStatusCode.Conflict, "SCREEN_PUBLICATION_NOT_EDITABLE") or (HttpStatusCode.Forbidden, "SCREEN_TARGET_FORBIDDEN");

    private async Task VerifySchoolEditAsync()
    {
        if (_schoolCardEdit is not { } edit || CurrentSchoolEditResult is not { } pending || !CanVerifySchoolEdit) return;
        await RunSchoolEditNetworkAsync(edit, "正在查原修改回执…", "暂时无法查询原修改，请稍后重试。",
            async (session, request) =>
            {
                edit.Workspace.BeginReceiptCheck(pending.Operation.RequestId);
                var context = await _noticeClient.ReadReceiptContextAsync(edit.Original.Origin, session, request.Token);
                if (!SchoolEditRequestIsCurrent(edit, request)) return;
                if (context.Scope(edit.Original.Origin, edit.Workspace.Scope.Date) != edit.Workspace.Scope ||
                    context.CredentialVersion != _liveContext?.CredentialVersion)
                {
                    ExpireSchoolCardEditScope();
                    _ = RefreshLiveContextAsync(force: true);
                    SetLiveSaveNotice("大屏授权范围已变化，原修改编号已保留。");
                    return;
                }
                if (!context.SupportsPublicationEditReceiptLookup)
                {
                    _schoolEditMessage = "学校当前不支持修改回执。原编号和草稿已保留，恢复支持后可查询。";
                    return;
                }
                SchoolPublicationEditReceipt? receipt;
                try { receipt = await _noticeClient.FindPublicationEditAsync(edit.Original.Origin, session, context, pending.Operation, request.Token); }
                catch (InvalidDataException) when (pending.RequestConflict)
                {
                    if (SchoolEditRequestIsCurrent(edit, request)) _schoolEditMessage = RequestConflictHint;
                    return;
                }
                if (!SchoolEditRequestIsCurrent(edit, request)) return;
                if (pending.RequestConflict)
                {
                    if (receipt is null) { _schoolEditMessage = RequestConflictHint; return; }
                    edit.Workspace.Reject(pending.Operation.RequestId, RequestConflictReview);
                    MarkSchoolEditUnavailable(RequestConflictReview);
                    NotifySchoolEditAvailability();
                    return;
                }
                if (receipt is null)
                {
                    edit.Workspace.MarkNotFound(pending.Operation.RequestId);
                    _schoolEditMessage = "";
                    return;
                }
                FinishSchoolCardEdit(edit, pending.Operation.RequestId, receipt, recovered: true);
            });
    }

    private async Task<SchoolEntryContext> ReadFreshSchoolEditContextAsync(SchoolCardEdit edit, SchoolScreenSession session, CancellationToken cancellation)
    {
        var context = await _noticeClient.ReadEntryContextAsync(edit.Original.Origin, session, cancellation);
        if (context.Scope(edit.Original.Origin, edit.Workspace.Scope.Date) != edit.Workspace.Scope ||
            context.CredentialVersion != _liveContext?.CredentialVersion)
            throw new SchoolEditScopeChangedException(context);
        if (!context.SupportsPublicationEditReceiptLookup)
            throw new SchoolEditReceiptUnavailableException(context);
        return context;
    }

    private bool SchoolEditRequestIsCurrent(SchoolCardEdit edit, CancellationTokenSource request) =>
        ReferenceEquals(_schoolEditJob, request) && ReferenceEquals(_schoolCardEdit, edit) && SchoolEditScopeIsCurrent(edit);

    private async Task RunSchoolEditNetworkAsync(SchoolCardEdit edit, string busy, string unavailable,
        Func<SchoolScreenSession, CancellationTokenSource, Task> work, int timeoutSeconds = 35)
    {
        if (SchoolEditLoading || !SchoolEditScopeIsCurrent(edit) || edit.Screen.Session is not { } session) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        _schoolEditJob = request;
        _schoolEditMessage = busy;
        UpdateLiveEntry();
        try { await work(session, request); }
        catch (SchoolEditScopeChangedException error)
        {
            if (!SchoolEditRequestIsCurrent(edit, request)) return;
            ExpireSchoolCardEditScope();
            ApplyVerifiedLiveContext(edit.Screen, session, error.Context);
            SetLiveSaveNotice("学校或大屏授权范围已变化。原草稿仍保留在原范围内。");
        }
        catch (SchoolEditReceiptUnavailableException error)
        {
            if (!SchoolEditRequestIsCurrent(edit, request)) return;
            ApplyVerifiedLiveContext(edit.Screen, session, error.Context);
            _schoolEditMessage = ShowSchoolEditRecovery
                ? "学校当前不支持修改回执。原编号和草稿已保留，恢复支持后可查询。"
                : "学校当前不支持修改作业，草稿已保留。";
        }
        catch (SchoolNoticeException error) when (error.IsBindingRevoked)
        {
            if (!SchoolEditRequestIsCurrent(edit, request)) return;
            ExpireSchoolCardEditScope();
            InvalidateNoticeScreen(edit.Screen);
        }
        catch (SchoolNoticeException error) when (error.IsBrowserScreenRetired)
        {
            if (SchoolEditRequestIsCurrent(edit, request))
                _schoolEditMessage = BrowserOriginHint + (ShowSchoolEditRecovery ? "原编号已保留，请稍后查询回执。" : "请稍后刷新。");
        }
        catch (SchoolNoticeException error) when (IsUnavailableSchoolPublication(error) && !ShowSchoolEditRecovery)
        {
            if (SchoolEditRequestIsCurrent(edit, request))
                MarkSchoolEditUnavailable("原作业已不可修改。可选中复制草稿。");
        }
        catch (Exception error) when (IsNoticeReadError(error) || IsStorageError(error))
        {
            if (!SchoolEditRequestIsCurrent(edit, request)) return;
            // Before Queue there is no write to reconcile. After Queue only the original receipt may settle it.
            if (!ShowSchoolEditRecovery && !SchoolEditDraftUnavailable && !SchoolEditConflictNeedsReview &&
                error is HttpRequestException or OperationCanceledException or SchoolNoticeException { Status: >= System.Net.HttpStatusCode.InternalServerError })
            {
                _schoolEditAccess = SchoolEditAccess.Unchecked;
                _schoolEditMessage = OfflineSchoolEditHint;
                return;
            }
            _schoolEditMessage = SchoolEditDraftUnavailable ? "暂时无法刷新。草稿仍可查看和复制。"
                : SchoolEditConflictNeedsReview ? CurrentSchoolEditResult?.Error ?? ""
                : ShowSchoolEditRecovery || _schoolEditAccess == SchoolEditAccess.Unchecked ? unavailable
                : error is InvalidDataException && error.Message.StartsWith("请先将“今日无作业”", StringComparison.Ordinal)
                    ? error.Message : "未完成本次修改，草稿已保留。";
        }
        finally
        {
            if (ReferenceEquals(_schoolEditJob, request))
            {
                _schoolEditJob = null;
                UpdateLiveEntry();
            }
        }
    }

    private void FinishSchoolCardEdit(SchoolCardEdit edit, Guid requestId, SchoolPublicationEditReceipt receipt, bool recovered)
    {
        edit.Workspace.Accept(requestId, receipt, recovered);
        NotifySchoolEditAvailability();
        SchoolEditFocusPublicationId = edit.Workspace.Scope.Date == _boardDate ? receipt.PublicationId : null;
        CloseEntry();
        SetLiveSaveNotice(recovered ? $"{edit.Choice.Subject}修改已保存 · 原编号已查回" : $"{edit.Choice.Subject}修改已保存");
        RequestLiveBoardRefresh();
    }
}
