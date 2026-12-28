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
    private bool TemporaryEntry => _temporaryContext is not null && _liveContext == _temporaryContext;
    private LocalCheck? _comparison;
    private sealed record LocalCheck(SchoolEntryScope Scope, long Credential, SchoolEntryChoice Choice,
        SchoolEntryDraft Draft, Guid? DisplayId, SchoolAssignment[] Matches);

    public ICommand DisplayLocalCommand { get; private set; } = null!;
    public ICommand ReviewLocalCommand { get; private set; } = null!;
    public ICommand WithdrawLocalCommand { get; private set; } = null!;
    public ICommand KeepLocalCommand { get; private set; } = null!;
    public ICommand AppendLocalCommand { get; private set; } = null!;
    public ICommand ImportLocalCommand { get; private set; } = null!;
    public bool ShowLocalReview => _comparison is not null && Editing;
    public bool ShowRegularComposer => !PickingExisting && !ShowLocalReview;
    public bool ShowLocalActions => _schoolNotices && !PreviewReadOnly && !IsStudyCompanion &&
        Editing && !PickingExisting && !IsEditingBoardCard && ShowLiveWriting && _liveSelected?.LiveChoice is { } c &&
        _liveScreen == _noticeScreen && _liveScreen is not null && _liveContext is { SupportsPublication: true } &&
        _liveWorkspace is not null && IsLiveDestinationAvailable(c);
    private LocalDisplay? SelectedDisplay => _liveSelected?.LiveChoice is { } choice
        ? _liveWorkspace?.Displays.FirstOrDefault(d => !d.Accepted && d.CredentialVersion == _liveContext?.CredentialVersion && SameLiveDestination(d.Choice, choice)) : null;
    public bool HasLocalDisplay => ShowLocalActions && SelectedDisplay is not null;
    private bool LocalDraftOnly => _liveSelected?.LiveChoice is { } c && _liveWorkspace?.Destination(c)?.LocalOnly == true;
    public bool ShowDraftReviewAction => ShowLocalActions && !TemporaryEntry && !HasLocalDisplay && LocalDraftOnly;
    public string ComparisonLocalLabel => _comparison?.DisplayId is null ? "本机草稿" : "本机展示";
    public bool PreferLocalDisplay => ShowLocalActions && !HasLiveJob && (TemporaryEntry ||
        SelectedDisplay is { } shown && shown.Draft != DraftFor(shown.Choice) ||
        !HasLocalDisplay && (LocalDraftOnly || !_liveReachable || HasNoticeStatus));
    public string DisplayLocalLabel => HasLocalDisplay ? "更新本机展示" : "在本机展示";
    public string LocalHelp => TemporaryEntry ? "尚无学校科目缓存。联网后请选好科目和班级，再带入本机作业。"
        : HasLocalDisplay ? "编辑不会改变大屏。更新展示后，可核对并发布到学校。"
        : ShowDraftReviewAction ? "草稿只保存在本机。发布前请核对学校作业。"
        : "仅在这台大屏显示。联网后由你确认发布。";
    public string ComparisonHeading => $"核对作业 · {LiveSaveDestination}";
    public string ComparisonLocal => _comparison is { } check ? Describe(check.Draft) : "";
    public string ComparisonSchool => _comparison is not { } check ? "" : check.Matches.Length == 0
        ? "未查到同科作业" : string.Join("\n\n", check.Matches.Select(a =>
            JoinDetails(a.Title, a.Publication is null && a.CourseGroups.Length == 0 ? "未标明班级" : a.CourseGroups, a.NoHomework ? "无作业" : "", a.Content,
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
        DisplayLocalCommand = Command(_ => ChangeDisplay(false), _ => ShowLocalActions && !ShowLocalReview && CanSaveLocally);
        ReviewLocalCommand = Command(_ =>
        {
            if (_liveSelected?.LiveChoice is { } choice && FlushDrafts()) _ = PublishLiveAsync(choice);
        }, _ => ShowDraftReviewAction && !ShowLocalReview && CanSaveLocally);
        WithdrawLocalCommand = Command(_ => ChangeDisplay(true), _ => HasLocalDisplay && !HasLiveJob);
        KeepLocalCommand = Command(_ => CloseEntry(), _ => ShowLocalReview && !HasLiveJob);
        AppendLocalCommand = Command(_ =>
        {
            if (_comparison is { } check && FlushDrafts()) _ = PublishLiveAsync(check.Choice, confirmed: check);
        }, _ => ShowLocalReview && CanSaveLocally && !TemporaryEntry);
        ImportLocalCommand = Command(value => ImportTemporary((TemporaryItem)value!),
            value => CanImportTemporary && value is TemporaryItem item && TemporaryItems.Contains(item));
    }

    private void LoadEntryCache(SavedNoticeScreen saved, SchoolScreenSession session)
    {
        _temporaryContext = SchoolEntryContextCache.LocalCatalogue(saved.Origin, session);
        SchoolEntryContext? cached = null;
        RunLocal(() => cached = SchoolEntryContextCache.Load(_entryProfile, saved.Origin, session), clearFeedback: false);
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

    internal sealed record TemporaryItem(SchoolEntryDraft Draft, string Label);
    public IReadOnlyList<TemporaryItem> TemporaryItems
    {
        get
        {
            if (TemporaryEntry || _temporaryBook is not { } book || _liveSelected?.LiveChoice is not { } choice) return [];
            return book.Drafts.Concat(book.Displays.Select(d => d.Draft)).DistinctBy(d => d.SubjectId)
                .Select(d => new TemporaryItem(d, $"带入{d.SubjectId.Replace("local:", "", StringComparison.Ordinal)} → {choice.Subject} · {choice.Target}   {d.Body}"))
                .ToArray();
        }
    }
    public bool CanImportTemporary => ShowLocalActions && !TemporaryEntry && !HasLiveJob && CanEditLiveDraft &&
        !HasSelectedLiveDraft && _liveSelected?.LiveChoice is { } selected &&
        !_liveWorkspace!.Displays.Any(d => SameLiveDestination(d.Choice, selected)) && TemporaryItems.Count > 0;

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
            if (item.CredentialVersion == context.CredentialVersion && IsLiveDestinationAvailable(item.Choice))
                yield return item;
        if (!TemporaryEntry && _temporaryBook is not null &&
            _temporaryBook.Scope == _temporaryContext?.Scope(new Uri(_liveScreen.Origin), _boardDate))
            foreach (var item in _temporaryBook.Displays) yield return item;
    }

    private BoardCard[] SchoolAndLocalCards()
    {
        var official = _noticeSnapshot is { } snapshot && snapshot.Date == _boardDate
            ? snapshot.Assignments.Select(SchoolCard) : [];
        return [..official, ..CurrentDisplays().Select(item =>
        {
            var draft = item.Draft;
            string state = item.Accepted ? "已发布 · 等待刷新" :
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
        a.Draft == b.Draft && a.DisplayId == b.DisplayId && a.Matches.SequenceEqual(b.Matches);

    private void NotifyOffline()
    {
        if (_comparison is { } c && (!ShowLocalActions || _liveWorkspace?.Scope != c.Scope ||
            _liveContext?.CredentialVersion != c.Credential || _liveSelected?.LiveChoice != c.Choice ||
            SelectedDisplay?.Id != c.DisplayId || DraftFor(c.Choice) != c.Draft)) _comparison = null;
        foreach (var property in new[] { nameof(ShowLocalReview), nameof(ShowRegularComposer), nameof(ShowLocalActions),
            nameof(PreferLocalDisplay), nameof(HasLocalDisplay), nameof(DisplayLocalLabel), nameof(LocalHelp), nameof(ComparisonHeading),
            nameof(ShowDraftReviewAction), nameof(ComparisonLocalLabel), nameof(ComparisonLocal), nameof(ComparisonSchool),
            nameof(TemporaryItems), nameof(CanImportTemporary) })
            Changed(property);
    }
}
