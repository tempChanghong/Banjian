using Avalonia.Threading;
using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    private StartupSchoolContext? _startup;
    private SchoolAccessPreset? _startupPreset;
    private bool _startupLoginOpen;
    private bool _startupServerEditor;
    private SchoolAccessPreset? _detectedPreset;
    private (string Server, string Code, string Account, string Pin)? _beforeServerEdit;
    private bool _startupApplyingPrefill;
    private bool _startupFirstReadPending;
    private string _startupFeedback = "";
    private bool _startupFeedbackIsAdvice;
    private SchoolAccessPresetReadIssue _startupReadIssue;
    private string? _startupIssueMessage;
    private DateTimeOffset? _startupRetryUntil;
    private readonly DispatcherTimer _startupRetryTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _startupRetryTimerHooked;

    public bool StartupLoginEnabled => _startup is { Policy: StartupLoginPolicy.Auto };
    public bool StartupLoginOpen => _startupLoginOpen;
    public bool StartupLoginBusy => _noticeRequest is not null;
    public bool HasStartupPreset => _detectedPreset is not null;
    public bool CanCancelServerEdit => _beforeServerEdit.HasValue;
    public bool ShowServerOptions => StartupLoginOpen && (ShowDetectedPreset || CanCancelServerEdit);
    public bool ShowDetectedPreset => HasStartupPreset && (ShowStartupServerEditor || _detectedPreset != _startupPreset);
    public string DetectedPresetLabel => _detectedPreset is { } p ? $"使用 {p.SchoolName} · {p.BackendUrl}" : "";
    public bool ShowStartupPresetCard => StartupLoginOpen && !_startupServerEditor && _startupPreset is not null;
    public bool ShowStartupServerEditor => StartupLoginOpen && (_startupServerEditor || _startupPreset is null);
    public string StartupPresetSchoolName => _startupPreset?.SchoolName ?? "学校大屏";
    public string StartupPresetSourceLabel => _startupPreset?.SourceLabel ?? "";
    public string StartupPresetCodeLabel => string.IsNullOrWhiteSpace(NoticeSchoolCode)
        ? "校码未提供" : $"校码 {NoticeSchoolCode.Trim()}";
    public string StartupServerSummary => SchoolNoticeClient.TryOrigin(NoticeServer, out Uri origin)
        ? origin.GetLeftPart(UriPartial.Authority)
        : string.IsNullOrWhiteSpace(NoticeServer) ? "尚未填写后端地址" : NoticeServer.Trim();
    public string StartupFeedback => _startupFeedback.Length > 0 ? _startupFeedback : _noticeConnectionFeedback;
    public bool HasStartupFeedback => StartupLoginOpen && !StartupLoginBusy && StartupFeedback.Length > 0;
    public bool StartupFeedbackIsAdvice => _startupFeedback.Length > 0 && _startupFeedbackIsAdvice;
    public bool StartupRetryLimited => _startupRetryUntil is { } until && until > _schoolClock.GetUtcNow();
    public int StartupRetrySeconds => _startupRetryUntil is { } until
        ? Math.Max(0, (int)Math.Ceiling((until - _schoolClock.GetUtcNow()).TotalSeconds))
        : 0;
    public string StartupActionLabel => StartupLoginBusy ? "正在连接…" :
        StartupRetryLimited ? $"{StartupRetrySeconds} 秒后重试" :
        HasAccessChange ? "确认切换" : NoticeConnectionFormOpen && NoticeConnectionActive ? "重新连接" : "连接学校";
    public bool HasAccessChange => NoticeConnectionFormOpen && _noticeScreen is { } saved &&
        (!SameServer(NoticeServer, saved.Origin) || NoticeSchoolCode.Trim() != saved.SchoolCode ||
            NoticeLoginCode.Trim() != saved.LoginCode);
    public string AccessChangeHint => HasAccessChange && _noticeScreen is { } saved
        ? $"连接成功后将替换学校 {saved.SchoolCode} 的大屏账号 {saved.LoginCode}。"
        : "";

    private void NotifyAccessDestination()
    {
        Changed(nameof(HasAccessChange));
        Changed(nameof(AccessChangeHint));
        Changed(nameof(StartupActionLabel));
    }

    public bool HasAccessSummary => ShowStartupPresetCard || (NoticeConnectionFormOpen && NoticeConnectionActive);
    public string AccessSummaryTitle => ShowStartupPresetCard ? StartupPresetSchoolName : CurrentScreenLabel;
    public string AccessSummaryAddress => ShowStartupPresetCard ? StartupServerSummary : _noticeScreen?.Origin ?? "";
    public string CurrentScreenLabel => _noticeScreen is { } saved
        ? $"当前连接 · 学校 {saved.SchoolCode} · 大屏 {saved.LoginCode}" : "";

    private void NotifyAccessSummary()
    {
        NotifyAccessDestination();
        Changed(nameof(HasAccessSummary));
        Changed(nameof(AccessSummaryTitle));
        Changed(nameof(AccessSummaryAddress));
        Changed(nameof(CurrentScreenLabel));
        Changed(nameof(DisconnectExplanationText));
    }

    public string DisconnectRequestLabel => StartupLoginEnabled ? "断开并返回登录…" : "断开并返回演示…";
    public string DisconnectExplanationText => StartupLoginEnabled
        ? "断开后将清除当前 Windows 用户保存的学校登录，返回登录页。"
        : "断开后将清除当前 Windows 用户保存的学校登录，返回演示板。";
    public string DisconnectConfirmLabel => StartupLoginEnabled ? "断开并返回登录" : "断开并返回演示";

    private void InitializeStartupCredential()
    {
        HookStartupRetryTimer();
        NoticeStartupRead read;
        try { read = _noticeProfile.ReadStartup(); }
        catch (Exception error) when (IsNoticeStorageError(error))
        {
            read = new(SavedNoticeState.MalformedOrUnreadable, null);
        }

        switch (read.State)
        {
            case SavedNoticeState.Usable when read.Saved is { } saved:
                ApplySavedForLogin(saved);
                _noticeScreen = saved;
                _schoolNotices = true;
                InitializeSchoolDate();
                _startupFirstReadPending = true;
                SetNoticeStatus("正在连接学校作业板");
                UpdateNoticeList();
                return;

            case SavedNoticeState.SessionMissing when read.Saved is { } saved:
                ApplySavedForLogin(saved);
                ResetBoardForStartupLogin();
                if (!SchoolNoticeClient.TryOrigin(saved.Origin, out _))
                    ApplyStartupPreset();
                SetStartupFeedback(AppendStartupIssue("学校大屏绑定已失效，请重新验证 PIN。"), advice: true);
                SetStartupLoginOpen(true);
                UpdateNoticeList();
                return;

            case SavedNoticeState.MalformedOrUnreadable:
                ResetBoardForStartupLogin();
                ApplyStartupPreset();
                SetStartupFeedback(AppendStartupIssue("本机保存的学校登录无法读取，请重新连接（原文件未自动删除）。"), advice: true);
                SetStartupLoginOpen(true);
                UpdateNoticeList();
                return;

            default:
                ResetBoardForStartupLogin();
                ApplyStartupPreset();
                SetStartupLoginOpen(true);
                UpdateNoticeList();
                return;
        }
    }

    private string AppendStartupIssue(string baseMessage) =>
        _startupIssueMessage is { } issue ? $"{baseMessage} {issue}" : baseMessage;

    private void ResetBoardForStartupLogin()
    {
        _noticeScreen = null;
        _noticeSnapshot = null;
        _noticeSnapshotExpired = false;
        _schoolNotices = false;
        _boardDate = TrialBoard.Scope.Date;
        SetNoticeStatus("");
    }

    private void ApplySavedForLogin(SavedNoticeScreen saved)
    {
        _startupApplyingPrefill = true;
        try
        {
            NoticeServer = saved.Origin;
            NoticeSchoolCode = saved.SchoolCode;
            NoticeLoginCode = saved.LoginCode;
            NoticePin = "";
        }
        finally { _startupApplyingPrefill = false; }
    }

    private void ApplyStartupPreset()
    {
        if (_startup?.PresetDetailReader is null) return;
        SchoolAccessPresetReadResult result;
        try { result = _startup.PresetDetailReader(); }
        catch { return; }

        if (result.Preset is not { } preset)
        {
            if (result.Issue == SchoolAccessPresetReadIssue.InsecureScheme)
            {
                _startupReadIssue = result.Issue;
                _startupIssueMessage = result.IssueMessage;
                if (result.IssueMessage is { Length: > 0 } message)
                    SetStartupFeedback(message, advice: true);
            }
            return;
        }

        _detectedPreset = preset;
        AdoptPreset(preset);
    }

    private static bool SameServer(string left, string right) =>
        SchoolNoticeClient.TryOrigin(left, out var a) && SchoolNoticeClient.TryOrigin(right, out var b)
            ? a == b : left.Trim() == right.Trim();

    private bool MatchesCurrentSchool(SchoolAccessPreset preset) =>
        SameServer(NoticeServer, preset.BackendUrl) && NoticeSchoolCode.Trim() == (preset.SchoolCode ?? "").Trim();

    private void AdoptPreset(SchoolAccessPreset preset)
    {
        string code = preset.SchoolCode ?? "";
        bool changed = !MatchesCurrentSchool(preset);
        _beforeServerEdit = null;
        _startupPreset = preset;
        _startupServerEditor = false;
        _startupApplyingPrefill = true;
        try
        {
            if (changed)
            {
                NoticePin = "";
                NoticeLoginCode = "";
            }
            NoticeServer = preset.BackendUrl;
            NoticeSchoolCode = code;
        }
        finally { _startupApplyingPrefill = false; }
        NotifyStartupProperties();
    }

    internal void RefreshStartupPresetOnActivation()
    {
        if (!StartupLoginEnabled || !StartupLoginOpen || StartupLoginBusy ||
            EntryOpen || Detail is not null || HistoryOpen || NoticeCenterOpen || NoticeConnectionOpen)
            return;
        if (_startup?.PresetDetailReader is null) return;

        SchoolAccessPresetReadResult result;
        try { result = _startup.PresetDetailReader(); }
        catch { return; }

        bool samePreset = Equals(_detectedPreset, result.Preset);
        bool sameIssue = _startupReadIssue == result.Issue &&
            string.Equals(_startupIssueMessage, result.IssueMessage, StringComparison.Ordinal);
        if (samePreset && sameIssue) return;

        _detectedPreset = result.Preset;
        _startupReadIssue = result.Issue;
        _startupIssueMessage = result.IssueMessage;
        if (_detectedPreset is { } candidate && candidate != _startupPreset)
            SetStartupFeedback("检测到新的学校配置，当前学校未更改。", advice: true);
        else if (result.IssueMessage is { Length: > 0 } message)
            SetStartupFeedback(message, advice: true);
        else
            SetStartupFeedback("");
        NotifyStartupProperties();
    }

    private void SetStartupLoginOpen(bool open)
    {
        if (!StartupLoginEnabled && open) return;
        _startupLoginOpen = open;
        _beforeServerEdit = null;
        if (open)
        {
            _startupApplyingPrefill = true;
            try { NoticePin = ""; }
            finally { _startupApplyingPrefill = false; }
            if (_startupPreset is null) _startupServerEditor = true;
        }
        else
        {
            _startupFeedback = "";
            _startupFeedbackIsAdvice = false;
            _startupApplyingPrefill = true;
            try { NoticePin = ""; }
            finally { _startupApplyingPrefill = false; }
        }
        NotifyStartupProperties();
    }

    private void NotifyStartupProperties()
    {
        NotifyAccessSummary();
        foreach (string property in new[]
        {
            nameof(StartupLoginEnabled), nameof(StartupLoginOpen), nameof(StudyDateInTitle), nameof(StartupLoginBusy),
            nameof(ShowServerOptions), nameof(CanCancelServerEdit), nameof(ShowDetectedPreset), nameof(DetectedPresetLabel),
            nameof(HasStartupPreset), nameof(ShowStartupPresetCard), nameof(ShowStartupServerEditor),
            nameof(StartupPresetSchoolName), nameof(StartupPresetSourceLabel), nameof(StartupPresetCodeLabel),
            nameof(StartupServerSummary), nameof(StartupFeedback), nameof(HasStartupFeedback),
            nameof(StartupFeedbackIsAdvice), nameof(StartupRetryLimited), nameof(StartupRetrySeconds),
            nameof(StartupActionLabel), nameof(SyncLabel), nameof(DisconnectRequestLabel),
            nameof(DisconnectExplanationText), nameof(DisconnectConfirmLabel)
        }) Changed(property);
        RaiseCommandStates();
    }

    private void BeginServerEdit()
    {
        if (!StartupLoginOpen || StartupLoginBusy || _startupPreset is null || _startupServerEditor) return;
        _beforeServerEdit = (NoticeServer, NoticeSchoolCode, NoticeLoginCode, NoticePin);
        _startupServerEditor = true;
        NotifyStartupProperties();
    }

    private void UseDetectedPreset()
    {
        if (!StartupLoginOpen || StartupLoginBusy || _detectedPreset is not { } preset) return;
        AdoptPreset(preset);
        SetStartupFeedback("已采用学校配置，请核对后连接。", advice: true);
    }

    private bool CollapseStartupServerForBack()
    {
        if (!StartupLoginOpen || StartupLoginBusy || _beforeServerEdit is not { } old) return false;
        _beforeServerEdit = null;
        _startupApplyingPrefill = true;
        try
        {
            NoticeServer = old.Server;
            NoticeSchoolCode = old.Code;
            NoticeLoginCode = old.Account;
            NoticePin = old.Pin;
        }
        finally { _startupApplyingPrefill = false; }
        _startupServerEditor = false;
        SetStartupFeedback("");
        SetConnectionFeedback("");
        NotifyStartupProperties();
        return true;
    }

    private void CancelStartupLogin()
    {
        if (!StartupLoginOpen || !StartupLoginBusy) return;
        CancelNoticeRequest();
        SetConnectionFeedback("");
        SetStartupFeedback("已取消连接。", advice: true);
    }

    private void EnterDemoBoard()
    {
        if (!StartupLoginEnabled || !StartupLoginOpen) return;
        if (!FlushDrafts())
        {
            SetStartupFeedback("本机草稿未能保存，请稍后再进入演示板。", advice: false);
            return;
        }
        CancelNoticeRequest();
        _startupFirstReadPending = false;
        _noticeScreen = null;
        _noticeSnapshot = null;
        _noticeSnapshotExpired = false;
        _schoolNotices = false;
        _boardDate = TrialBoard.Scope.Date;
        SetNoticeStatus("");
        SetStartupFeedback("");
        SetStartupLoginOpen(false);
        ApplySchoolNoticeBoard();
        UpdateNoticeList();
    }

    private void ReturnToStartupLoginAfterDisconnect()
    {
        if (!StartupLoginEnabled) return;
        _startupFirstReadPending = false;
        _startupApplyingPrefill = true;
        try { NoticePin = ""; }
        finally { _startupApplyingPrefill = false; }

        SchoolAccessPreset? preset = null;
        try { preset = _startup?.PresetReader?.Invoke(); }
        catch { }
        _detectedPreset = preset;
        // Disconnecting from a screen is not consent to switch to a newly provisioned school.
        if (preset is not null && MatchesCurrentSchool(preset)) AdoptPreset(preset);
        else
        {
            _startupPreset = null;
            _startupServerEditor = true;
        }

        SetStartupFeedback("已断开学校大屏连接，本机草稿与待核实记录已保留。", advice: true);
        SetStartupLoginOpen(true);
        NotifyStartupProperties();
    }

    private void OpenStartupLoginForExpiredCredential(SavedNoticeScreen saved)
    {
        if (!StartupLoginEnabled) return;
        _startupApplyingPrefill = true;
        try
        {
            NoticeServer = saved.Origin;
            NoticeSchoolCode = saved.SchoolCode;
            NoticeLoginCode = saved.LoginCode;
            NoticePin = "";
        }
        finally { _startupApplyingPrefill = false; }
        _startupPreset = null;
        _startupServerEditor = false;
        _startupFirstReadPending = false;
        SetStartupFeedback("学校大屏绑定已失效，请重新验证 PIN。", advice: true);
        SetStartupLoginOpen(true);
    }

    internal bool TryImportStartupPreset(string path)
    {
        if (!StartupLoginOpen || StartupLoginBusy) return false;
        try
        {
            if (_startup?.PresetImporter is null)
            {
                SetStartupImportFailure("当前无法读取学校配置文件。");
                return false;
            }
            SchoolAccessPreset preset = _startup.PresetImporter(path);
            AdoptPreset(preset);
            SetStartupFeedback("已导入学校配置，请核对后连接。", advice: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or NotSupportedException)
        {
            SetStartupImportFailure(error.Message);
            return false;
        }
    }

    internal void SetStartupImportFailure(string message)
    {
        SetStartupFeedback(message, advice: false);
    }

    private void SetStartupFeedback(string message, bool advice = false)
    {
        _startupFeedback = message;
        _startupFeedbackIsAdvice = advice;
        Changed(nameof(StartupFeedback));
        Changed(nameof(HasStartupFeedback));
        Changed(nameof(StartupFeedbackIsAdvice));
    }

    private void SetStartupRetry(TimeSpan? delay)
    {
        if (delay is not { } value || value <= TimeSpan.Zero)
        {
            _startupRetryUntil = null;
            _startupRetryTimer.Stop();
        }
        else
        {
            HookStartupRetryTimer();
            _startupRetryUntil = _schoolClock.GetUtcNow() + value;
            _startupRetryTimer.Start();
        }
        Changed(nameof(StartupRetryLimited));
        Changed(nameof(StartupRetrySeconds));
        Changed(nameof(StartupActionLabel));
        RaiseCommandStates();
    }

    private void HookStartupRetryTimer()
    {
        if (_startupRetryTimerHooked) return;
        _startupRetryTimerHooked = true;
        _startupRetryTimer.Tick += (_, _) =>
        {
            if (_startupRetryUntil is { } until && _schoolClock.GetUtcNow() < until)
            {
                Changed(nameof(StartupRetrySeconds));
                Changed(nameof(StartupActionLabel));
                return;
            }
            _startupRetryUntil = null;
            _startupRetryTimer.Stop();
            Changed(nameof(StartupRetryLimited));
            Changed(nameof(StartupRetrySeconds));
            Changed(nameof(StartupActionLabel));
            RaiseCommandStates();
        };
    }
}
