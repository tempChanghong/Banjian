using System.Net;
using System.Windows.Input;
using Banjian.Core;

namespace Banjian;

internal sealed class LiveEntrySubject(string id, string name) : ViewState
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public bool IsSelected { get; private set; }
    public bool HasDraft { get; private set; }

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
    private EntryRow? _liveSelected;
    private string? _liveSubjectId;
    private bool _liveReachable;
    private bool _liveCapabilityKnown;
    private Guid? _checkedMissing;
    private Guid? _confirmRetry;

    public bool ShowLiveEntry => _schoolNotices;
    public bool ShowEntryAction => ShowDemoEntry || _liveContext is { Choices.Length: > 0 } &&
        _liveWorkspace is not null && _noticeScreen is not null;
    public bool ShowLiveChoices => !_keyboardOpen || _liveSelected is null;
    public bool CanEditLiveDraft => Editing && _liveSelected is not null && _noticeScreen == _liveScreen && _noticeScreen is not null;
    public string LiveTargetLabel => _liveSelected?.Name ?? "请先选科目和具体班级";
    public string LiveSheetTitle => Reviewing ? "核对作业" : ShowingResults ? "提交结果" : "录入作业";
    public string LiveSheetContext => Editing && !ShowLiveChoices ? $"{ScopeLabel}　｜　{LiveTargetLabel}" : ScopeLabel;
    public int LiveSubjectColumns => _width >= 1080 ? 6 : 4;
    public double LiveEntryBodyHeight => _height < 660 ? 88 : 102;
    public bool HasLiveValidationText => LiveValidationText.Length > 0;
    public IReadOnlyList<LiveEntrySubject> LiveSubjects { get; private set; } = [];
    public IReadOnlyList<EntryRow> LiveTargets { get; private set; } = [];
    public bool HasLiveSubject => LiveTargets.Count > 0;
    public bool HasSingleLiveTarget => LiveTargets.Count == 1;
    public bool HasMultipleLiveTargets => LiveTargets.Count > 1;
    public string SingleLiveTargetLabel => HasSingleLiveTarget ? LiveTargets[0].Scope : "";
    public ICommand SelectLiveSubjectCommand { get; private set; } = null!;
    public string LiveOnlineText => _liveReachable && !HasNoticeStatus ? "草稿保存在本机" :
        "可离线编辑 · 提交前重新核对学校范围";
    public IReadOnlyList<EntryRow> LiveChoices { get; private set; } = [];
    public ICommand SelectLiveChoiceCommand { get; private set; } = null!;
    public ICommand RetryLiveCommand { get; private set; } = null!;

    public string OptionalText
    {
        get => _liveSelected?.Optional ?? "";
        set { if (ReadSelectedLive() is { } draft) StageLive(draft with { Optional = value ?? "" }); }
    }
    public string BringText
    {
        get => _liveSelected?.Bring ?? "";
        set
        {
            if (ReadSelectedLive() is { } draft)
                StageLive(draft with { Bring = value ?? "", BringDate = string.IsNullOrWhiteSpace(value) ? "" : draft.BringDate });
        }
    }
    public string BringDateText
    {
        get => _liveSelected?.BringDate ?? "";
        set { if (ReadSelectedLive() is { } draft) StageLive(draft with { BringDate = value ?? "" }); }
    }
    public DateTime? BringDateValue
    {
        get => DateOnly.TryParseExact(BringDateText, "yyyy-MM-dd", out var value) ? value.ToDateTime(TimeOnly.MinValue) : null;
        set => BringDateText = value?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }
    public bool HasBringText => !string.IsNullOrWhiteSpace(BringText);

    private void InitializeLiveEntry(string profile)
    {
        _entryProfile = profile;
        SelectLiveSubjectCommand = Command(value =>
        {
            var subject = (LiveEntrySubject)value!;
            if (subject.Id == _liveSubjectId || !FlushDrafts()) return;
            SetLiveSubject(subject.Id);
            UpdateLiveEntry();
        }, value => Editing && value is LiveEntrySubject subject && LiveSubjects.Contains(subject));
        SelectLiveChoiceCommand = Command(value =>
        {
            if (!FlushDrafts()) return;
            _liveSelected = (EntryRow)value!;
            UpdateLiveEntry();
        }, value => Editing && value is EntryRow row && LiveTargets.Contains(row));
        RetryLiveCommand = Command(value =>
        {
            Guid requestId = ((EntryRow)value!).LiveOperation!.RequestId;
            if (_confirmRetry != requestId)
            {
                _confirmRetry = requestId;
                SetFeedback("确认后按同一个编号发送原作业。");
                UpdateLiveEntry();
                return;
            }
            _confirmRetry = null;
            _ = RunLiveBatchAsync(requestId);
        },
            value => ShowingResults && _liveJob is null && value is EntryRow { LiveOperation: { } operation } &&
                (operation.State == SchoolEntryState.Unsent ||
                 operation.State == SchoolEntryState.Pending && _checkedMissing == operation.RequestId));
        SyncLiveBinding();
    }

    private void SyncLiveBinding()
    {
        if (_liveScreen == _noticeScreen) return;
        if (_liveWorkspace is not null && !FlushDrafts()) return;
        StopLiveRequests();
        if (ShowLiveEntry && EntryOpen) ChangeSection(Section.Board);
        _liveScreen = _noticeScreen;
        _liveReachable = false;
        _liveCapabilityKnown = false;
        _liveContext = null;
        _liveWorkspace = null;
        RebuildLiveChoices();
        if (_liveScreen is { Session: { } session } saved)
            RunLocal(() => ApplyLiveContext(saved, SchoolEntryContextCache.Load(_entryProfile, saved.Origin, session)),
                clearFeedback: false);
        UpdateLiveEntry();
    }

    private void StopLiveRequests()
    {
        _liveRead?.Cancel();
        _liveRead = null;
        _liveJob?.Cancel();
        _liveJob = null;
    }

    private async Task RefreshLiveContextAsync()
    {
        SyncLiveBinding();
        if (_liveRead is not null || _liveJob is not null || _liveScreen is not { Session: { } session } saved ||
            saved != _noticeScreen) return;
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        _liveRead = request;
        try
        {
            var context = await _noticeClient.ReadEntryContextAsync(new Uri(saved.Origin), session, request.Token);
            if (_liveRead != request || saved != _noticeScreen || _liveJob is not null) return;
            _liveReachable = true;
            _liveCapabilityKnown = true;
            ApplyLiveContext(saved, context);
            if (context is not null)
                RunLocal(() => SchoolEntryContextCache.Save(_entryProfile, saved.Origin, session, context), clearFeedback: false);
        }
        catch (Exception error) when (IsNoticeReadError(error) || IsStorageError(error))
        {
            if (_liveRead == request) _liveReachable = false;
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

    private void ApplyLiveContext(SavedNoticeScreen saved, SchoolEntryContext? context)
    {
        if (saved != _noticeScreen) return;
        if (_liveWorkspace is not null && !FlushDrafts()) return;
        var previous = _liveContext;
        _liveContext = context;
        UpdateLiveDate();
        if (_liveWorkspace is not null && (previous is null || context is null || !previous.Choices.SequenceEqual(context.Choices)))
            RebuildLiveChoices();
        if (context is null && EntryOpen && ShowLiveEntry)
            ChangeSection(Section.Board);
    }

    private void UpdateLiveDate()
    {
        if (_liveContext is null || _liveScreen is null)
        {
            _liveWorkspace = null;
            RebuildLiveChoices();
        }
        else
        {
            var scope = _liveContext.Scope(new Uri(_liveScreen.Origin), _boardDate);
            if (_liveWorkspace?.Scope != scope)
            {
                _liveWorkspace = null;
                RunLocal(() => _liveWorkspace = new SchoolEntryWorkspace(_entryProfile, scope), clearFeedback: false);
                _checkedMissing = null;
                _confirmRetry = null;
                RebuildLiveChoices();
            }
        }
        UpdateLiveEntry();
    }

    private void RebuildLiveChoices()
    {
        var selected = _liveSelected?.LiveChoice;
        LiveChoices = (_liveContext?.Choices ?? []).Select(NewLiveRow).ToArray();
        LiveSubjects = LiveChoices.GroupBy(row => row.SubjectInfo.Id, StringComparer.Ordinal)
            .Select(group => new LiveEntrySubject(group.Key, group.First().Subject)).ToArray();
        string? subjectId = LiveSubjects.Any(subject => subject.Id == _liveSubjectId) ? _liveSubjectId :
            LiveSubjects.Count == 1 ? LiveSubjects[0].Id : null;
        SetLiveSubject(subjectId, selected);
        Changed(nameof(LiveChoices));
        Changed(nameof(LiveSubjects));
        Changed(nameof(LiveSubjectColumns));
    }

    private void SetLiveSubject(string? subjectId, SchoolEntryChoice? selected = null)
    {
        _liveSubjectId = subjectId;
        LiveTargets = LiveChoices.Where(row => row.SubjectInfo.Id == subjectId).ToArray();
        _liveSelected = LiveTargets.FirstOrDefault(row => row.LiveChoice == selected) ??
            (LiveTargets.Count == 1 ? LiveTargets[0] : null);
        foreach (string property in new[] { nameof(LiveTargets), nameof(HasLiveSubject), nameof(HasSingleLiveTarget),
            nameof(HasMultipleLiveTargets), nameof(SingleLiveTargetLabel) })
            Changed(property);
    }

    private static EntryRow NewLiveRow(SchoolEntryChoice choice) => new(new Subject(choice.SubjectId, choice.Subject,
        choice.TargetId, (choice.IsCourseGroup ? "走班 · " : "行政班 · ") + choice.Target)) { LiveChoice = choice };

    private SchoolEntryDraft? ReadSelectedLive()
    {
        if (!CanEditLiveDraft || _liveSelected?.LiveChoice is not { } choice) return null;
        return DraftFor(choice) ?? new(choice.SubjectId, choice.TargetId, "", "", "", "");
    }

    private SchoolEntryDraft? DraftFor(SchoolEntryChoice choice) => _liveWorkspace?.Drafts.SingleOrDefault(draft =>
        draft.SubjectId == choice.SubjectId && draft.TargetId == choice.TargetId);

    private void StageLive(SchoolEntryDraft draft)
    {
        if (_liveWorkspace is null || !CanEditLiveDraft || DraftFor(_liveSelected!.LiveChoice!) == draft) return;
        _liveWorkspace.Stage(draft);
        _draftTimer.Stop();
        _draftTimer.Start();
        UpdateLiveEntry();
    }

    private bool CanReviewLive => (!Editing || !HasMultipleLiveTargets || _liveSelected is not null) &&
        _liveWorkspace is { } workspace && workspace.Drafts.Count > 0 &&
        workspace.Drafts.All(draft => draft.IsValid && LiveChoices.Any(row =>
            row.SubjectInfo.Id == draft.SubjectId && row.SubjectInfo.TargetId == draft.TargetId));

    private EntryRow[] LiveResultRows => _liveWorkspace?.Results.Select(operation =>
    {
        EntryRow row = NewLiveRow(operation.Choice);
        row.UpdateLive(operation.Draft, false, operation,
            operation.State == SchoolEntryState.Unsent || operation.RequestId == _checkedMissing,
            operation.RequestId == _confirmRetry);
        return row;
    }).OrderByDescending(row => row.HasPending).ToArray() ?? [];

    private void UpdateLiveEntry()
    {
        if (!ShowLiveEntry) { Changed(nameof(ShowEntryAction)); return; }
        foreach (var row in LiveChoices)
            row.UpdateLive(DraftFor(row.LiveChoice!), row == _liveSelected);
        foreach (var subject in LiveSubjects)
            subject.Update(subject.Id == _liveSubjectId, LiveChoices.Any(row =>
                row.SubjectInfo.Id == subject.Id && DraftFor(row.LiveChoice!) is not null));
        _editorText = _liveSelected?.Body ?? "";
        foreach (string property in new[] { nameof(EditorText), nameof(OptionalText), nameof(BringText), nameof(BringDateText),
            nameof(HasBringText), nameof(BringDateValue), nameof(SubmitEntryLabel), nameof(CanEditLiveDraft), nameof(ShowLiveChoices), nameof(LiveTargetLabel), nameof(EntryRows), nameof(ResultRows), nameof(ReviewRows), nameof(CanReview), nameof(CanSubmit),
            nameof(HasPendingRows), nameof(SubmittedCount), nameof(ResultSummary), nameof(EntryActionLabel),
            nameof(ShowEntryAction), nameof(ShowLiveEntry), nameof(LiveSheetTitle), nameof(LiveSheetContext), nameof(LiveOnlineText),
            nameof(ScopeLabel), nameof(TargetLabel), nameof(HasLiveValidationText), nameof(ShowEntryHeaderClose),
            nameof(ActiveSubject), nameof(LiveValidationText) })
            Changed(property);
        RaiseCommandStates();
    }

    public string LiveValidationText
    {
        get
        {
            if (HasMultipleLiveTargets && _liveSelected is null) return "请选择发布到哪个教学班。";
            return _liveSelected?.LiveChoice is { } choice && DraftFor(choice) is { IsBringDateValid: false }
                ? "有需带物品时，请填写有效携带日期（YYYY-MM-DD）。" : "";
        }
    }

    private async Task RunLiveBatchAsync(Guid? retry = null)
    {
        if (_liveJob is not null || _liveScreen is not { Session: { } session } saved || saved != _noticeScreen ||
            _liveWorkspace is not { } workspace || _liveContext is not { } original) return;
        using var operation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _liveJob = operation;
        bool sent = false;
        UpdateLiveEntry();
        try
        {
            Uri origin = new(saved.Origin);
            SchoolEntryContext? fresh = await _noticeClient.ReadEntryContextAsync(origin, session, operation.Token);
            if (_liveJob != operation || saved != _noticeScreen || workspace != _liveWorkspace) return;
            if (fresh is null || fresh.Scope(origin, workspace.Scope.Date) != workspace.Scope ||
                fresh.CredentialVersion != original.CredentialVersion)
            {
                SetFeedback("学校录入范围已变化。原草稿保留，请重新核对目标。");
                ApplyLiveContext(saved, fresh);
                return;
            }
            var targets = retry is { } existing
                ? workspace.Results.Where(item => item.RequestId == existing).Select(item => item.Choice).ToArray()
                : LiveChoices.Where(row => DraftFor(row.LiveChoice!) is not null).Select(row => row.LiveChoice!).ToArray();
            if (targets.Length == 0 || targets.Any(target => !fresh.Choices.Contains(target)))
            {
                SetFeedback("科目或走班去向已变化。原草稿保留，请向学校核对。");
                ApplyLiveContext(saved, fresh);
                return;
            }
            _liveReachable = true;
            if (retry is null)
            {
                workspace.Queue(fresh.Choices);
                ChangeSection(Section.Results);
            }
            var requests = workspace.Results.Where(item => retry is null
                ? item.State == SchoolEntryState.Unsent : item.RequestId == retry).ToArray();
            foreach (var item in requests)
            {
                if (_liveJob != operation || saved != _noticeScreen || operation.IsCancellationRequested) break;
                var sending = workspace.Begin(item.RequestId);
                UpdateLiveEntry();
                try
                {
                    await _noticeClient.SubmitEntryAsync(origin, session, workspace.Scope, sending, operation.Token);
                    if (_liveJob != operation || saved != _noticeScreen || workspace != _liveWorkspace) return;
                    workspace.Accept(item.RequestId);
                    sent = true;
                }
                catch (SchoolNoticeException error) when (IsDefinitiveRejection(error))
                {
                    if (_liveJob != operation || saved != _noticeScreen || workspace != _liveWorkspace) return;
                    if (item.State == SchoolEntryState.Pending)
                        SetFeedback("学校拒绝了再次发送。原操作仍需核对。");
                    else workspace.Reject(item.RequestId, DescribeRejection(error.Code));
                }
                catch (Exception error) when (IsNoticeReadError(error))
                {
                    if (_liveJob == operation && saved == _noticeScreen)
                        SetFeedback("有原操作待核实。其余尚未开始的作业保存在本机。");
                    break;
                }
            }
        }
        catch (Exception error) when (IsNoticeReadError(error) || IsStorageError(error))
        {
            if (_liveJob == operation && saved == _noticeScreen)
                SetFeedback("暂时无法核对学校范围或保存本机记录。草稿和已有操作编号已保留。");
        }
        finally
        {
            if (_liveJob == operation)
            {
                _liveJob = null;
                if (sent) RequestLiveBoardRefresh();
                UpdateLiveEntry();
            }
        }
    }

    private async Task VerifyLiveAsync(SchoolEntryOperation item)
    {
        if (_liveJob is not null || _liveScreen is not { Session: { } session } saved || saved != _noticeScreen ||
            _liveWorkspace is not { } workspace || item.State != SchoolEntryState.Pending) return;
        using var operation = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        _liveJob = operation;
        _confirmRetry = null;
        UpdateLiveEntry();
        try
        {
            var receipt = await _noticeClient.FindEntryAsync(new Uri(saved.Origin), session, item.RequestId, operation.Token);
            if (_liveJob != operation || saved != _noticeScreen || workspace != _liveWorkspace) return;
            if (receipt?.Matches(workspace.Scope, item) == true)
            {
                workspace.Accept(item.RequestId, recovered: true);
                _checkedMissing = null;
                SetFeedback("");
                RequestLiveBoardRefresh();
            }
            else
            {
                _checkedMissing = receipt is null ? item.RequestId : null;
                SetFeedback(receipt is null ? "暂未查到原编号，仍待核实。" : "回执范围与原提交不一致，仍待核实。");
            }
        }
        catch (Exception error) when (IsNoticeReadError(error) || IsStorageError(error))
        {
            if (_liveJob == operation && saved == _noticeScreen)
                SetFeedback("暂时无法核对原编号，待核实内容已保留。");
        }
        finally
        {
            if (_liveJob == operation)
            {
                _liveJob = null;
                UpdateLiveEntry();
            }
        }
    }

    private void RequestLiveBoardRefresh()
    {
        if (!_noticeRateLimited) _noticeNextRead = DateTimeOffset.UtcNow;
        if (CanRefreshNotices()) _ = ReadNoticesAsync();
    }

    private static bool IsDefinitiveRejection(SchoolNoticeException error) =>
        error.Status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or
            HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity &&
        error.Code.StartsWith("PUBLICATION_", StringComparison.Ordinal) ||
        error.Code is "SCREEN_TARGET_FORBIDDEN" or "SCREEN_SINGLE_TARGET_REQUIRED" or "DUPLICATE_ASSIGNMENT_SUSPECTED";

    private static string DescribeRejection(string code) => code switch
    {
        "DUPLICATE_ASSIGNMENT_SUSPECTED" => "学校发现相似作业，请核对板面。",
        "SCREEN_TARGET_FORBIDDEN" or "PUBLICATION_COURSE_GROUP_CHANGED" => "学校录入范围已变化。",
        "PUBLICATION_REQUEST_CONFLICT" => "原编号与学校记录不一致。",
        _ => "学校未保存这条作业，原草稿已保留。"
    };
}
