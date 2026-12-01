using System.Globalization;
using System.Windows.Input;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    private static readonly DateTimeFormatInfo ChineseDate = CultureInfo.GetCultureInfo("zh-CN").DateTimeFormat;
    private DateOnly _boardDate = TrialBoard.Scope.Date;
    private bool _boardDistance;

    public bool ShowBoardCorrection => ShowDemoBoardNotice && ReferenceEquals(_trialCards, TrialBoard.Cards);
    public string BoardCorrectionText => TrialBoard.Correction;
    public int BoardNoticeColumn => ShowBoardCorrection ? 1 : 0;
    public int BoardNoticeColumnSpan => ShowBoardCorrection ? 1 : 2;
    public bool ShowDemoBoardNotice => ShowDemoEntry && _boardDate == TrialBoard.Scope.Date;
    public string BoardDockDate => $"{_boardDate.Month}/{_boardDate.Day}";
    public bool BoardDateIsToday => _boardDate == (_schoolNotices ? SchoolToday : TrialBoard.Scope.Date);
    public string BoardDockTodayLabel => BoardDateIsToday ? "今天" : "回到今天";
    private static DateOnly SchoolToday => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).DateTime);
    public bool ShowBoardDateNavigation => !_schoolNotices || _noticeScreen is not null;
    public string BoardEmptyText => _schoolNotices && _noticeSnapshot?.Date != _boardDate
        ? (_noticeScreen is null ? "连接学校后查看作业" : "尚未取得这一天的作业")
        : BoardDateIsToday ? "今天还没有作业" : "这一天还没有作业";
    public bool BoardOnePageActive => !_boardDistance;
    public bool BoardDistanceActive => _boardDistance;
    internal bool? OnePageLayoutReplay { get; private set; }
    public string BoardPrimaryTabText => OnePageLayoutReplay.HasValue ? "一页模式" : "一页全文";
    public string BoardSecondaryTabText => OnePageLayoutReplay.HasValue ? "适应模式" : "远观";
    public bool BoardPrimaryTabActive => OnePageLayoutReplay ?? BoardOnePageActive;
    public bool BoardSecondaryTabActive => !BoardPrimaryTabActive;
    public ICommand BoardPrimaryTabCommand { get; private set; } = null!;
    public ICommand BoardSecondaryTabCommand { get; private set; } = null!;
    public ICommand PreviousBoardDateCommand { get; private set; } = null!;
    public ICommand TodayBoardDateCommand { get; private set; } = null!;
    public ICommand NextBoardDateCommand { get; private set; } = null!;
    public ICommand BoardOnePageCommand { get; private set; } = null!;
    public ICommand BoardDistanceCommand { get; private set; } = null!;
    public ICommand OpenBoardSchoolConnectionCommand { get; private set; } = null!;

    private void InitializeBoardPresentation()
    {
        PreviousBoardDateCommand = Command(_ => ChangeBoardDate(_boardDate.AddDays(-1)),
            _ => ShowBoardDateNavigation && !EntryOpen && !_noticeConnectionOpen && _boardDate > DateOnly.MinValue);
        TodayBoardDateCommand = Command(_ => ChangeBoardDate(_schoolNotices ? SchoolToday : TrialBoard.Scope.Date),
            _ => ShowBoardDateNavigation && !EntryOpen && !_noticeConnectionOpen);
        NextBoardDateCommand = Command(_ => ChangeBoardDate(_boardDate.AddDays(1)),
            _ => ShowBoardDateNavigation && !EntryOpen && !_noticeConnectionOpen && _boardDate < DateOnly.MaxValue);
        BoardOnePageCommand = Command(_ => SetBoardDistance(false));
        BoardDistanceCommand = Command(_ => SetBoardDistance(true));
        BoardPrimaryTabCommand = Command(_ => SelectBoardTab(true));
        BoardSecondaryTabCommand = Command(_ => SelectBoardTab(false));
        OpenBoardSchoolConnectionCommand = Command(_ =>
        {
            OpenNoticesCommand.Execute(null);
            OpenNoticeConnectionCommand.Execute(null);
        });
    }

    private void ChangeBoardDate(DateOnly date)
    {
        if (_boardDate == date) return;
        _boardDate = date;
        if (_schoolNotices)
        {
            SetFeedback("");
            SetLiveSaveNotice("");
            UpdateLiveDate();
        }
        ClearDetail();
        UpdateBoard();
        foreach (string property in new[] { nameof(BoardDateText), nameof(BoardDockDate), nameof(BoardDockTodayLabel), nameof(BoardDateIsToday), nameof(BoardEmptyText),
            nameof(ShowBoardCorrection), nameof(ShowDemoBoardNotice), nameof(BoardNoticeColumn), nameof(BoardNoticeColumnSpan) })
            Changed(property);
        if (_schoolNotices)
        {
            CancelNoticeRequest();
            if (!_noticeRateLimited) _noticeNextRead = DateTimeOffset.UtcNow;
            SetNoticeStatus("正在读取所选日期的作业");
            if (CanRefreshNotices()) _ = ReadNoticesAsync();
        }
        RaiseCommandStates();
    }

    private void SetBoardDistance(bool value)
    {
        if (_boardDistance == value) return;
        _boardDistance = value;
        Changed(nameof(BoardOnePageActive));
        Changed(nameof(BoardDistanceActive));
        Changed(nameof(BoardPrimaryTabActive));
        Changed(nameof(BoardSecondaryTabActive));
    }

    internal void SetLayoutModeReplay(bool onePage)
    {
        if (OnePageLayoutReplay == onePage) return;
        OnePageLayoutReplay = onePage;
        foreach (string name in new[] { nameof(OnePageLayoutReplay), nameof(BoardPrimaryTabText),
            nameof(BoardSecondaryTabText), nameof(BoardPrimaryTabActive), nameof(BoardSecondaryTabActive) })
            Changed(name);
    }

    private void SelectBoardTab(bool primary)
    {
        if (OnePageLayoutReplay.HasValue) SetLayoutModeReplay(primary);
        else SetBoardDistance(!primary);
    }
}
