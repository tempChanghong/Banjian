using System.Globalization;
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

    public bool CanEditBoardCard(BoardCard card) => _schoolNotices ? CanOpenSchoolCardEdit(card) : !PreviewReadOnly &&
        _boardDate == TrialBoard.Scope.Date && _localBoardEdits is not null && FindLocalCardChoice(card) is not null;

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

    private void OpenBoardCard(BoardCard card)
    {
        if (PreviewReadOnly || EntryOpen || NoticeCenterOpen || !AllCards.Contains(card)) return;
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

        _localCardEdit = new(choice, CreateLocalCardDraft(card, choice));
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
