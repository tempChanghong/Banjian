using System.Globalization;
using System.Windows.Input;
using Avalonia.Layout;
using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    private static readonly DateTimeFormatInfo ChineseDate = CultureInfo.GetCultureInfo("zh-CN").DateTimeFormat;
    private readonly TimeProvider _schoolClock;
    private readonly DateOnly? _studyDate;
    private DateOnly _boardDate = TrialBoard.Scope.Date;
    private bool _followSchoolToday = true;
    private DateOnly? _lastSchoolToday;
    private bool _boardDistance;
    private readonly BoardDisplayPreferences? _boardDisplayPreferences;
    private bool _largeDistanceText;

    public bool ShowBoardCorrection => ShowDemoBoardNotice && ReferenceEquals(_trialCards, TrialBoard.Cards);
    public string BoardCorrectionText => TrialBoard.Correction;
    public int BoardNoticeColumn => ShowBoardCorrection ? 1 : 0;
    public int BoardNoticeColumnSpan => ShowBoardCorrection ? 1 : 2;
    public bool ShowDemoBoardNotice => ShowLocalBoard && _boardDate == TrialBoard.Scope.Date;
    public string BoardDockDate => $"{_boardDate.Month}/{_boardDate.Day}";
    public bool BoardDateIsToday => _boardDate == (_schoolNotices ? SchoolToday : TrialBoard.Scope.Date);
    public string BoardDockTodayLabel => _schoolNotices
        ? BoardDateIsToday ? "今天" : "回到今天"
        : BoardDateIsToday ? "示例日" : "回示例日";
    internal string ClockText => (_schoolNotices ? SchoolNow.ToOffset(HomeworkQuickDeadlines.SchoolOffset)
        : _schoolClock.GetLocalNow()).ToString("HH:mm", CultureInfo.InvariantCulture);
    private DateOnly SchoolToday => DateOnly.FromDateTime(SchoolNow.ToOffset(HomeworkQuickDeadlines.SchoolOffset).DateTime);
    private void InitializeSchoolDate()
    {
        _lastSchoolToday = SchoolToday;
        _boardDate = _studyDate ?? _lastSchoolToday.Value;
        _followSchoolToday = _studyDate is null;
    }

    public string BoardDateContext => IsStudyCompanion ? "本场自习" : !_schoolNotices ? "演示" :
        _studyDate == _boardDate && !_followSchoolToday ? "自习指定" : BoardDateIsToday ? "今天" : "所选日期";
    internal DateTimeOffset SchoolNow => _schoolClock.GetUtcNow();
    private static string FormatBoardDate(DateOnly date) => $"{date.Month} 月 {date.Day} 日  {ChineseDate.GetDayName(date.DayOfWeek)}";
    public bool ShowBoardDateNavigation => !IsStudyCompanion && (!_schoolNotices || _noticeScreen is not null);
    public bool CanOpenBoardSchoolConnection => !_entryPreview && !IsStudyCompanion;
    public bool ShowBoardConnect => CanOpenBoardSchoolConnection && !_schoolNotices;
    internal bool UsesClassroomLayout => _entryPreview || _schoolNotices || IsStudyCompanion;
    internal bool HasBoardForSelectedDate => !_schoolNotices || _noticeSnapshot?.Date == _boardDate || OfflineHomework is not null;
    public string BoardEmptyText => IsStudyCompanion ? "本场暂无可显示的作业" : !HasBoardForSelectedDate
        ? (_noticeScreen is null ? "连接学校后查看作业" : "尚未取得这一天的作业")
        : BoardDateIsToday ? "今天还没有作业" : "这一天还没有作业";
    internal BoardReadingScope ReadingScope => new(_boardDate, _schoolNotices, _noticeScreen?.Origin,
        _noticeScreen?.Session?.SchoolId, _noticeScreen?.Session?.BindingId);
    private enum BoardSyncState { Hidden, Reading, EmptyWithNotices, Unavailable, Cached, RateLimited, Expired, Reconnect }
    private BoardSyncState BoardSync => !_schoolNotices ? BoardSyncState.Hidden
        : _noticeScreen is null ? BoardSyncState.Reconnect
        : _noticeRefresh.RateLimited ? BoardSyncState.RateLimited
        : OfflineHomework is not null ? BoardSyncState.Cached
        : _expiredBoardDate == _boardDate ? BoardSyncState.Expired
        : _noticeReadFailed ? HasBoardForSelectedDate ? BoardSyncState.Cached : BoardSyncState.Unavailable
        : !HasBoardForSelectedDate ? BoardSyncState.Reading
        : AllCards.Count == 0 && HasNotice ? BoardSyncState.EmptyWithNotices : BoardSyncState.Hidden;
    public bool ShowBoardSyncStatus => BoardSync != BoardSyncState.Hidden;
    public bool ShowBoardSyncInline => AllCards.Count > 0 || BoardSync == BoardSyncState.Cached ||
        BoardSync == BoardSyncState.RateLimited && HasBoardForSelectedDate;
    public bool IsBoardSyncWarning => BoardSync is BoardSyncState.Unavailable or BoardSyncState.Cached or
        BoardSyncState.RateLimited or BoardSyncState.Expired or BoardSyncState.Reconnect;
    public bool ShowBoardSyncRetry => BoardSync is BoardSyncState.Unavailable or BoardSyncState.Cached or BoardSyncState.Expired;
    public bool ShowBoardSyncReconnect => BoardSync == BoardSyncState.Reconnect;
    internal bool HideBoardEmptyHeadline => BoardSync is BoardSyncState.Reading or BoardSyncState.Unavailable or BoardSyncState.Cached or BoardSyncState.RateLimited or
        BoardSyncState.Expired or BoardSyncState.Reconnect or BoardSyncState.EmptyWithNotices;
    public string BoardSyncTitle => !HasBoardForSelectedDate && AllCards.Count > 0 ? "正在展示本机作业" : BoardSync switch
    {
        BoardSyncState.Reading => "正在读取作业",
        BoardSyncState.EmptyWithNotices => BoardEmptyText,
        BoardSyncState.Unavailable => "暂未同步作业",
        BoardSyncState.Cached when OfflineHomework is not null => "上次同步的作业",
        BoardSyncState.Cached => "连接中断 · 正在显示缓存",
        BoardSyncState.RateLimited => "学校暂时限制刷新",
        BoardSyncState.Expired => "缓存已过期",
        BoardSyncState.Reconnect => "学校绑定已失效",
        _ => ""
    };
    public string BoardSyncDetail => SchoolBoardQuarantined ? "暂时无法核实班级，学校作业已隐藏。可继续在本机录入。"
        : !HasBoardForSelectedDate && AllCards.Count > 0 ? "学校作业尚未同步，联网后请手动核对。" : BoardSync switch
    {
        BoardSyncState.Unavailable when ShowNewEntryAction => "尚未同步，可继续录入并在本机展示。",
        BoardSyncState.Unavailable => "尚未取得这一天的作业，正在等待重试。",
        BoardSyncState.Cached or BoardSyncState.RateLimited when OfflineHomework is { } copy =>
            $"{copy.ObservedAt.ToOffset(HomeworkQuickDeadlines.SchoolOffset):M/d HH:mm} · {(copy.Cards.Length == 0 ? "当时暂无作业" : "学校副本仅供查看")} · " +
            (NoticeRateLimited ? "稍后自动重试" : _noticeReadFailed ? "等待重连" : "正在同步"),
        BoardSyncState.Cached => $"上次同步 {_noticeSnapshot?.ObservedAt.ToOffset(TimeSpan.FromHours(8)):HH:mm}",
        BoardSyncState.RateLimited => HasBoardForSelectedDate
            ? "正在显示上次同步的内容，稍后自动重试。"
            : "稍后自动重试，读取所选日期的作业。",
        BoardSyncState.Expired => "上次同步已超过 5 分钟，恢复连接后会重新读取。",
        BoardSyncState.Reconnect => NoticeStatus == UnreadableSchoolCredentialStatus
            ? "本机无法读取原凭据，请重新连接学校。"
            : "请重新连接学校以查看作业与通知。",
        _ => ""
    };

    private void NotifyBoardSync()
    {
        foreach (string name in new[] { nameof(ShowBoardConnect), nameof(ShowBoardSyncStatus), nameof(ShowBoardSyncInline), nameof(BoardSyncTitle),
            nameof(BoardSyncDetail), nameof(IsBoardSyncWarning), nameof(ShowBoardSyncRetry), nameof(ShowBoardSyncReconnect),
            nameof(BoardEmptyText), nameof(BoardDateContext) })
            Changed(name);
    }

    public double ReaderBodySize => !_boardDistance ? 21 : _largeDistanceText ? 32 : 27;
    public double ReaderNoteSize => !_boardDistance ? 18 : _largeDistanceText ? 28 : 24;
    public double ReaderLineHeight => Math.Ceiling(ReaderBodySize * 1.5);

    private void NotifyReaderSizes()
    {
        Changed(nameof(ReaderBodySize));
        Changed(nameof(ReaderNoteSize));
        Changed(nameof(ReaderLineHeight));
    }

    public bool BoardOnePageActive => !_boardDistance;
    public bool BoardDistanceActive => _boardDistance;
    public bool BoardDistanceStandardActive => !_largeDistanceText;
    public bool BoardDistanceLargeActive => _largeDistanceText;
    public bool DockLeft { get; private set; }
    public HorizontalAlignment DockAlignment => DockLeft ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    public HorizontalAlignment ComposerAlignment => IsDesignBoard ? HorizontalAlignment.Center : DockAlignment;
    public string BoardDisplayPreferenceNotice { get; private set; } = "";
    public bool HasBoardDisplayPreferenceNotice => BoardDisplayPreferenceNotice.Length > 0;
    internal bool? OnePageLayoutReplay { get; private set; }
    public string BoardPrimaryTabText => OnePageLayoutReplay.HasValue ? "一页模式" : "整板";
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
        try
        {
            if (_boardDisplayPreferences?.Read() is { } settings)
                (_largeDistanceText, DockLeft) = settings;
        }
        catch (Exception error) when (IsStorageError(error)) { (_largeDistanceText, DockLeft) = (false, false); }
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
        _followSchoolToday = followToday || _schoolNotices && date == SchoolToday;
        Changed(nameof(BoardDateContext));
        ChangeBoardDate(date);
    }

    internal void RefreshSchoolDate()
    {
        if (!_schoolNotices || _noticeScreen is null) return;
        if (_nextDisplayCheck <= _schoolClock.GetUtcNow()) UpdateBoard();
        // A deadline can expire while the teacher is still typing, without a draft change.
        if (ShowLiveComposer && _lastDueBeforeNow != IsNewSchoolEntryDueBeforeNow) UpdateLiveEntry();
        DateOnly today = SchoolToday;
        if (today == _lastSchoolToday) return;
        _lastSchoolToday = today;
        _homeworkCache?.RollTo(today);
        Changed(nameof(LiveQuickDeadlines));
        if (_boardDate == today && _studyDate is null) _followSchoolToday = true;
        Changed(nameof(BoardDateContext));
        if (_followSchoolToday && _boardDate != today)
            ChangeBoardDate(today);
        else
        {
            UpdateBoard();
            NotifyBoardSync();
            Changed(nameof(BoardDateIsToday));
            Changed(nameof(BoardDockTodayLabel));
            Changed(nameof(BoardEmptyText));
        }
    }

    private void ChangeBoardDate(DateOnly date)
    {
        if (_boardDate == date) return;
        _boardDate = date;
        Changed(nameof(BoardDateContext));
        if (!ShowLiveComposer) SetFeedback("");
        SetLiveSaveNotice("");
        UpdateLiveDate();
        ClearDetail();
        if (_schoolNotices && ExpireNoticeSnapshot()) UpdateNoticeList();
        UpdateBoard();
        foreach (string property in new[] { nameof(BoardDateText), nameof(BoardDockDate), nameof(BoardDockTodayLabel), nameof(BoardDateIsToday), nameof(BoardEmptyText),
            nameof(ShowBoardCorrection), nameof(ShowDemoBoardNotice), nameof(BoardNoticeColumn), nameof(BoardNoticeColumnSpan) })
            Changed(property);
        if (_schoolNotices)
        {
            CancelNoticeRequest();
            if (NoticeRateLimited)
            {
                ShowNoticeReadFailure();
                NotifyBoardSync();
            }
            else
            {
                ResetNoticeNextRead();
                if (_expiredBoardDate == _boardDate || HasBoardForSelectedDate && _noticeReadFailed) ShowNoticeReadFailure();
                else SetNoticeStatus("正在读取所选日期的作业", "读取中…");
            }
            if (CanRefreshNotices()) _ = ReadNoticesAsync();
        }
        RaiseCommandStates();
    }

    private void SetBoardDistance(bool value)
    {
        if (_boardDistance == value) return;
        _boardDistance = value;
        NotifyReaderSizes();
        Changed(nameof(BoardOnePageActive));
        Changed(nameof(BoardDistanceActive));
        Changed(nameof(BoardPrimaryTabActive));
        Changed(nameof(BoardSecondaryTabActive));
    }

    private void SetBoardDistanceText(bool large)
    {
        if (_largeDistanceText == large && !HasBoardDisplayPreferenceNotice) return;
        if (_largeDistanceText != large)
        {
            _largeDistanceText = large;
            NotifyReaderSizes();
            Changed(nameof(BoardDistanceLargeActive));
            Changed(nameof(BoardDistanceStandardActive));
        }

        SaveBoardDisplayPreferences();
    }

    internal void SetDockLeft(bool left)
    {
        if (DockLeft == left && !HasBoardDisplayPreferenceNotice) return;
        DockLeft = left;
        Changed(nameof(DockLeft));
        Changed(nameof(DockAlignment));
        Changed(nameof(ComposerAlignment));
        SaveBoardDisplayPreferences();
    }

    private void SaveBoardDisplayPreferences()
    {
        string notice = "";
        try { _boardDisplayPreferences?.Save(new(_largeDistanceText, DockLeft)); }
        catch (Exception error) when (IsStorageError(error)) { notice = "本次已应用，暂未保存到本机。"; }
        if (notice == BoardDisplayPreferenceNotice) return;
        BoardDisplayPreferenceNotice = notice;
        Changed(nameof(BoardDisplayPreferenceNotice));
        Changed(nameof(HasBoardDisplayPreferenceNotice));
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
