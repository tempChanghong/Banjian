using System.Globalization;
using System.Windows.Input;
using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    private sealed record LocalCardEdit(SchoolEntryChoice Choice, SchoolEntryDraft Original);

    private LocalBoardEdits? _localBoardEdits;
    private bool _localBoardEditsLoaded;
    private LocalCardEdit? _localCardEdit;

    public bool IsEditingBoardCard => _localCardEdit is not null || IsSchoolCardEditing;
    public bool ShowLiveSubjectPicker => !IsEditingBoardCard;
    public string LiveComposerHeading => CardEditChoice is { } choice ? $"修改作业 · {choice.Subject}" : "快速录入作业";
    private SchoolEntryChoice? CardEditChoice => _schoolCardEdit?.Choice ?? _localCardEdit?.Choice;
    private SchoolEntryDraft? CardEditDraft => IsSchoolCardEditing ? SchoolCardDraft : LocalCardDraft;

    public bool CanEditBoardCard(BoardCard card) => CanPickPublishedCard(card) ||
        (_schoolNotices && !PreviewReadOnly && !IsStudyCompanion && !IsStudyEdit &&
         card.RecordId.StartsWith("local:", StringComparison.Ordinal) &&
         CurrentDisplays().Any(d => !d.Accepted && $"local:{d.Id:N}" == card.RecordId));

    private bool CanPickPublishedCard(BoardCard card) => _schoolNotices ? CanOpenSchoolCardEdit(card) : !PreviewReadOnly &&
        _boardDate == TrialBoard.Scope.Date && _localBoardEdits is not null && FindLocalCardChoice(card) is not null;

    public bool ShowDetailEdit => !_readingPreparations && !IsStudyCompanion && !IsStudyEdit && !PreviewReadOnly &&
        Detail is { } card && AllCards.Contains(card) && CanEditBoardCard(card);

    public string DetailReadOnlyReason
    {
        get
        {
            if (_readingPreparations || Detail is not { } card || ShowDetailEdit) return "";
            if (IsStudyCompanion) return "自习展示中只能阅读作业。";
            if (PreviewReadOnly) return "当前为只读预览。";
            if (!_schoolNotices || IsStudyEdit) return "";
            if (ShowWaitingActions) return "请刷新作业板或向老师核实是否已撤下。关闭提示只影响本机。";
            if (card.RecordId.StartsWith("local:", StringComparison.Ordinal)) return "学校已接收，正在等待作业板刷新。";
            if (OfflineHomework is not null) return "这是上次同步的学校作业，联网后才能修改。";
            return _liveContext?.SupportsPublicationEditReceiptLookup != true
                ? "这台大屏当前只能阅读这条作业。"
                : "无法确认这条作业对应的班级或修改权限，仅可阅读。";
        }
    }

    public sealed record EditOption(BoardCard Card, string Label, string Summary);
    public IReadOnlyList<EditOption> EditOptions { get; private set; } = [];
    public bool PickingExisting { get; private set; }
    private BoardReadingScope _pickerScope;
    private bool CanSelectExisting => !IsEditingBoardCard && !IsStudyCompanion && !IsStudyEdit &&
        !PreviewReadOnly && !HasLiveJob && !ShowLiveRecovery && !LiveDestinationNeedsConfirmation &&
        _liveWorkspace?.Scope.Date == _boardDate;
    private bool MayPickExisting => EntryOpen && CanSelectExisting &&
        (Editing || (ShowNewEntryAction && !HasLiveDraftStorageError));
    public bool ShowBoardEditAction => !LiveComposerCompact && ShowNewEntryAction && CanSelectExisting && !HasLiveDraftStorageError &&
        AllCards.Any(CanPickPublishedCard);
    public string PickerReturnLabel => _section == Section.BoardPicker ? "返回作业板" : "返回录入";
    public ICommand OpenBoardEditsCommand { get; private set; } = null!;
    public bool ShowExistingAction => Editing && MayPickExisting && !LiveComposerCompact &&
        !HasLiveDraftStorageError && EditOptions.Count > 0;
    public ICommand PickExistingCommand { get; private set; } = null!;
    public ICommand EditExistingCommand { get; private set; } = null!;
    public ICommand ReturnToEntryCommand { get; private set; } = null!;

    private void InitializeExistingEdits()
    {
        OpenBoardEditsCommand = Command(_ =>
        {
            if (!FlushDrafts() || !ShowBoardEditAction) return;
            SchoolEditFocusPublicationId = null;
            SetLiveSaveNotice("");
            _pickerScope = ReadingScope;
            ChangeSection(Section.BoardPicker);
        }, _ => !EntryOpen && !NoticeCenterOpen && !HistoryOpen && !HasDetail && ShowBoardEditAction);
        PickExistingCommand = Command(_ =>
        {
            if (!FlushDrafts()) return;
            _pickerScope = ReadingScope;
            SetPickingExisting(true);
        }, _ => !PickingExisting && ShowExistingAction);
        ReturnToEntryCommand = Command(_ => LeaveExistingPicker(byUser: true), _ => PickingExisting);
        EditExistingCommand = Command(value =>
        {
            var option = (EditOption)value!;
            if (!FlushDrafts()) { LeaveExistingPicker(); return; }
            // Keep the new-entry draft in its own workspace. Never copy it to the selected publication.
            if (Editing) _lastClosedLiveDraft = HasSelectedLiveDraft ? EditableLiveSelection : null;
            _choosingDestination = false;
            _confirmRetry = null;
            OpenBoardCard(option.Card, fromPicker: true);
        }, value => PickingExisting && MayPickExisting && _pickerScope == ReadingScope && value is EditOption row &&
            EditOptions.Any(current => ReferenceEquals(current, row)) && CanEditBoardCard(row.Card));
    }

    private void LeaveExistingPicker(bool byUser = false)
    {
        if (!PickingExisting) return;
        if (_section == Section.BoardPicker)
        {
            if (byUser) LiveEntryClosingByUser?.Invoke();
            ChangeSection(Section.Board);
        }
        else SetPickingExisting(false);
    }

    private void SetPickingExisting(bool value)
    {
        if (PickingExisting == value) return;
        PickingExisting = value;
        Changed(nameof(PickingExisting));
        Changed(nameof(ShowRegularComposer));
        Changed(nameof(CanPublishLive));
        Changed(nameof(LiveComposerWidth));
        RaiseCommandStates();
    }

    private void RefreshEditOptions()
    {
        Changed(nameof(ShowDetailEdit));
        Changed(nameof(DetailReadOnlyReason));
        var rows = new List<EditOption>();
        if (EntryOpen && !IsEditingBoardCard && !PreviewReadOnly && !IsStudyCompanion && !IsStudyEdit)
        {
            foreach (var card in AllCards)
            {
                int position = PublicationNumber(card);
                if (!CanPickPublishedCard(card)) continue;
                string label = string.IsNullOrWhiteSpace(card.Group) ? card.Subject : $"{card.Subject} · {card.Group}";
                if (position > 0) label += $" · 第 {position} 条";
                string summary = string.IsNullOrWhiteSpace(card.Body) ? card.Title : card.Body;
                if (string.IsNullOrWhiteSpace(summary)) summary = card.Bring.Length > 0 ? $"需带 {card.Bring}" : "今日无作业";
                rows.Add(new(card, label, summary.ReplaceLineEndings(" ")));
            }
        }
        EditOptions = rows;
        Changed(nameof(EditOptions));
        Changed(nameof(ShowExistingAction));
        Changed(nameof(ShowBoardEditAction));
        if (rows.Count == 0 || _pickerScope != ReadingScope) LeaveExistingPicker();
    }

    private void LoadLocalCardEdits()
    {
        if (_localBoardEditsLoaded || _entryProfile.Length == 0) return;
        _localBoardEditsLoaded = true;
        RunLocal(() => _localBoardEdits = new(_entryProfile, TrialBoard.Scope.Date, _entryPreview), clearFeedback: false);
    }

    private SchoolEntryChoice? FindLocalCardChoice(BoardCard card)
    {
        if (IsDesignBoard) return DesignBoardSample.EditTarget(card);
        var sample = TrialBoard.Cards.FirstOrDefault(item => item.SubjectId == card.SubjectId && item.Group == card.Group);
        if (sample is null) return null;
        return SchoolEntryPreview.Context.Choices.FirstOrDefault(choice => choice.SubjectId == card.SubjectId &&
            (!choice.IsCourseGroup || choice.TargetId == "physics-a")) ??
            new(card.SubjectId, card.Subject, SchoolEntryPreview.Context.ClassId, SchoolEntryPreview.Screen.Session!.ClassName, false);
    }

    private void OpenBoardCard(BoardCard card, bool fromPicker = false)
    {
        if (PreviewReadOnly || NoticeCenterOpen || HistoryOpen || !AllCards.Contains(card)) return;
        if (fromPicker ? !MayPickExisting || !CanEditBoardCard(card) : EntryOpen) return;
        if (_schoolNotices && !fromPicker && CanEditBoardCard(card) && OpenDisplay(card)) return;
        if (_schoolNotices && CanOpenSchoolCardEdit(card))
        {
            OpenSchoolCardEdit(card);
            return;
        }
        if (!CanEditBoardCard(card) || FindLocalCardChoice(card) is not { } choice)
        {
            OpenDetailCommand.Execute(card);
            return;
        }

        // Board labels omit the year and seconds. Only sample cards without
        // a saved record need to seed an editor from their display text.
        _localCardEdit = new(choice, _localBoardEdits!.AppliedFor(choice) ?? CreateLocalCardDraft(card, choice));
        OpenEntry();
    }

    private SchoolEntryDraft? LocalCardDraft => _localCardEdit is { } edit
        ? _localBoardEdits?.DraftFor(edit.Choice) ?? edit.Original : null;

    private static SchoolEntryDraft CreateLocalCardDraft(BoardCard card, SchoolEntryChoice choice)
    {
        string date = DateOnly.TryParseExact($"{TrialBoard.Scope.Date.Year} 年 {card.BringDate}", "yyyy 年 M 月 d 日",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
        return new(choice.SubjectId, choice.TargetId, card.Body, card.Optional, card.Bring, date, ParseLocalDeadline(card.Deadline));
    }

    private static string ParseLocalDeadline(string deadline)
    {
        if (!DateTime.TryParseExact($"{TrialBoard.Scope.Date.Year} 年 {deadline}", "yyyy 年 M 月 d 日 HH:mm",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return "";
        return HomeworkQuickDeadlines.FormatUtcIso(new DateTimeOffset(parsed.Year, parsed.Month, parsed.Day,
            parsed.Hour, parsed.Minute, 0, HomeworkQuickDeadlines.SchoolOffset));
    }

    private BoardCard ApplyLocalCardEdit(BoardCard card)
    {
        if (FindLocalCardChoice(card) is not { } choice || _localBoardEdits?.AppliedFor(choice) is not { } draft)
            return card;
        string date = DateOnly.TryParseExact(draft.BringDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed) ? parsed.ToString("M 月 d 日", CultureInfo.InvariantCulture) : "";
        // Sample demo cards carry descriptive deadline labels (e.g. "下次走班前") rather than timestamps.
        // Preserve the original descriptive label unless a structured deadline was set or a timestamp was cleared.
        string deadline = !string.IsNullOrWhiteSpace(draft.DueAt)
            ? HomeworkQuickDeadlines.FormatDisplay(draft.DueAt)
            : ParseLocalDeadline(card.Deadline).Length > 0 ? "" : card.Deadline;
        return card with
        {
            Body = draft.Body, Optional = draft.Optional, Bring = draft.Bring, BringDate = date,
            Deadline = deadline
        };
    }

    private void StageLocalCardDraft(SchoolEntryDraft draft)
    {
        if (_localCardEdit is null || LocalCardDraft == draft) return;
        var previous = LocalCardDraft;
        _localBoardEdits!.Stage(draft);
        SetFeedback("");
        _draftTimer.Stop();
        _draftTimer.Start();
        if (!TryNotifySteadyDraftEdit(previous, draft)) UpdateLiveEntry();
    }

    private void SaveLocalCardDraft()
    {
        if (LocalCardDraft is not { IsValid: true } draft || !FlushDrafts() ||
            !RunLocal(() => _localBoardEdits!.Apply(draft))) return;
        UpdateBoard();
        CloseEntry();
        SetLiveSaveNotice("修改已保存到本机板面");
    }
}
