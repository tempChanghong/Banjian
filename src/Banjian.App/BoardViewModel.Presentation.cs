using System.Globalization;
using System.Windows.Input;
using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    private static readonly DateTimeFormatInfo ChineseDate = CultureInfo.GetCultureInfo("zh-CN").DateTimeFormat;
    private readonly TimeProvider _schoolClock;
    private DateOnly _boardDate = TrialBoard.Scope.Date;
    private bool _followSchoolToday = true;
    private DateOnly? _lastSchoolToday;
    private bool _boardDistance;
    private readonly BoardDisplayPreferences _boardDisplayPreferences;
    private bool _largeDistanceText;

    public bool ShowBoardCorrection => ShowDemoBoardNotice && ReferenceEquals(_trialCards, TrialBoard.Cards);
    public string BoardCorrectionText => TrialBoard.Correction;
    public int BoardNoticeColumn => ShowBoardCorrection ? 1 : 0;
    public int BoardNoticeColumnSpan => ShowBoardCorrection ? 1 : 2;
    public bool ShowDemoBoardNotice => !_schoolNotices && _boardDate == TrialBoard.Scope.Date;
    public string BoardDockDate => $"{_boardDate.Month}/{_boardDate.Day}";
    public bool BoardDateIsToday => _boardDate == (_schoolNotices ? SchoolToday : TrialBoard.Scope.Date);
    public string BoardDockTodayLabel => BoardDateIsToday ? "今天" : "回到今天";
    private DateOnly SchoolToday => DateOnly.FromDateTime(_schoolClock.GetUtcNow().ToOffset(TimeSpan.FromHours(8)).DateTime);
    private static string FormatBoardDate(DateOnly date) => $"{date.Month} 月 {date.Day} 日  {ChineseDate.GetDayName(date.DayOfWeek)}";
    public bool ShowBoardDateNavigation => !_schoolNotices || _noticeScreen is not null;
    public bool CanOpenBoardSchoolConnection => !_entryPreview;
    internal bool UsesClassroomLayout => _entryPreview || _schoolNotices;
    internal bool HasBoardForSelectedDate => !_schoolNotices || _noticeSnapshot?.Date == _boardDate;
    public string BoardEmptyText => !HasBoardForSelectedDate
        ? (_noticeScreen is null ? "连接学校后查看作业" : "尚未取得这一天的作业")
        : BoardDateIsToday ? "今天还没有作业" : "这一天还没有作业";
    internal BoardReadingScope ReadingScope => new(_boardDate, _schoolNotices, _noticeScreen?.Origin,
        _noticeScreen?.Session?.SchoolId, _noticeScreen?.Session?.BindingId);
    public bool BoardOnePageActive => !_boardDistance;
    public bool BoardDistanceActive => _boardDistance;
    public bool BoardDistanceStandardActive => !_largeDistanceText;
    public bool BoardDistanceLargeActive => _largeDistanceText;
    public string BoardDistancePreferenceNotice { get; private set; } = "";
    public bool HasBoardDistancePreferenceNotice => BoardDistancePreferenceNotice.Length > 0;
    internal bool? OnePageLayoutReplay { get; private set; }
    public string BoardPrimaryTabText => OnePageLayoutReplay.HasValue ? "一页模式" : "一页全文";
    public string BoardSecondaryTabText => OnePageLayoutReplay.HasValue ? "适应模式" : "远观";
    public bool BoardPrimaryTabActive => OnePageLayoutReplay ?? BoardOnePageActive;
    public bool BoardSecondaryTabActive => !BoardPrimaryTabActive;
    internal event Action? BoardReadingModeChangedByUser;
    public ICommand BoardPrimaryTabCommand { get; private set; } = null!;
    public ICommand BoardSecondaryTabCommand { get; private set; } = null!;
    public ICommand PreviousBoardDateCommand { get; private set; } = null!;
    public ICommand TodayBoardDateCommand { get; private set; } = null!;
    public ICommand NextBoardDateCommand { get; private set; } = null!;
    public ICommand BoardOnePageCommand { get; private set; } = null!;
    public ICommand BoardDistanceCommand { get; private set; } = null!;
    public ICommand UseStandardBoardDistanceTextCommand { get; private set; } = null!;
    public ICommand UseLargeBoardDistanceTextCommand { get; private set; } = null!;
    public ICommand OpenBoardSchoolConnectionCommand { get; private set; } = null!;

    private void InitializeBoardPresentation()
    {
        try { _largeDistanceText = _boardDisplayPreferences.ReadLargeDistanceText(); }
        catch (Exception error) when (IsStorageError(error)) { _largeDistanceText = false; }
        UseStandardBoardDistanceTextCommand = Command(_ => SetBoardDistanceText(false));
        UseLargeBoardDistanceTextCommand = Command(_ => SetBoardDistanceText(true));
        PreviousBoardDateCommand = Command(_ => SelectBoardDate(_boardDate.AddDays(-1), followToday: false),
            _ => ShowBoardDateNavigation && !EntryOpen && !_noticeConnectionOpen && _boardDate > DateOnly.MinValue);
        TodayBoardDateCommand = Command(_ => SelectBoardDate(_schoolNotices ? SchoolToday : TrialBoard.Scope.Date, followToday: true),
            _ => ShowBoardDateNavigation && !EntryOpen && !_noticeConnectionOpen);
        NextBoardDateCommand = Command(_ => SelectBoardDate(_boardDate.AddDays(1), followToday: false),
            _ => ShowBoardDateNavigation && !EntryOpen && !_noticeConnectionOpen && _boardDate < DateOnly.MaxValue);
        BoardOnePageCommand = Command(_ => SetBoardDistance(false));
        BoardDistanceCommand = Command(_ => SetBoardDistance(true));
        BoardPrimaryTabCommand = Command(_ => SelectBoardTab(true));
        BoardSecondaryTabCommand = Command(_ => SelectBoardTab(false));
        OpenBoardSchoolConnectionCommand = Command(_ =>
        {
            OpenNoticesCommand.Execute(null);
            SetNoticeConnection(true, fromBoard: true);
        }, _ => CanOpenBoardSchoolConnection);
    }

    private void SelectBoardDate(DateOnly date, bool followToday)
    {
        _followSchoolToday = followToday;
        ChangeBoardDate(date);
    }

    internal void RefreshSchoolDate()
    {
        if (!_schoolNotices || _noticeScreen is null) return;
        DateOnly today = SchoolToday;
        if (today == _lastSchoolToday) return;
        _lastSchoolToday = today;
        if (_followSchoolToday && _boardDate != today)
            ChangeBoardDate(today);
        else
        {
            Changed(nameof(BoardDateIsToday));
            Changed(nameof(BoardDockTodayLabel));
            Changed(nameof(BoardEmptyText));
        }
    }

    private void ChangeBoardDate(DateOnly date)
    {
        if (_boardDate == date) return;
        _boardDate = date;
        if (!ShowLiveComposer) SetFeedback("");
        SetLiveSaveNotice("");
        UpdateLiveDate();
        ClearDetail();
        UpdateBoard();
        foreach (string property in new[] { nameof(BoardDateText), nameof(BoardDockDate), nameof(BoardDockTodayLabel), nameof(BoardDateIsToday), nameof(BoardEmptyText),
            nameof(ShowBoardCorrection), nameof(ShowDemoBoardNotice), nameof(BoardNoticeColumn), nameof(BoardNoticeColumnSpan) })
            Changed(property);
        if (_schoolNotices)
        {
            CancelNoticeRequest();
            if (!_noticeRateLimited) _noticeNextRead = DateTimeOffset.UtcNow;
            SetNoticeStatus("正在读取所选日期的作业", "读取中…");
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

    private void SetBoardDistanceText(bool large)
    {
        if (_largeDistanceText == large && !HasBoardDistancePreferenceNotice) return;
        if (_largeDistanceText != large)
        {
            _largeDistanceText = large;
            Changed(nameof(BoardDistanceLargeActive));
            Changed(nameof(BoardDistanceStandardActive));
        }

        string notice = "";
        try { _boardDisplayPreferences.SaveLargeDistanceText(large); }
        catch (Exception error) when (IsStorageError(error)) { notice = "本次已应用，暂未保存到本机。"; }
        if (notice == BoardDistancePreferenceNotice) return;
        BoardDistancePreferenceNotice = notice;
        Changed(nameof(BoardDistancePreferenceNotice));
        Changed(nameof(HasBoardDistancePreferenceNotice));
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
        if (BoardPrimaryTabActive == primary) return;
        if (OnePageLayoutReplay.HasValue) SetLayoutModeReplay(primary);
        else SetBoardDistance(!primary);
        BoardReadingModeChangedByUser?.Invoke();
    }
}

internal readonly record struct BoardReadingScope(DateOnly Date, bool SchoolBoard, string? Origin,
    string? SchoolId, string? BindingId);
