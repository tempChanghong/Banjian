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
    private bool _liveExtrasOpen;

    public bool ShowLiveEntry => _schoolNotices;
    public bool ShowEntryAction => ShowDemoEntry || _liveWorkspace is not null && _noticeScreen is not null &&
        (_liveContext is { Choices.Length: > 0 } || _liveWorkspace.HasUnresolved);
    public bool ShowLiveChoices => !_keyboardOpen || _liveSelected is null;
    public bool IsLiveComposerWide => _width >= 1100 && ShowLiveChoices;
    public bool ShowLiveNarrowExtras => ShowLiveChoices && !IsLiveComposerWide && !_liveExtrasOpen;
    public bool ShowLiveExtras => IsLiveComposerWide || _liveExtrasOpen;
    public bool ShowLiveStage => IsLiveComposerWide || !_liveExtrasOpen;
    public bool ShowLiveExtrasClose => !IsLiveComposerWide && _liveExtrasOpen;
    public double LiveRailWidth => IsLiveComposerWide ? 240 : 188;
    public int LiveExtrasColumn => IsLiveComposerWide ? 3 : 2;
    public string LiveOptionalSummary => string.IsNullOrWhiteSpace(OptionalText) ? "选做" : $"选做 · {OptionalText.Trim()}";
    public string LiveBringSummary => !HasBringText ? "需带" : BringDateValue is { } date
        ? $"需带 · {date.Month}/{date.Day} {BringText.Trim()}" : $"需带 · {BringText.Trim()}";
    public bool HasLiveJob => _liveJob is not null;
    public bool CanEditLiveDraft => Editing && !HasLiveJob && _liveSelected?.LiveChoice is { } choice &&
        _noticeScreen == _liveScreen && _noticeScreen is not null && _liveWorkspace is { } workspace &&
        !workspace.Results.Any(item => item.Choice.SubjectId == choice.SubjectId &&
            item.Choice.TargetId == choice.TargetId && item.State is SchoolEntryState.Pending or SchoolEntryState.Unsent);
    public string LiveTargetLabel => _liveSelected is null ? "未选发布班级" : _liveSelected.Name;
    public string LiveComposerHeading => LiveSubjects.FirstOrDefault(subject => subject.IsSelected)?.Name ?? "作业正文";
    public string LiveBodyHint => _liveSubjectId is null ? "先选择科目" : HasMultipleLiveTargets && _liveSelected is null ?
        "先选择发布班级" : "写下作业正文…";
    public bool HasLiveValidationText => LiveValidationText.Length > 0;
    public bool CanPublishLive => CanEditLiveDraft && _liveWorkspace is { HasUnresolved: false } &&
        _liveSelected?.LiveChoice is { } choice && DraftFor(choice) is { IsValid: true };
    public IReadOnlyList<LiveEntrySubject> LiveSubjects { get; private set; } = [];
    public IReadOnlyList<EntryRow> LiveTargets { get; private set; } = [];
    public bool HasSingleLiveTarget => LiveTargets.Count == 1;
    public bool HasMultipleLiveTargets => LiveTargets.Count > 1;
    public string SingleLiveTargetLabel => HasSingleLiveTarget ? LiveTargets[0].Scope : "";
    public ICommand SelectLiveSubjectCommand { get; private set; } = null!;
    public ICommand PublishLiveCommand { get; private set; } = null!;
    public ICommand ToggleLiveExtrasCommand { get; private set; } = null!;
    public string LivePublishLabel => HasLiveJob ? "处理中…" : "发布作业";
    public string LiveStatus => HasFeedback ? Feedback :
        HasLiveJob ? (HasLiveRecovery ? "正在处理原操作…" : "正在发布…") :
        HasLiveValidationText ? LiveValidationText :
        _liveReachable && !HasNoticeStatus ? "草稿保存在本机" : "离线可继续编辑";
    public string LiveFooterStatus => $"{BoardDateText} · {LiveStatus}";
    public IReadOnlyList<EntryRow> LiveChoices { get; private set; } = [];
    public ICommand SelectLiveChoiceCommand { get; private set; } = null!;
    public ICommand RetryLiveCommand { get; private set; } = null!;
    public ICommand VerifyLiveCommand { get; private set; } = null!;
    public EntryRow? LiveRecovery { get; private set; }
    public bool HasLiveRecovery => LiveRecovery is not null;
    public bool ShowLiveRecovery => HasLiveRecovery && !HasLiveJob;

    public void KeepLiveExtrasForInput() => _liveExtrasOpen = true;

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
            SetFeedback("");
            _liveExtrasOpen = false;
            SetLiveSubject(subject.Id);
            UpdateLiveEntry();
        }, value => Editing && !HasLiveJob && value is LiveEntrySubject subject && LiveSubjects.Contains(subject));
        SelectLiveChoiceCommand = Command(value =>
        {
            if (!FlushDrafts()) return;
            SetFeedback("");
            _liveExtrasOpen = false;
            _liveSelected = (EntryRow)value!;
            UpdateLiveEntry();
        }, value => Editing && !HasLiveJob && value is EntryRow row && LiveTargets.Contains(row));
        PublishLiveCommand = Command(_ =>
        {
            if (_liveSelected?.LiveChoice is { } choice && FlushDrafts())
                _ = PublishLiveAsync(choice);
        }, _ => CanPublishLive);
        ToggleLiveExtrasCommand = Command(_ =>
        {
            _liveExtrasOpen = !_liveExtrasOpen;
            UpdateLiveEntry();
        }, _ => Editing && !IsLiveComposerWide && (_liveExtrasOpen || CanEditLiveDraft));
        VerifyLiveCommand = Command(value =>
        {
            if (((EntryRow)value!).LiveOperation is { } original) _ = VerifyLiveAsync(original);
        }, value => Editing && !HasLiveJob && value is EntryRow { LiveOperation: { State: SchoolEntryState.Pending } operation } &&
            operation.RequestId == LiveRecovery?.LiveOperation?.RequestId);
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
            _ = PublishLiveAsync(((EntryRow)value!).LiveOperation!.Choice, requestId);
        },
            value => Editing && !HasLiveJob && value is EntryRow { LiveOperation: { } operation } &&
                operation.RequestId == LiveRecovery?.LiveOperation?.RequestId &&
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
        _liveExtrasOpen = false;
        SetFeedback("");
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
    }

    private void SetLiveSubject(string? subjectId, SchoolEntryChoice? selected = null)
    {
        _liveSubjectId = subjectId;
        LiveTargets = LiveChoices.Where(row => row.SubjectInfo.Id == subjectId).ToArray();
        _liveSelected = LiveTargets.FirstOrDefault(row => row.LiveChoice == selected) ??
            (LiveTargets.Count == 1 ? LiveTargets[0] : null);
        foreach (string property in new[] { nameof(LiveTargets), nameof(HasSingleLiveTarget),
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
        if (!HasLiveRecovery) SetFeedback("");
        _draftTimer.Stop();
        _draftTimer.Start();
        UpdateLiveEntry();
    }

    private EntryRow? FindLiveRecovery()
    {
        var operation = _liveWorkspace?.Results.FirstOrDefault(item => item.State == SchoolEntryState.Pending) ??
            _liveWorkspace?.Results.FirstOrDefault(item => item.State == SchoolEntryState.Unsent);
        if (operation is null) return null;
        var row = NewLiveRow(operation.Choice);
        row.UpdateLive(operation.Draft, false, operation,
            operation.State == SchoolEntryState.Unsent || operation.RequestId == _checkedMissing,
            operation.RequestId == _confirmRetry);
        return row;
    }

    private void UpdateLiveEntry()
    {
        if (!ShowLiveEntry) { Changed(nameof(ShowEntryAction)); return; }
        foreach (var row in LiveChoices)
            row.UpdateLive(DraftFor(row.LiveChoice!), row == _liveSelected);
        foreach (var subject in LiveSubjects)
            subject.Update(subject.Id == _liveSubjectId, LiveChoices.Any(row =>
                row.SubjectInfo.Id == subject.Id && DraftFor(row.LiveChoice!) is not null));
        _editorText = _liveSelected?.Body ?? "";
        LiveRecovery = FindLiveRecovery();
        foreach (string property in new[] { nameof(EditorText), nameof(OptionalText), nameof(BringText),
            nameof(HasBringText), nameof(BringDateValue), nameof(CanEditLiveDraft), nameof(CanPublishLive),
            nameof(ShowLiveChoices), nameof(ShowLiveExtras), nameof(ShowLiveNarrowExtras), nameof(ShowLiveExtrasClose), nameof(ShowLiveStage),
            nameof(LiveOptionalSummary), nameof(LiveBringSummary), nameof(LiveTargetLabel), nameof(LiveComposerHeading),
            nameof(LiveBodyHint), nameof(LivePublishLabel), nameof(LiveFooterStatus), nameof(HasLiveJob), nameof(LiveRecovery), nameof(ShowLiveRecovery),
            nameof(ShowEntryAction), nameof(ShowLiveEntry), nameof(ScopeLabel), nameof(ActiveSubject), nameof(LiveValidationText) })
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

    private async Task PublishLiveAsync(SchoolEntryChoice choice, Guid? retry = null)
    {
        if (HasLiveJob || _liveScreen is not { Session: { } session } saved || saved != _noticeScreen ||
            _liveWorkspace is not { } workspace || _liveContext is not { } original) return;
        using var operation = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        _liveJob = operation;
        bool sent = false;
        bool posting = false;
        SetFeedback("");
        UpdateLiveEntry();
        bool IsCurrent() => _liveJob == operation && saved == _noticeScreen && workspace == _liveWorkspace;
        try
        {
            Uri origin = new(saved.Origin);
            SchoolEntryContext? fresh = await _noticeClient.ReadEntryContextAsync(origin, session, operation.Token);
            if (!IsCurrent()) return;
            if (fresh is null || fresh.Scope(origin, workspace.Scope.Date) != workspace.Scope ||
                fresh.CredentialVersion != original.CredentialVersion)
            {
                SetFeedback("发布范围已变化，草稿已保留。");
                ApplyLiveContext(saved, fresh);
                return;
            }
            if (!fresh.Choices.Contains(choice))
            {
                const string message = "学校已调整发布班级，草稿已保留。";
                if (retry is { } stale && workspace.Results.Any(item => item.RequestId == stale && item.State == SchoolEntryState.Unsent))
                    workspace.Reject(stale, message);
                SetFeedback(message);
                ApplyLiveContext(saved, fresh);
                return;
            }

            _liveReachable = true;
            var item = retry is { } existing
                ? workspace.Results.Single(result => result.RequestId == existing && result.Choice == choice)
                : workspace.Queue(choice);
            var sending = workspace.Begin(item.RequestId);
            posting = true;
            UpdateLiveEntry();
            try
            {
                await _noticeClient.SubmitEntryAsync(origin, session, workspace.Scope, sending, operation.Token);
                if (!IsCurrent()) return;
                workspace.Accept(item.RequestId);
                sent = true;
                _liveExtrasOpen = false;
                SetFeedback($"{choice.Subject}已发布到{choice.Target}");
            }
            catch (SchoolNoticeException error) when (IsDefinitiveRejection(error))
            {
                if (!IsCurrent()) return;
                if (item.State == SchoolEntryState.Pending)
                    SetFeedback("学校拒绝了再次发送。原操作仍待核实。");
                else
                {
                    string message = DescribeRejection(error.Code);
                    workspace.Reject(item.RequestId, message);
                    SetFeedback(message);
                }
            }
        }
        catch (Exception error) when (IsNoticeReadError(error) || IsStorageError(error))
        {
            if (!IsCurrent()) return;
            SetFeedback(posting ? "发布结果待核实。" : "暂时无法发布，草稿已保留。");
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
        SetFeedback("");
        UpdateLiveEntry();
        try
        {
            var receipt = await _noticeClient.FindEntryAsync(new Uri(saved.Origin), session, item.RequestId, operation.Token);
            if (_liveJob != operation || saved != _noticeScreen || workspace != _liveWorkspace) return;
            if (receipt?.Matches(workspace.Scope, item) == true)
            {
                workspace.Accept(item.RequestId, recovered: true);
                _checkedMissing = null;
                SetFeedback($"{item.Choice.Subject}已发布到{item.Choice.Target} · 原编号已查回");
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
