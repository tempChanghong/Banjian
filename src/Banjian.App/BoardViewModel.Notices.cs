using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Input;
using Avalonia.Threading;
using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    private static readonly SchoolNoticeClient DefaultNoticeClient = new(new HttpClient(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 12 * 1024 * 1024 });

    private static readonly SchoolNotice DemoNotice = new("demo", 1, "明日第一节课前交齐周练",
        "课代表按科目收齐后送到年级办公室。走班作业交任课老师。", "NORMAL", "本机演示", "高二 4 班", default, null);
    private const string ExpiredBoardStatus = "上次同步已超过 5 分钟 · 正在重试";
    private const string RateLimitedBoardStatus = "学校暂时限制刷新 · 将自动重试";
    private const string BrowserOriginHint = "学校将请求识别为已停用的网页大屏，请联系管理员检查代理设置。";
    private const string UnreadableSchoolCredentialStatus = "本机大屏凭据无法读取，请重新连接";

    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private SchoolNoticeProfile _noticeProfile = null!;
    private SchoolNoticeClient _noticeClient = null!;
    private SavedNoticeScreen? _noticeScreen;
    private CancellationTokenSource? _noticeRequest;
    private SchoolBoardSnapshot? _noticeSnapshot;
    private long _noticeReceivedAt;
    private DateOnly? _expiredBoardDate;
    private bool _noticeReadFailed;
    private NoticeRefreshSchedule _noticeRefresh = null!;
    private TimeSpan _noticeBackoff;
    private bool _schoolNotices;
    private readonly bool _entryPreview;
    private bool _noticeConnectionOpen;
    private bool _noticeConnectionFromBoard;
    private bool _noticeDisconnectConfirmationOpen;
    private string _noticeStatus = "";
    private string _noticeBandStatus = "";
    private string _noticeConnectionFeedback = "";

    public bool NoticeCenterOpen { get; private set; }
    public bool NoticeConnectionOpen => _noticeConnectionOpen;
    public bool NoticeConnectionFormOpen => _noticeConnectionOpen && !_noticeDisconnectConfirmationOpen;
    public bool NoticeDisconnectConfirmationOpen => _noticeDisconnectConfirmationOpen;
    public bool NoticeListOpen => !_noticeConnectionOpen;
    public bool NoticeConnectionActive => !_entryPreview && _noticeScreen is not null;
    public bool ShowLocalBoard => !_schoolNotices && !IsStudyCompanion;
    public bool ShowSchoolNoticeBoard => _schoolNotices || IsStudyCompanion;
    private string _noticeServer = "";
    private string _noticeSchoolCode = "";
    private string _noticeLoginCode = "";
    private string _noticePin = "";

    private void ClearEditedConnectionError()
    {
        if (!_startupApplyingPrefill && !StartupLoginBusy && HasNoticeConnectionFeedback &&
            (StartupLoginOpen || NoticeConnectionFormOpen)) SetConnectionFeedback("");
    }

    public string NoticeServer
    {
        get => _noticeServer;
        set
        {
            value ??= "";
            if (string.Equals(_noticeServer, value, StringComparison.Ordinal)) return;
            if (!_startupApplyingPrefill && !SameServer(_noticeServer, value))
            {
                BeginServerEdit();
                NoticePin = "";
                NoticeLoginCode = "";
                _noticeSchoolCode = "";
                Changed(nameof(NoticeSchoolCode));
                Changed(nameof(StartupPresetCodeLabel));
            }
            _noticeServer = value;
            ClearEditedConnectionError();
            Changed();
            NotifyAccessDestination();
            Changed(nameof(StartupServerSummary));
        }
    }

    public string NoticeSchoolCode
    {
        get => _noticeSchoolCode;
        set
        {
            value ??= "";
            if (string.Equals(_noticeSchoolCode, value, StringComparison.Ordinal)) return;
            if (!_startupApplyingPrefill && _noticeSchoolCode.Trim() != value.Trim())
            {
                if (!string.IsNullOrWhiteSpace(_startupPreset?.SchoolCode)) BeginServerEdit();
                NoticePin = "";
                NoticeLoginCode = "";
            }
            _noticeSchoolCode = value;
            ClearEditedConnectionError();
            Changed();
            NotifyAccessDestination();
            Changed(nameof(StartupPresetCodeLabel));
        }
    }

    public string NoticeLoginCode
    {
        get => _noticeLoginCode;
        set
        {
            value ??= "";
            if (string.Equals(_noticeLoginCode, value, StringComparison.Ordinal)) return;
            if (!_startupApplyingPrefill && _noticeLoginCode.Trim() != value.Trim()) NoticePin = "";
            _noticeLoginCode = value;
            ClearEditedConnectionError();
            Changed();
            NotifyAccessDestination();
        }
    }

    public string NoticePin
    {
        get => _noticePin;
        set
        {
            value ??= "";
            if (string.Equals(_noticePin, value, StringComparison.Ordinal)) return;
            _noticePin = value;
            ClearEditedConnectionError();
            Changed();
        }
    }
    public IReadOnlyList<SchoolNotice> Notices { get; private set; } = [DemoNotice];
    private const int NoticeHighlightLimit = 3;
    public IEnumerable<SchoolNotice> NoticeHighlights => Notices.Take(NoticeHighlightLimit);
    public int NoticeCount => Notices.Count;
    public int NoticeRemainingCount => Math.Max(0, Notices.Count - NoticeHighlightLimit);
    public string NoticeArchiveShortLabel => NoticeRemainingCount > 0 ? $"全部 +{NoticeRemainingCount} ›" : "全部 ›";
    public string NoticeArchiveLabel => NoticeRemainingCount > 0 ? $"全部通知 · 另有 {NoticeRemainingCount} 条" : "全部通知";
    public SchoolNotice? SelectedNotice { get; private set; }
    public bool HasSelectedNotice => SelectedNotice is not null;
    public bool HasNotice => Notices.Count > 0;
    public string NoticeHeading => !ShowSchoolNoticeBoard ? "演示通知" :
        HasNotice ? $"学校通知 · {Notices.Count} 条" : "学校通知";
    public string NoticeTitle => Notices.FirstOrDefault() is { } notice
        ? (notice.Priority == "URGENT" ? "紧急 · " : "") + notice.DisplayTitle : "";
    public string NoticeStatus => _noticeStatus;
    public string NoticeBandStatus => _noticeBandStatus;
    public bool ShowNoticeBandStatus => HasNotice && _noticeBandStatus.Length > 0;
    public string NoticeBandEmptyText => _noticeReadFailed && OfflineHomework is not null
        ? "学校通知暂未更新" : HasNoticeStatus ? NoticeStatus : NoticeEmptyText;
    internal event Action? NoticeListChanging;

    internal void SetLayoutReplayNotices(IReadOnlyList<SchoolNotice> notices)
    {
        if (!ShowLocalBoard) throw new InvalidOperationException("A layout replay requires the offline sample board.");
        NoticeListChanging?.Invoke();
        Notices = notices;
        foreach (string property in new[] { nameof(Notices), nameof(NoticeCount), nameof(NoticeHeading), nameof(NoticeTitle), nameof(NoticeHighlights),
            nameof(NoticeArchiveLabel), nameof(NoticeArchiveShortLabel), nameof(NoticeRemainingCount), nameof(HasNotice) })
            Changed(property);
    }
    public bool HasNoticeStatus => _noticeStatus.Length > 0;
    public string NoticeConnectionFeedback => _noticeConnectionFeedback;
    public bool HasNoticeConnectionFeedback => _noticeConnectionFeedback.Length > 0;
    public string NoticeEmptyText => "当前没有通知";
    public bool ShowNoticeEmpty => !HasNotice && !HasNoticeStatus;

    public ICommand OpenNoticesCommand { get; private set; } = null!;
    public ICommand OpenNoticeFromBoardCommand { get; private set; } = null!;
    public ICommand CloseNoticesCommand { get; private set; } = null!;
    public ICommand OpenNoticeConnectionCommand { get; private set; } = null!;
    public ICommand CloseNoticeConnectionCommand { get; private set; } = null!;
    public ICommand ConnectNoticesCommand { get; private set; } = null!;
    public ICommand RefreshNoticesCommand { get; private set; } = null!;
    public ICommand RequestNoticeDisconnectCommand { get; private set; } = null!;
    public ICommand CancelNoticeDisconnectCommand { get; private set; } = null!;
    public ICommand DisconnectNoticesCommand { get; private set; } = null!;
    public ICommand SelectNoticeCommand { get; private set; } = null!;
    public ICommand EnterDemoBoardCommand { get; private set; } = null!;
    public ICommand UseDetectedPresetCommand { get; private set; } = null!;
    public ICommand CancelStartupLoginCommand { get; private set; } = null!;
    public ICommand CancelServerEditCommand { get; private set; } = null!;
    public ICommand ToggleChangeServerCommand { get; private set; } = null!;

    private void InitializeNotices(string profile, SchoolNoticeClient? client)
    {
        _noticeProfile = new(profile);
        _noticeClient = client ?? DefaultNoticeClient;
        OpenNoticesCommand = Command(_ =>
        {
            CloseHomeworkHistory();
            ClearDetail();
            NoticeCenterOpen = true;
            Changed(nameof(NoticeCenterOpen));
            RaiseCommandStates();
            if (!HasSelectedNotice) SelectNotice(Notices.FirstOrDefault());
            else UpdateReadingSteps();
        });
        OpenNoticeFromBoardCommand = Command(value =>
        {
            OpenNoticesCommand.Execute(null);
            SelectNotice((SchoolNotice)value!);
        }, value => value is SchoolNotice notice && Notices.Contains(notice));
        CloseNoticesCommand = Command(_ => CloseNotices());
        OpenNoticeConnectionCommand = Command(_ => SetNoticeConnection(true), _ => !_entryPreview);
        CloseNoticeConnectionCommand = Command(_ => CloseNoticeConnection());
        ConnectNoticesCommand = Command(_ => _ = ConnectNoticesAsync(),
            _ => !_entryPreview && !_noticeDisconnectConfirmationOpen && _noticeRequest is null &&
                !StartupRetryLimited);
        RefreshNoticesCommand = Command(_ =>
        {
            _discoveredScope = null;
            UpdateBoardRecovery();
            _ = ReadNoticesAsync(refreshEntryContext: true);
        }, _ => CanRefreshNotices());
        RequestNoticeDisconnectCommand = Command(_ => SetNoticeDisconnectConfirmation(true),
            _ => CanDisconnectNotices() && !_noticeDisconnectConfirmationOpen);
        CancelNoticeDisconnectCommand = Command(_ => SetNoticeDisconnectConfirmation(false), _ => _noticeDisconnectConfirmationOpen);
        DisconnectNoticesCommand = Command(_ => DisconnectNotices(),
            _ => CanDisconnectNotices() && _noticeDisconnectConfirmationOpen);
        SelectNoticeCommand = Command(value => SelectNotice(value as SchoolNotice),
            value => value is SchoolNotice notice && Notices.Contains(notice));
        EnterDemoBoardCommand = Command(_ => EnterDemoBoard(), _ => StartupLoginOpen && !StartupLoginBusy);
        CancelStartupLoginCommand = Command(_ => CancelStartupLogin(), _ => StartupLoginOpen && StartupLoginBusy);
        ToggleChangeServerCommand = Command(_ => BeginServerEdit(), _ => ShowStartupPresetCard && !StartupLoginBusy);
        UseDetectedPresetCommand = Command(_ => UseDetectedPreset(), _ => ShowDetectedPreset && !StartupLoginBusy);
        CancelServerEditCommand = Command(_ => CollapseStartupServerForBack(), _ => CanCancelServerEdit && !StartupLoginBusy);
        _noticeTimer.Tick += (_, _) =>
        {
            RefreshSchoolDate();
            ExpireTrash();
            UpdateNoticeList();
            _ = SendNoticeDeliveriesAsync();
            if (CanRefreshNotices() && IsNoticeReadDue()) _ = ReadNoticesAsync();
            else if (NoticeRateLimited && IsNoticeReadDue()) RaiseCommandStates();
        };
        if (_entryPreview) return;

        if (_startup is { Policy: StartupLoginPolicy.Auto })
        {
            InitializeStartupCredential();
            return;
        }

        try
        {
            if (_noticeProfile.Load() is { } saved && SchoolNoticeClient.TryOrigin(saved.Origin, out _))
            {
                NoticeServer = saved.Origin;
                NoticeSchoolCode = saved.SchoolCode;
                NoticeLoginCode = saved.LoginCode;
                _schoolNotices = true;
                InitializeSchoolDate();
                if (saved.HasCompleteSession)
                    _noticeScreen = saved;
                SetNoticeStatus(_noticeScreen is null ? "学校大屏绑定已失效，请重新连接" : "正在连接学校作业板");
                UpdateNoticeList();
            }
        }
        catch (Exception error) when (IsNoticeStorageError(error))
        {
            _schoolNotices = true;
            InitializeSchoolDate();
            _noticeScreen = null;
            SetNoticeStatus(UnreadableSchoolCredentialStatus);
            UpdateNoticeList();
        }
    }

    internal void StartNotices()
    {
        if (_entryPreview || StartupLoginOpen || _noticeScreen is null) return;
        _noticeTimer.Start();
        RefreshSchoolDate();
        _ = RefreshLiveContextAsync();
        if (CanRefreshNotices()) _ = ReadNoticesAsync();
    }

    internal void StopNotices()
    {
        ResetNoticeDeliveries();
        _noticeTimer.Stop();
        _startupRetryTimer.Stop();
        CloseHomeworkHistory();
        CancelNoticeRequest();
        StopLiveRequests();
    }

    private bool CanRefreshNotices() => !_entryPreview && _noticeScreen is not null && _noticeRequest is null && !_noticeConnectionOpen &&
        (!NoticeRateLimited || IsNoticeReadDue());

    private bool NoticeRateLimited => _noticeRefresh.RateLimited;
    private void ScheduleNoticeRead(TimeSpan delay) => _noticeRefresh.Schedule(delay);
    internal void ResetNoticeNextRead() => _noticeRefresh.Reset();
    private bool IsNoticeReadDue() => _noticeRefresh.IsDue();

    private async Task ConnectNoticesAsync()
    {
        SetStartupFeedback("");
        SetStartupRetry(null);
        string school = NoticeSchoolCode.Trim(), account = NoticeLoginCode.Trim(), pin = NoticePin;
        if (_beforeServerEdit is { } old) _beforeServerEdit = (old.Server, old.Code, old.Account, "");
        NoticePin = "";
        Changed(nameof(NoticePin));
        if (!SchoolNoticeClient.TryOrigin(NoticeServer, out Uri site) || school.Length == 0 || account.Length == 0 ||
            pin.Length is < 4 or > 8 || !pin.All(char.IsAsciiDigit))
        {
            SetConnectionFeedback(site is null ? "请输入以 https:// 开头的学校服务器地址。" :
                school.Length == 0 ? "请输入学校代码。" : account.Length == 0 ? "请输入大屏账号。" :
                "PIN 需要 4–8 位数字。");
            return;
        }
        if (!FlushDrafts())
        {
            SetConnectionFeedback("本机草稿未能保存，请稍后再连接。");
            return;
        }
        using var request = BeginNoticeRequest();
        SetConnectionFeedback("正在验证大屏账号…");
        bool connected = false;
        try
        {
            string identity = _noticeProfile.Fingerprint(site, school, account);
            SchoolScreenSession authenticated = await _noticeClient.LoginAsync(site, school, account, pin, identity, request.Token);
            if (_noticeRequest != request) return;
            if (!FlushDrafts())
            {
                SetConnectionFeedback("本机草稿未能保存，请稍后再连接。");
                return;
            }
            var saved = new SavedNoticeScreen(site.AbsoluteUri, school, account, authenticated);
            try { _noticeProfile.Save(saved); }
            catch (Exception error) when (IsNoticeStorageError(error))
            {
                SetConnectionFeedback("学校已确认账号，但本机未能保存凭据。请检查资料目录后重试。");
                return;
            }
            _noticeScreen = saved;
            _noticeSnapshot = null;
            ResetNoticeDeliveries();
            _expiredBoardDate = null;
            _noticeBackoff = default;
            _noticeRefresh.ClearRateLimit();
            _noticeRefresh.Reset();
            _schoolNotices = true;
            InitializeSchoolDate();
            SelectNotice(null);
            if (EntryOpen) ChangeSection(Section.Board);
            SetNoticeConnection(false);
            SetConnectionFeedback("");
            SetStartupFeedback("");
            SetStartupRetry(null);
            _startupPreset = null;
            _startupServerEditor = false;
            _startupFirstReadPending = false;
            SetStartupLoginOpen(false);
            SetNoticeStatus("正在读取学校作业板");
            ApplySchoolNoticeBoard();
            UpdateNoticeList();
            connected = true;
        }
        catch (SchoolNoticeException error) when (_noticeRequest == request)
        {
            if (error.Status == HttpStatusCode.TooManyRequests)
            {
                SetStartupRetry(error.RetryAfter);
                SetConnectionFeedback(StartupRetryLimited ? "" : "学校暂时限制登录，请稍后再试。");
            }
            else
            {
                SetStartupRetry(null);
                SetConnectionFeedback(error.IsBrowserScreenRetired ? BrowserOriginHint : error.Code switch
                {
                    "SCREEN_DEVICE_MISMATCH" or "SCREEN_DEVICE_ALREADY_BOUND" => "该账号或设备已有绑定。请使用分配给班笺的独立大屏账号。",
                    "SCREEN_LOGIN_FAILED" => "学校代码、大屏账号或 PIN 不正确。",
                    "SCREEN_BINDING_INACTIVE" => "该大屏对应的班级或学期已停用。",
                    _ => "学校未能确认这个大屏账号，请检查后端地址或联系管理员。"
                });
            }
        }
        catch (Exception error) when (IsNoticeReadError(error) || IsNoticeStorageError(error))
        {
            if (_noticeRequest != request) return;
            SetStartupRetry(null);
            SetConnectionFeedback("暂时无法完成学校连接，请检查地址、网络和本机资料。");
        }
        finally { EndNoticeRequest(request); }
        if (connected) StartNotices();
    }

    private async Task ReadNoticesAsync(bool refreshEntryContext = false)
    {
        if (!CanRefreshNotices() || _noticeScreen is not { Session: { } session } saved) return;
        using var request = BeginNoticeRequest();
        DateOnly date = _boardDate;
        var book = _liveWorkspace;
        var accepted = book?.Displays.Where(d => d.Accepted).ToArray();
        void RetireConfirmed(SchoolBoardSnapshot? board)
        {
            if (accepted is not { Length: > 0 } || book != _liveWorkspace || book!.Scope.Date != date ||
                _noticeScreen != saved || _boardDate != date) return;
            var ids = accepted.Where(d => board is null || d.IsResolvedBy(board)).Select(d => d.Id).ToArray();
            if (ids.Length > 0) RunLocal(() => book.RetireAcceptedDisplays(ids), clearFeedback: false);
        }
        try
        {
            var origin = new Uri(saved.Origin);
            SchoolEntryContext? verified = null;
            if (SchoolBoardQuarantined)
            {
                // Never release a hidden archive on a session-only or feed-only success.
                if (_liveContextRateLimited && !IsLiveContextReadDue())
                    throw new InvalidDataException("等待学校重新核实班级。");
                StopLiveContextRequest();
                verified = await _noticeClient.ReadEntryContextAsync(origin, session, request.Token);
                if (_noticeRequest != request || _boardDate != date || _noticeScreen != saved) return;
            }
            SchoolBoardSnapshot snapshot = await _noticeClient.ReadAsync(origin, session, date, request.Token);
            if (_noticeRequest != request || _boardDate != date || _noticeScreen != saved) return;
            if (verified is not null)
            {
                if (!verified.MatchesBoardScope(snapshot.WorkspaceIds))
                    throw new InvalidDataException("学校作业板与当前班组范围不一致。");
                _liveReachable = ApplyVerifiedLiveContext(saved, session, verified);
                // A binding change cancels this read and discards the old archive.
                if (_noticeRequest != request || _boardDate != date || _noticeScreen != saved) return;
            }
            long receivedAt = _schoolClock.GetTimestamp();
            if (_noticeSnapshot is { } previous)
            {
                DateTimeOffset previousNow = previous.ObservedAt + _schoolClock.GetElapsedTime(_noticeReceivedAt, receivedAt);
                if (previousNow > snapshot.ObservedAt) snapshot = snapshot with { ObservedAt = previousNow };
            }
            snapshot = _trashJournal?.Filter(snapshot) ?? snapshot;
            RetireConfirmed(snapshot);
            _noticeSnapshot = snapshot;
            RememberHomework(snapshot);
            if (verified is not null)
            {
                _homeworkCache?.Revalidate(snapshot.WorkspaceIds);
                _boardVerificationRequired = false;
                NotifyTrash();
                UpdateLiveEntry();
            }
            _expiredBoardDate = null;
            _noticeReceivedAt = receivedAt;
            _noticeBackoff = default;
            _noticeRefresh.ClearRateLimit();
            TimeSpan delay = TimeSpan.FromSeconds(15);
            if (snapshot.NextTransitionAt is { } transition && transition - snapshot.ObservedAt < delay)
                delay = TimeSpan.FromSeconds(Math.Max(2, (transition - snapshot.ObservedAt).TotalSeconds));
            ScheduleNoticeRead(delay);
            SetNoticeStatus("");
            _ = RefreshLiveContextAsync(force: refreshEntryContext);
        }
        catch (SchoolNoticeException error) when (_noticeRequest == request && error.IsBindingRevoked)
        {
            RetireConfirmed(null);
            InvalidateNoticeScreen(saved);
        }
        catch (Exception error) when (IsNoticeReadError(error))
        {
            if (_noticeRequest != request) return;
            var failure = error as SchoolNoticeException;
            bool scopeChanged = failure is { Status: HttpStatusCode.Conflict, Code: "BOARD_SCOPE_CHANGED" }
                or { Status: HttpStatusCode.NotFound, Code: "WORKSPACE_NOT_FOUND" }
                or { Status: HttpStatusCode.UnprocessableEntity, Code: "TERM_NOT_ACTIVE" or "CROSS_TERM_TARGETS" };
            if (scopeChanged || failure is { Status: HttpStatusCode.Conflict or HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized })
            {
                if (failure is { IsKvFailure: true } && (scopeChanged ||
                    failure is { Status: HttpStatusCode.Forbidden, Code: "SCREEN_TARGET_FORBIDDEN" or "WORKSPACE_NOT_FOUND" }))
                {
                    RetireConfirmed(null);
                    _homeworkCache?.Clear();
                }
                else
                {
                    // A proxy can return an HTML 401/403/409. Hide the board without destroying its offline copy.
                    _boardVerificationRequired = true;
                    _homeworkCache?.Quarantine();
                    _comparison = null;
                    CloseHomeworkHistory();
                    ResetTrash();
                    NotifyTrash();
                    UpdateLiveEntry();
                }
                _noticeSnapshot = null;
                _expiredBoardDate = null;
            }
            _noticeBackoff = TimeSpan.FromSeconds(Math.Clamp(_noticeBackoff.TotalSeconds * 2, 10, 60));
            bool rateLimited = failure?.Status == HttpStatusCode.TooManyRequests;
            _noticeRefresh.Failed(_noticeBackoff, failure?.RetryAfter, rateLimited);
            ExpireNoticeSnapshot();
            ShowNoticeReadFailure(failure?.IsBrowserScreenRetired == true);
            if (scopeChanged) _ = RefreshLiveContextAsync(force: refreshEntryContext);
        }
        finally
        {
            if (_noticeRequest == request)
            {
                _startupFirstReadPending = false;
                UpdateBoard();
                UpdateNoticeList();
            }
            EndNoticeRequest(request);
        }
    }

    private void ShowNoticeReadFailure(bool browserRejected = false)
    {
        string status = browserRejected ? BrowserOriginHint :
            NoticeRateLimited ? RateLimitedBoardStatus :
            SchoolBoardQuarantined ? "暂时无法核实班级 · 学校作业已隐藏，将自动重试" :
            OfflineHomework is not null ? "连接中断 · 学校作业为上次同步的副本" :
            _expiredBoardDate == _boardDate ? ExpiredBoardStatus :
            _noticeSnapshot is null ? "暂未读到学校作业板 · 将自动重试" :
            _noticeSnapshot.Date == _boardDate ? "连接中断 · 上次同步" : "连接中断 · 通知为上次同步";
        SetNoticeStatus(status, _noticeSnapshot is null ? "" : NoticeRateLimited ? "等待重试" : "离线缓存", readFailed: true);
    }

    private bool ExpireNoticeSnapshot()
    {
        if (_noticeSnapshot is not { } snapshot ||
            !_noticeRefresh.HasElapsed(_noticeReceivedAt, TimeSpan.FromMinutes(5))) return false;
        // Notices may outlive a date change. Their old board's expiry is not the new board's status.
        _expiredBoardDate = snapshot.Date;
        _noticeSnapshot = null;
        return true;
    }

    private void UpdateNoticeList()
    {
        if (ExpireNoticeSnapshot())
        {
            UpdateBoard();
            if (_expiredBoardDate == _boardDate || _noticeReadFailed) ShowNoticeReadFailure();
        }
        SchoolNotice[] visible;
        if (!_schoolNotices) visible = [DemoNotice];
        else if (_noticeSnapshot is { } snapshot)
        {
            TimeSpan elapsed = _schoolClock.GetElapsedTime(_noticeReceivedAt);
            visible = snapshot.Notices.Where(notice => notice.ExpiresAt is null || notice.ExpiresAt > snapshot.ObservedAt + elapsed).ToArray();
        }
        else visible = [];
        if (Notices.SequenceEqual(visible)) return;
        NoticeListChanging?.Invoke();
        string? selection = SelectedNotice?.Id;
        var previous = Notices;
        Notices = visible;
        if ((previous.Count == 0) != (visible.Length == 0)) NotifyBoardSync();
        SelectNotice(NoticeCenterOpen ? FindNearbyNotice(visible, previous, selection) :
            visible.FirstOrDefault(notice => notice.Id == selection), refreshing: true);
        foreach (string property in new[] { nameof(Notices), nameof(NoticeHighlights), nameof(NoticeHeading), nameof(NoticeCount),
            nameof(NoticeTitle), nameof(NoticeArchiveLabel), nameof(NoticeArchiveShortLabel), nameof(NoticeRemainingCount), nameof(HasNotice),
            nameof(ShowNoticeEmpty), nameof(ShowNoticeBandStatus) }) Changed(property);
    }

    internal static SchoolNotice? FindNearbyNotice(IReadOnlyList<SchoolNotice> current,
        IReadOnlyList<SchoolNotice> previous, string? id)
    {
        if (current.Count == 0) return null;
        if (id is null) return current[0];
        var byId = current.ToDictionary(notice => notice.Id, StringComparer.Ordinal);
        if (byId.TryGetValue(id, out var same)) return same;
        int position = 0;
        while (position < previous.Count && previous[position].Id != id) position++;
        if (position == previous.Count) return current[0];
        foreach (var neighbor in previous.Skip(position + 1).Concat(previous.Take(position).Reverse()))
            if (byId.TryGetValue(neighbor.Id, out var remaining)) return remaining;
        return current[0];
    }

    public string NoticeReadingUpdate { get; private set; } = "";

    internal void AcknowledgeNoticeUpdate() => SetNoticeReadingUpdate("");

    private void SetNoticeReadingUpdate(string message)
    {
        if (NoticeReadingUpdate == message) return;
        NoticeReadingUpdate = message;
        Changed(nameof(NoticeReadingUpdate));
    }

    private void SelectNotice(SchoolNotice? notice, bool refreshing = false)
    {
        var previous = SelectedNotice;
        SelectedNotice = notice;
        if (!refreshing || !NoticeCenterOpen || previous is null || notice is null)
            AcknowledgeNoticeUpdate();
        else if (previous.Id != notice.Id)
            SetNoticeReadingUpdate("原通知已失效 · 已切换通知 · 从头查看");
        else if (previous.DisplayTitle != notice.DisplayTitle || previous.Metadata != notice.Metadata ||
                 previous.Content != notice.Content)
            SetNoticeReadingUpdate("通知已更新 · 从头查看");
        UpdateReadingSteps();
        Changed(nameof(SelectedNotice));
        Changed(nameof(HasSelectedNotice));
    }

    private void ApplySchoolNoticeBoard()
    {
        SyncLiveBinding();
        NotifyAccessSummary();
        UpdateBoard();
        foreach (string property in new[] { nameof(ClassName), nameof(BoardDateText), nameof(BoardDateDay), nameof(BoardDateCaption), nameof(SyncLabel),
            nameof(ShowLocalBoard), nameof(ShowEntryAction), nameof(ShowSchoolNoticeBoard), nameof(ShowBoardDateNavigation), nameof(BoardDockDate), nameof(BoardDockTodayLabel),
            nameof(BoardDateIsToday),
            nameof(NoticeConnectionActive), nameof(NoticeHeading), nameof(NoticeCount),
            nameof(ShowBoardCorrection), nameof(ShowDemoBoardNotice), nameof(BoardNoticeColumn), nameof(BoardNoticeColumnSpan) }) Changed(property);
        NotifyBoardSync();
        RaiseCommandStates();
    }

    private void CloseNotices()
    {
        bool closingConnection = _noticeConnectionOpen;
        if (NoticeCenterOpen && !closingConnection) BoardReaderClosingByUser?.Invoke();
        NoticeCenterOpen = false;
        UpdateReadingSteps();
        AcknowledgeNoticeUpdate();
        if (closingConnection)
        {
            CancelNoticeRequest();
            SetNoticeConnection(false);
        }
        Changed(nameof(NoticeCenterOpen));
        RaiseCommandStates();
    }

    private void CloseNoticeConnection()
    {
        if (_noticeConnectionFromBoard)
        {
            CloseNotices();
            return;
        }
        CancelNoticeRequest();
        SetNoticeConnection(false);
    }

    private void SetNoticeConnection(bool visible, bool fromBoard = false)
    {
        // The editable destination is discarded on every exit, including Escape and disconnect.
        if (_noticeScreen is { } saved) ApplySavedForLogin(saved);
        _noticeConnectionOpen = visible;
        _noticeConnectionFromBoard = visible && fromBoard;
        _noticeDisconnectConfirmationOpen = false;
        NoticePin = "";
        SetConnectionFeedback("");
        Changed(nameof(NoticeConnectionOpen));
        Changed(nameof(NoticeListOpen));
        NotifyAccessSummary();
        Changed(nameof(NoticeConnectionFormOpen));
        Changed(nameof(NoticeDisconnectConfirmationOpen));
        Changed(nameof(NoticePin));
        RaiseCommandStates();
    }

    private bool CanDisconnectNotices() =>
        NoticeCenterOpen && _noticeConnectionOpen && _schoolNotices && _noticeRequest is null;

    private void SetNoticeDisconnectConfirmation(bool open)
    {
        _noticeDisconnectConfirmationOpen = open;
        SetConnectionFeedback("");
        NotifyAccessSummary();
        Changed(nameof(NoticeConnectionFormOpen));
        Changed(nameof(NoticeDisconnectConfirmationOpen));
        RaiseCommandStates();
    }

    private void DisconnectNotices()
    {
        if (!FlushDrafts())
        {
            SetConnectionFeedback("本机草稿未能保存，请稍后再断开。");
            return;
        }
        try { _noticeProfile.Forget(); }
        catch (Exception error) when (IsNoticeStorageError(error))
        {
            SetConnectionFeedback("无法移除此 Windows 用户保存的凭据，请稍后重试。");
            return;
        }
        if (_noticeScreen is { } current) ApplySavedForLogin(current);
        StopNotices();
        _noticeScreen = null;
        _noticeSnapshot = null;
        _expiredBoardDate = null;
        _schoolNotices = false;
        _boardDate = TrialBoard.Scope.Date;
        SetNoticeStatus("");
        CloseNotices();
        ApplySchoolNoticeBoard();
        UpdateNoticeList();
        ReturnToStartupLoginAfterDisconnect();
    }

    private void InvalidateNoticeScreen(SavedNoticeScreen previous)
    {
        ResetNoticeDeliveries();
        _noticeScreen = null;
        _noticeTimer.Stop();
        CancelNoticeRequest();
        if (_noticeDisconnectConfirmationOpen)
        {
            SetNoticeDisconnectConfirmation(false);
            SetConnectionFeedback("学校连接状态已变化，请重新核对。");
        }
        _noticeSnapshot = null;
        _expiredBoardDate = null;
        try { _noticeProfile.Save(previous with { Session = null }); }
        catch (Exception error) when (IsNoticeStorageError(error))
        {
            try { _noticeProfile.Forget(); }
            catch (Exception removeError) when (IsNoticeStorageError(removeError)) { }
        }
        SetNoticeStatus("学校大屏绑定已失效，请重新连接");
        ApplySchoolNoticeBoard();
        UpdateNoticeList();
        if (StartupLoginEnabled && _startupFirstReadPending &&
            !EntryOpen && !NoticeCenterOpen && !HasDetail && !HistoryOpen)
            OpenStartupLoginForExpiredCredential(previous);
    }

    private void SetNoticeStatus(string status, string bandStatus = "", bool readFailed = false)
    {
        if (_noticeStatus == status && _noticeBandStatus == bandStatus && _noticeReadFailed == readFailed) return;
        bool availabilityChanged = HasNoticeStatus != (status.Length > 0);
        _noticeStatus = status;
        _noticeBandStatus = bandStatus;
        _noticeReadFailed = readFailed;
        Changed(nameof(NoticeStatus));
        Changed(nameof(NoticeBandStatus));
        Changed(nameof(ShowNoticeBandStatus));
        Changed(nameof(NoticeBandEmptyText));
        Changed(nameof(HasNoticeStatus));
        Changed(nameof(LiveFooterStatus));
        Changed(nameof(ShowNoticeEmpty));
        if (availabilityChanged && Editing && !IsEditingBoardCard) UpdateLiveEntry();
        NotifyBoardSync();
    }

    private void SetConnectionFeedback(string feedback)
    {
        _noticeConnectionFeedback = feedback;
        Changed(nameof(NoticeConnectionFeedback));
        Changed(nameof(HasNoticeConnectionFeedback));
        Changed(nameof(StartupFeedback));
        Changed(nameof(HasStartupFeedback));
    }

    private CancellationTokenSource BeginNoticeRequest()
    {
        var request = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        _noticeRequest = request;
        Changed(nameof(StartupLoginBusy));
        Changed(nameof(StartupActionLabel));
        Changed(nameof(HasStartupFeedback));
        RaiseCommandStates();
        return request;
    }

    private void EndNoticeRequest(CancellationTokenSource request)
    {
        if (_noticeRequest != request) return;
        _noticeRequest = null;
        Changed(nameof(StartupLoginBusy));
        Changed(nameof(StartupActionLabel));
        Changed(nameof(HasStartupFeedback));
        RaiseCommandStates();
    }

    private void CancelNoticeRequest()
    {
        var request = _noticeRequest;
        _noticeRequest = null;
        Changed(nameof(StartupLoginBusy));
        Changed(nameof(StartupActionLabel));
        Changed(nameof(HasStartupFeedback));
        request?.Cancel();
        RaiseCommandStates();
    }

    private static bool IsNoticeStorageError(Exception error) => error is IOException or UnauthorizedAccessException or CryptographicException or JsonException;
    private static bool IsNoticeReadError(Exception error) => error is HttpRequestException or OperationCanceledException or
        SchoolNoticeException or JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException or FormatException;
}
