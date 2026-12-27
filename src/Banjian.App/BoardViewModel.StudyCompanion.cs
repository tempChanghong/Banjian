using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    private readonly string? _studyClassName;
    private bool IsStudyCompanion => _studyClassName is not null;

    internal BoardViewModel(StudyBoardFrame frame)
    {
        _schoolClock = TimeProvider.System;
        _trialCards = [];
        _boardDate = frame.Date;
        _studyClassName = string.IsNullOrWhiteSpace(frame.ClassName) ? "本场自习" : frame.ClassName;
        AllCards = frame.Assignments.Select(item =>
            new BoardCard(item.Id, item.Subject, item.Title, item.Content, "", item.Group ?? "")).ToArray();
        Notices = (frame.Notices ?? []).Select((item, index) =>
            new SchoolNotice($"study-{index}", 1, item.Title, item.Content, "NORMAL", "", "", default, null)).ToArray();

        // This display takes an already-scoped snapshot. The normal workspace,
        // connection and writer commands are never initialized.
        OpenPreparationsCommand = OpenEntryCommand = ToggleBoardFullScreenCommand = CloseEntryCommand = Command(_ => { }, _ => false);
        OpenCardCommand = OpenDetailCommand = Command(OpenDetail, value => !NoticeCenterOpen && value is BoardCard card && AllCards.Contains(card));
        CloseDetailCommand = Command(_ => CloseDetail());

        OpenNoticesCommand = Command(_ => OpenStudyNotice(Notices.FirstOrDefault()), _ => HasNotice);
        OpenNoticeFromBoardCommand = Command(value => OpenStudyNotice((SchoolNotice)value!),
            value => value is SchoolNotice notice && Notices.Contains(notice));
        CloseNoticesCommand = Command(_ => CloseNotices());
        SelectNoticeCommand = Command(value => SelectNotice((SchoolNotice)value!),
            value => value is SchoolNotice notice && Notices.Contains(notice));
        InitializeBoardPresentation();
    }

    private void OpenStudyNotice(SchoolNotice? notice)
    {
        ClearDetail();
        SelectNotice(notice);
        NoticeCenterOpen = true;
        UpdateReadingSteps();
        Changed(nameof(NoticeCenterOpen));
    }
}
