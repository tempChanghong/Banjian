using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    // Only keep identifying information for other days. Reopen the actual workspace on selection.
    internal sealed record RecoveryItem(SchoolEntryScope Scope, string SubjectLabel, string TargetLabel,
        Guid? RequestId, SchoolEntryChoice? Choice, SchoolEntryState? State, SchoolEditEntry? Edit)
    {
        public bool IsPending => Edit?.IsPending ?? State == SchoolEntryState.Pending;
        public bool Temporary => Scope.TermId == "local-only";
        public string Kind => Temporary ? "临时作业" : Edit is null ? "新录入" : "修改";
        public string DateLabel => $"{Scope.Date:yyyy年M月d日}";
        public string StatusLabel => IsPending ? "待核实" : State == SchoolEntryState.Unsent ? "未发送" : "本机草稿";
        public string AutomationId => Edit?.AutomationId ?? (RequestId is { } id
            ? $"LiveRecoveryEntry-{id:N}" : $"LiveDraftEntry-{Scope.Date:yyyyMMdd}-{Choice!.SubjectId}-{Choice.TargetId}");
        public string AccessibleLabel => $"{Kind}，{DateLabel}，{SubjectLabel}，{TargetLabel}，{StatusLabel}";
    }

    private SchoolEntryScope? _discoveredScope;
    private RecoveryItem[] _otherLiveEntries = [];
    public IReadOnlyList<RecoveryItem> RecoveryItems { get; private set; } = [];
    public bool ShowNewEntryAction => ShowEntryAction && _liveContext is { SupportsPublication: true };
    public bool ShowBoardRecovery => !PreviewReadOnly && !IsStudyCompanion && (RecoveryItems.Count > 0 || HasUnreadableSchoolEditWorkspaces);
    public bool CanOpenBoardRecovery => ShowBoardRecovery && !EntryOpen && !NoticeCenterOpen && !HistoryOpen && !HasLiveJob;
    public string BoardRecoveryLabel
    {
        get
        {
            if (RecoveryItems.Count == 0) return "本机记录";
            string label = RecoveryItems.All(i => i.IsPending) ? "待核实" :
                RecoveryItems.All(i => i.RequestId is null) ? "草稿" :
                RecoveryItems.All(i => i.State == SchoolEntryState.Unsent) ? "未发送" : "待处理";
            return $"{label} · {RecoveryItems.Count}";
        }
    }

    private void DiscoverLiveEntries(SchoolEntryScope? scope)
    {
        if (scope == _discoveredScope) return;
        _discoveredScope = null;
        _otherLiveEntries = [];
        if (scope is null) return;
        // Search the exact session-keyed temporary scope too. Never match by display name or binding alone.
        var temporary = _temporaryContext?.Scope(new Uri(scope.Origin), scope.Date);
        if (RunLocal(() => _otherLiveEntries = SchoolEntryWorkspace.DiscoverOtherDates(_entryProfile, scope, temporary)
            .SelectMany(file => ListLiveEntries(file.Scope, file.Results, file.Drafts, file.DraftLabels, file.Displays)).ToArray(),
            clearFeedback: false))
            _discoveredScope = scope;
    }

    private IEnumerable<RecoveryItem> ListLiveEntries(SchoolEntryScope scope,
        IReadOnlyList<SchoolEntryOperation> results, IReadOnlyList<SchoolEntryDraft> drafts,
        IReadOnlyList<SchoolEntryChoice> labels, IReadOnlyList<LocalDisplay> displays)
    {
        if (scope.TermId == "local-only")
        {
            foreach (var choice in _temporaryContext?.Choices ?? [])
                if (drafts.Any(d => d.SubjectId == choice.SubjectId && d.TargetId == choice.TargetId && d.HasInput) ||
                    displays.Any(d => d.Choice == choice))
                    yield return new(scope, choice.Subject, choice.Target, null, choice, null, null);
            yield break;
        }
        foreach (var result in results.Where(r => r.State is SchoolEntryState.Pending or SchoolEntryState.Unsent))
            yield return new(scope, result.Choice.Subject, result.Choice.Target, result.RequestId, result.Choice, result.State, null);
        foreach (var draft in drafts.Where(d => d.HasInput))
        {
            bool Matches(SchoolEntryChoice c) => c.SubjectId == draft.SubjectId && c.TargetId == draft.TargetId;
            if (results.Any(r => Matches(r.Choice) && r.State is SchoolEntryState.Pending or SchoolEntryState.Unsent)) continue;
            var choice = labels.FirstOrDefault(Matches) ?? results.FirstOrDefault(r => Matches(r.Choice))?.Choice ??
                new(draft.SubjectId, "原科目", draft.TargetId, "原班组", draft.TargetId != scope.ClassId);
            yield return new(scope, choice.Subject, choice.Target, null, choice, null, null);
        }
    }

    private void UpdateBoardRecovery()
    {
        var scope = ActiveSchoolEditScope;
        var current = scope is not null && _liveWorkspace is { } active && (active.Scope with { Date = scope.Date }) == scope
            ? active : null;
        // At midnight the active workspace still owns the previous date until the editor closes.
        DiscoverLiveEntries(current?.Scope ?? scope);
        var items = new List<RecoveryItem>();
        if (scope is not null && _liveContext is { } context)
        {
            IEnumerable<RecoveryItem> live = _otherLiveEntries;
            if (current is not null)
                live = live.Concat(ListLiveEntries(current.Scope, current.Results, current.Drafts, current.DraftLabels, current.Displays));
            if (current is not null && _temporaryBook is { } local && local.Scope != current.Scope)
                live = live.Concat(ListLiveEntries(local.Scope, local.Results, local.Drafts, local.DraftLabels, local.Displays));
            foreach (var item in live)
            {
                if (!context.SupportsPublication && !item.IsPending) continue;
                if (item.Temporary)
                {
                    if (IsCurrentTemporaryItem(item)) items.Add(item);
                    continue;
                }
                var choice = context.Choices.FirstOrDefault(c => SameLiveDestination(c, item.Choice!));
                items.Add(item.RequestId is null && choice is not null
                    ? item with { SubjectLabel = choice.Subject, TargetLabel = choice.Target, Choice = choice }
                    : item);
            }
            items.AddRange(SchoolEditEntries.Where(e => (e.Scope with { Date = scope.Date }) == scope)
                .Select(e => new RecoveryItem(e.Scope, e.SubjectLabel, e.TargetLabel, e.RequestId, null, null, e)));
        }
        var ordered = items.OrderByDescending(i => i.IsPending).ThenByDescending(i => i.Scope.Date)
            .ThenBy(i => i.Edit is not null).ThenBy(i => i.SubjectLabel).ThenBy(i => i.TargetLabel).ToArray();
        if (!RecoveryItems.SequenceEqual(ordered))
        {
            RecoveryItems = ordered;
            Changed(nameof(RecoveryItems));
        }
        Changed(nameof(ShowNewEntryAction));
        Changed(nameof(BoardRecoveryLabel));
        Changed(nameof(ShowBoardRecovery));
        Changed(nameof(CanOpenBoardRecovery));
    }

    internal bool OpeningReceipt { get; private set; }

    private bool IsCurrentTemporaryItem(RecoveryItem item) =>
        item.Temporary && _liveContext is { SupportsPublication: true } && _liveScreen == _noticeScreen &&
        _liveScreen is { } saved && _temporaryContext is { } local &&
        local.Scope(new Uri(saved.Origin), item.Scope.Date) == item.Scope &&
        item.Choice is { } choice && local.Choices.Contains(choice);

    internal void OpenRecovery(RecoveryItem item)
    {
        if (!CanOpenBoardRecovery || !RecoveryItems.Contains(item) || ActiveSchoolEditScope is not { } scope) return;
        if (item.Temporary && !TemporaryEntry)
        {
            if (!IsCurrentTemporaryItem(item) || !FlushDrafts()) return;
            if (item.Scope.Date != _boardDate) SelectBoardDate(item.Scope.Date, followToday: false);
            if (!IsCurrentTemporaryItem(item) || _temporaryBook?.Scope != item.Scope ||
                _liveWorkspace?.Scope != (scope with { Date = item.Scope.Date }) || !RecoveryItems.Contains(item)) return;
            // A matching subject is only a suggestion. Never infer a group or transfer on open.
            var matches = LiveSubjects.Where(s => s.Name == item.SubjectLabel).ToArray();
            _requestedTemporarySubject = item.Choice!.SubjectId;
            _liveDestinationToReview = null;
            _choosingDestination = false;
            _selectedLiveRecovery = _confirmRetry = null;
            SetLiveSubject(matches.Length == 1 ? matches[0].Id : null);
            SetFeedback(_liveSelected is null ? $"请选择{item.SubjectLabel}临时作业的科目和班级。" : "");
            UpdateLiveEntry();
            OpenEntry();
            return;
        }
        if ((item.Scope with { Date = scope.Date }) != scope) return;
        if (item.Edit is { } edit)
        {
            if (OpenSchoolEditEntryCommand.CanExecute(edit)) OpenSchoolEditEntryCommand.Execute(edit);
            return;
        }

        if (item.Choice is not { } choice || !FlushDrafts()) return;
        if (item.Scope.Date != _boardDate) SelectBoardDate(item.Scope.Date, followToday: false);
        if (_liveWorkspace is not { } workspace || workspace.Scope != item.Scope || ActiveSchoolEditScope != item.Scope ||
            !RecoveryItems.Contains(item)) return;

        // Lookup-only mode has no destinations. A disabled capability is not a revoked group.
        // Pin the receipt, leaving the draft picker empty until publication is restored.
        bool lookupOnly = _liveContext is not { SupportsPublication: true };
        _liveDestinationToReview = lookupOnly || IsLiveDestinationAvailable(choice) ? null : choice;
        SetLiveSubject(lookupOnly ? null : choice.SubjectId, choice);
        if (item.Temporary && DraftFor(choice) is null && SelectedDisplay is { } display)
            workspace.Stage(display.Draft, choice);
        _selectedLiveRecovery = item.RequestId;
        _confirmRetry = null;
        SetFeedback("");
        UpdateLiveEntry();
        OpeningReceipt = item.RequestId is not null;
        try { OpenEntry(); }
        finally { OpeningReceipt = false; }
    }
}
