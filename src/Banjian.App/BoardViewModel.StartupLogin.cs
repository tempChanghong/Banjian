using Avalonia.Threading;
using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    private StartupSchoolContext? _startup;
    private SchoolAccessPreset? _startupPreset;
    private bool _startupLoginOpen;
    private bool _startupServerEditor;
    private bool _startupUserEdited;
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
    public bool HasStartupPreset => _startupPreset is not null;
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
        StartupRetryLimited ? $"请 {StartupRetrySeconds} 秒后重试" : "连接学校";
    public string DisconnectRequestLabel => StartupLoginEnabled ? "断开并返回登录…" : "断开并返回演示…";
    public string DisconnectExplanationText => StartupLoginEnabled
        ? "将清除当前 Windows 用户保存的学校登录，并立即返回登录页。"
        : "将清除当前 Windows 用户保存的学校登录，并返回演示板。";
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
                _boardDate = SchoolToday;
                _startupFirstReadPending = true;
                SetNoticeStatus("正在连接学校作业板");
                UpdateNoticeList();
                return;

            case SavedNoticeState.SessionMissing when read.Saved is { } saved:
                ApplySavedForLogin(saved);
                ResetBoardForStartupLogin();
                if (!SchoolNoticeClient.TryOrigin(saved.Origin, out _))
                    ApplyStartupPreset(onlyMissing: true);
                SetStartupFeedback(AppendStartupIssue("学校大屏绑定已失效，请重新验证 PIN。"), advice: true);
                SetStartupLoginOpen(true);
                UpdateNoticeList();
                return;

            case SavedNoticeState.MalformedOrUnreadable:
                ResetBoardForStartupLogin();
                ApplyStartupPreset(onlyMissing: false);
                SetStartupFeedback(AppendStartupIssue("本机保存的学校登录无法读取，请重新连接（原文件未自动删除）。"), advice: true);
                SetStartupLoginOpen(true);
                UpdateNoticeList();
                return;

            default:
                ResetBoardForStartupLogin();
                ApplyStartupPreset(onlyMissing: false);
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

    private void ApplyStartupPreset(bool onlyMissing)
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

        _startupPreset = preset;
        _startupReadIssue = SchoolAccessPresetReadIssue.None;
        _startupIssueMessage = null;
        _startupApplyingPrefill = true;
        try
        {
            if (!onlyMissing || string.IsNullOrWhiteSpace(NoticeServer) ||
                !SchoolNoticeClient.TryOrigin(NoticeServer, out _))
                NoticeServer = preset.BackendUrl;
            if (!onlyMissing || string.IsNullOrWhiteSpace(NoticeSchoolCode))
                NoticeSchoolCode = preset.SchoolCode ?? "";
        }
        finally { _startupApplyingPrefill = false; }
        _startupServerEditor = false;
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

        bool samePreset = Equals(_startupPreset, result.Preset);
        bool sameIssue = _startupReadIssue == result.Issue &&
            string.Equals(_startupIssueMessage, result.IssueMessage, StringComparison.Ordinal);
        if (samePreset && sameIssue) return;

        if (result.Preset is { } preset)
        {
            _startupPreset = preset;
            _startupReadIssue = SchoolAccessPresetReadIssue.None;
            _startupIssueMessage = null;
            if (!_startupUserEdited)
            {
                _startupApplyingPrefill = true;
                try
                {
                    NoticeServer = preset.BackendUrl;
                    NoticeSchoolCode = preset.SchoolCode ?? "";
                }
                finally { _startupApplyingPrefill = false; }
                _startupServerEditor = false;
                SetStartupFeedback("已读取新的学校预配置，请继续输入本机大屏账号与 PIN。", advice: true);
            }
            else
            {
                SetStartupFeedback("检测到新的学校预配置，如需使用可点击“使用已识别的学校服务器”。", advice: true);
            }
            NotifyStartupProperties();
            return;
        }

        _startupReadIssue = result.Issue;
        _startupIssueMessage = result.IssueMessage;
        if (result.Issue == SchoolAccessPresetReadIssue.InsecureScheme &&
            !SchoolNoticeClient.TryOrigin(NoticeServer, out _) &&
            result.IssueMessage is { Length: > 0 } message)
            SetStartupFeedback(message, advice: true);
        NotifyStartupProperties();
    }

    private void SetStartupLoginOpen(bool open)
    {
        if (!StartupLoginEnabled && open) return;
        _startupLoginOpen = open;
        if (open)
        {
            _startupApplyingPrefill = true;
            try { NoticePin = ""; }
            finally { _startupApplyingPrefill = false; }
            if (_startupPreset is null) _startupServerEditor = true;
        }
        else
        {
            _startupRetryTimer.Stop();
            _startupRetryUntil = null;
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
        foreach (string property in new[]
        {
            nameof(StartupLoginEnabled), nameof(StartupLoginOpen), nameof(StartupLoginBusy),
            nameof(HasStartupPreset), nameof(ShowStartupPresetCard), nameof(ShowStartupServerEditor),
            nameof(StartupPresetSchoolName), nameof(StartupPresetSourceLabel), nameof(StartupPresetCodeLabel),
            nameof(StartupServerSummary), nameof(StartupFeedback), nameof(HasStartupFeedback),
            nameof(StartupFeedbackIsAdvice), nameof(StartupRetryLimited), nameof(StartupRetrySeconds),
            nameof(StartupActionLabel), nameof(SyncLabel), nameof(DisconnectRequestLabel),
            nameof(DisconnectExplanationText), nameof(DisconnectConfirmLabel)
        }) Changed(property);
        RaiseCommandStates();
    }

    private void MarkStartupLoginEdited()
    {
        if (!StartupLoginEnabled || !StartupLoginOpen || _startupApplyingPrefill || _startupUserEdited) return;
        _startupUserEdited = true;
        NotifyStartupProperties();
    }

    private void ToggleChangeServer()
    {
        if (!StartupLoginOpen || _startupPreset is null) return;
        _startupUserEdited = true;
        _startupServerEditor = !_startupServerEditor;
        NotifyStartupProperties();
    }

    private bool CollapseStartupServerForBack()
    {
        if (!StartupLoginOpen) return false;
        if (!_startupServerEditor || _startupPreset is null) return false;
        _startupServerEditor = false;
        NotifyStartupProperties();
        return true;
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
        _startupUserEdited = false;
        _startupApplyingPrefill = true;
        try { NoticePin = ""; }
        finally { _startupApplyingPrefill = false; }

        SchoolAccessPreset? preset = null;
        try { preset = _startup?.PresetReader?.Invoke(); }
        catch { }
        if (preset is not null)
        {
            _startupPreset = preset;
            _startupApplyingPrefill = true;
            try
            {
                NoticeServer = preset.BackendUrl;
                NoticeSchoolCode = preset.SchoolCode ?? NoticeSchoolCode;
            }
            finally { _startupApplyingPrefill = false; }
            _startupServerEditor = false;
        }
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
        _startupUserEdited = false;
        _startupFirstReadPending = false;
        SetStartupFeedback("学校大屏绑定已失效，请重新验证 PIN。", advice: true);
        SetStartupLoginOpen(true);
    }

    internal bool TryImportStartupPreset(string path)
    {
        if (!StartupLoginEnabled) return false;
        try
        {
            if (_startup?.PresetImporter is null)
            {
                SetStartupImportFailure("当前无法读取学校配置文件。");
                return false;
            }
            SchoolAccessPreset preset = _startup.PresetImporter(path);
            _startupApplyingPrefill = true;
            try
            {
                NoticeServer = preset.BackendUrl;
                NoticeSchoolCode = preset.SchoolCode ?? "";
                NoticePin = "";
            }
            finally { _startupApplyingPrefill = false; }
            _startupPreset = preset;
            _startupServerEditor = false;
            _startupUserEdited = false;
            SetStartupFeedback("已导入学校配置，请填写本机大屏账号与 PIN。", advice: true);
            NotifyStartupProperties();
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
