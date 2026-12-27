using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using System.Windows.Input;
using Banjian.Core;

namespace Banjian;

internal sealed record HomeworkHistoryRow(int Revision, string Label, string Subtitle, string Body, bool IsCurrent);

internal sealed partial class BoardViewModel
{
    private sealed record HistoryTarget(BoardReadingScope Scope, BoardCard Card, SavedNoticeScreen? Screen,
        SchoolPublicationIdentity? Publication);

    private HistoryTarget? _historyTarget;
    private CancellationTokenSource? _historyRequest;
    private SchoolBoardSnapshot? _historyIndexedSnapshot;
    private SavedNoticeScreen? _historyIndexedScreen;
    private Dictionary<string, SchoolPublicationIdentity> _historyPublications = new(StringComparer.Ordinal);
    private readonly ObservableCollection<HomeworkHistoryRow> _historyRows = [];
    private HomeworkHistoryRow? _selectedHistoryRow;
    private int? _historyNextRevision;
    private bool _historyHasCurrent;
    private bool _historyFailed;
    private bool _retryLatest;
    private int _newerRevision;
    public string HistoryUpdateLabel => _newerRevision > 0 ? $"已有第 {_newerRevision} 版 · 查看" : "";
    public ICommand ViewLatestHistoryCommand { get; private set; } = null!;

    public bool HistoryOpen => _historyTarget is not null;
    public bool HistoryLoading => _historyRequest is not null;
    public bool HistoryHasMore => _historyNextRevision.HasValue;
    public bool HistoryCanRetry => _historyFailed && !HistoryLoading;
    internal int HomeworkHistoryAvailabilityVersion { get; private set; }
    public string HistorySubject => _historyTarget?.Card.Subject ?? "";
    public string HistoryTitle => _historyTarget is { } target ? $"历史版本 · {target.Card.Subject}" : "历史版本";
    public string HistorySubtitle { get; private set; } = "";
    public string HistoryStatus { get; private set; } = "";
    public IReadOnlyList<HomeworkHistoryRow> HistoryRows => _historyRows;
    public bool ShowHistoryVersionInfo => SelectedHistoryRow is { Revision: > 0 };
    public string HistoryBody => _selectedHistoryRow?.Body ?? "";
    public HomeworkHistoryRow? SelectedHistoryRow
    {
        get => _selectedHistoryRow;
        set
        {
            if (value is null || !HistoryRows.Contains(value) || _selectedHistoryRow == value) return;
            _selectedHistoryRow = value;
            UpdateReadingSteps();
            Changed();
            Changed(nameof(HistoryBody));
            Changed(nameof(ShowHistoryVersionInfo));
        }
    }

    public ICommand OpenHomeworkHistoryCommand { get; private set; } = null!;
    public ICommand CloseHomeworkHistoryCommand { get; private set; } = null!;
    public ICommand LoadMoreHomeworkHistoryCommand { get; private set; } = null!;
    public ICommand RetryHomeworkHistoryCommand { get; private set; } = null!;

    public bool CanOpenHomeworkHistory(BoardCard card) => _schoolNotices
        ? ResolveSchoolPublication(card.SubjectId) is not null
        : CanEditBoardCard(card);

    private void InitializeHomeworkHistory()
    {
        OpenHomeworkHistoryCommand = Command(value => OpenHomeworkHistory((BoardCard)value!),
            value => !EntryOpen && !NoticeCenterOpen && value is BoardCard card && CanOpenHomeworkHistory(card));
        CloseHomeworkHistoryCommand = Command(_ => CloseHomeworkHistory(byUser: true), _ => HistoryOpen);
        LoadMoreHomeworkHistoryCommand = Command(_ => _ = ReadHomeworkHistoryAsync(),
            _ => HistoryOpen && HistoryHasMore && !HistoryLoading && !_historyFailed);
        RetryHomeworkHistoryCommand = Command(_ => _ = ReadHomeworkHistoryAsync(_retryLatest), _ => HistoryCanRetry);
        ViewLatestHistoryCommand = Command(_ => _ = ReadHomeworkHistoryAsync(latest: true),
            _ => HistoryOpen && !HistoryLoading && _newerRevision > 0);
    }

    private SchoolPublicationIdentity? ResolveSchoolPublication(string publicationId)
    {
        if (_noticeSnapshot?.Date != _boardDate || !ReferenceEquals(_noticeSnapshot, _historyIndexedSnapshot) ||
            !ReferenceEquals(_noticeScreen, _historyIndexedScreen))
            return null;
        return _historyPublications.GetValueOrDefault(publicationId);
    }

    private void UpdateHomeworkHistoryAvailability()
    {
        var snapshot = _schoolNotices && _noticeSnapshot?.Date == _boardDate ? _noticeSnapshot : null;
        if (ReferenceEquals(snapshot, _historyIndexedSnapshot) && ReferenceEquals(_noticeScreen, _historyIndexedScreen)) return;
        _historyIndexedSnapshot = snapshot;
        _historyIndexedScreen = _noticeScreen;
        var previous = _historyPublications;
        _historyPublications = new(StringComparer.Ordinal);
        if (snapshot is not null && _historyIndexedScreen is { Session: { } session } screen &&
            SchoolNoticeClient.TryOrigin(screen.Origin, out var origin))
        {
            foreach (var assignment in snapshot.Assignments)
                if (assignment.Publication is { } target && target.PublicationId == assignment.Id && target.BoardDate == _boardDate &&
                    target.SubjectId == assignment.SubjectId && target.SchoolId == session.SchoolId && target.BindingId == session.BindingId &&
                    target.Origin == origin && target.WorkspaceIds.Count > 0)
                    _historyPublications.Add(assignment.Id, target);
        }
        if (previous.Count != _historyPublications.Count || previous.Keys.Any(id => !_historyPublications.ContainsKey(id)))
        {
            HomeworkHistoryAvailabilityVersion++;
            Changed(nameof(HomeworkHistoryAvailabilityVersion));
            Changed(nameof(ShowDetailHistory));
        }
    }

    private void OpenHomeworkHistory(BoardCard card)
    {
        if (AllCards.FirstOrDefault(item => item.SubjectId == card.SubjectId && item.Group == card.Group) is not { } currentCard ||
            !CanOpenHomeworkHistory(currentCard)) return;
        card = currentCard;
        if (_historyTarget is { } existing && existing.Card.SubjectId == card.SubjectId && existing.Card.Group == card.Group &&
            HomeworkHistoryTargetIsCurrent(existing)) return;
        SchoolPublicationIdentity? publication = _schoolNotices ? ResolveSchoolPublication(card.SubjectId) : null;
        if (_schoolNotices && publication is null) return;
        if (HasDetail && Detail?.RecordId != card.RecordId) ClearDetail();
        CancelHomeworkHistoryRequest();
        _historyTarget = new(ReadingScope, card, _schoolNotices ? _noticeScreen : null, publication);
        HistorySubtitle = $"{FormatBoardDate(_boardDate)} · {(string.IsNullOrWhiteSpace(card.Group) ? ClassName : card.Group)}";
        ResetHomeworkHistoryRows();
        if (publication is null)
        {
            AddHomeworkHistoryRows([new(0, "当前版本", "本机样例", HistoryText(card.Title, card.Body, card.Optional,
                card.Bring, card.BringDate, card.Submission, card.Deadline), true)]);
            HistoryStatus = "本机样例只保留当前版本。";
        }
        PublishHomeworkHistoryState();
        if (publication is not null) _ = ReadHomeworkHistoryAsync();
    }

    private bool HomeworkHistoryTargetIsCurrent(HistoryTarget target)
    {
        if (!ReferenceEquals(_historyTarget, target) || target.Scope != ReadingScope ||
            !AllCards.Any(card => card.SubjectId == target.Card.SubjectId && card.Group == target.Card.Group)) return false;
        if (target.Publication is not { } original) return !_schoolNotices;
        return ReferenceEquals(target.Screen, _noticeScreen) && ResolveSchoolPublication(original.PublicationId) is { } current &&
            original.SubjectId == current.SubjectId && original.WorkspaceIds.Count == current.WorkspaceIds.Count &&
            original.WorkspaceIds.ToHashSet(StringComparer.Ordinal).SetEquals(current.WorkspaceIds);
    }

    private void GuardHomeworkHistoryScope()
    {
        if (_historyTarget is not { } target) return;
        if (!HomeworkHistoryTargetIsCurrent(target)) CloseHomeworkHistory();
        else CheckHistoryRevision();
    }

    // The feed and history endpoints can arrive in either order. Never replace a
    // version under the reader, or offer a downgrade when the feed lags behind.
    private void CheckHistoryRevision()
    {
        int available = _historyTarget?.Publication is { } original
            ? ResolveSchoolPublication(original.PublicationId)?.Revision ?? 0 : 0;
        int newer = _historyHasCurrent && available > _historyRows[0].Revision ? available : 0;
        if (_newerRevision == newer) return;
        _newerRevision = newer;
        Changed(nameof(HistoryUpdateLabel));
        RaiseCommandStates();
    }

    private async Task ReadHomeworkHistoryAsync(bool latest = false)
    {
        if (HistoryLoading || _historyTarget is not { Publication: { } publication, Screen: { Session: { } session } screen } target)
            return;
        if (!HomeworkHistoryTargetIsCurrent(target))
        {
            CloseHomeworkHistory();
            return;
        }
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        _historyRequest = request;
        _retryLatest = latest;
        _historyFailed = false;
        HistoryStatus = latest ? "正在读取新版…" : _historyHasCurrent ? "正在读取更早的版本…" : "正在读取学校的作业版本…";
        PublishHomeworkHistoryRequestState();
        var origin = new Uri(screen.Origin);
        try
        {
            if (!_historyHasCurrent || latest)
            {
                var identity = ResolveSchoolPublication(publication.PublicationId)!;
                var current = await _noticeClient.ReadPublicationCurrentAsync(origin, session, identity, request.Token);
                if (!Active()) return;
                // Keep the old selection and page cursor until the replacement is verified.
                if (latest) ResetHomeworkHistoryRows();
                _retryLatest = false;
                _historyHasCurrent = true;
                _historyNextRevision = current.Revision > 1 ? current.Revision : null;
                AddHomeworkHistoryRows([HistoryRow(current, current: true)]);
                CheckHistoryRevision();
            }
            if (_historyNextRevision is { } before)
            {
                var page = await _noticeClient.ReadPublicationHistoryAsync(origin, session, publication, before, request.Token);
                if (!Active()) return;
                _historyNextRevision = page.NextBeforeRevision;
                if (page.Items.Length > 0)
                    AddHomeworkHistoryRows(page.Items.Select(version => HistoryRow(version, current: false)));
            }
            HistoryStatus = HistoryRows.Count > 1 ? "" : HistoryHasMore
                ? "可继续加载更早的记录。" : "当前范围仅有一个可查看的版本。";
        }
        catch (SchoolNoticeException error) when (error.IsBindingRevoked && Active())
        {
            CloseHomeworkHistory();
            InvalidateNoticeScreen(screen);
        }
        catch (SchoolNoticeException error) when (Active() && error.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or
            HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            ResetHomeworkHistoryRows();
            NotifyHomeworkHistoryRows();
            HistoryStatus = "当前大屏暂时无法读取这项作业的版本。请刷新板面后重试。";
        }
        catch (Exception error) when (IsNoticeReadError(error))
        {
            if (!Active()) return;
            _historyFailed = true;
            HistoryStatus = "暂时无法读取版本。可以重试。";
        }
        finally
        {
            if (ReferenceEquals(_historyRequest, request))
            {
                _historyRequest = null;
                PublishHomeworkHistoryRequestState();
            }
        }

        bool Active() => ReferenceEquals(_historyRequest, request) && HomeworkHistoryTargetIsCurrent(target);
    }

    private void CloseHomeworkHistory(bool byUser = false)
    {
        if (!HistoryOpen) return;
        if (byUser && !HasDetail) BoardReaderClosingByUser?.Invoke();
        CancelHomeworkHistoryRequest();
        _historyTarget = null;
        HistorySubtitle = "";
        ResetHomeworkHistoryRows();
        PublishHomeworkHistoryState();
    }

    private void CancelHomeworkHistoryRequest()
    {
        var request = _historyRequest;
        _historyRequest = null;
        request?.Cancel();
    }

    private void ResetHomeworkHistoryRows()
    {
        _historyNextRevision = null;
        _historyHasCurrent = false;
        _retryLatest = false;
        CheckHistoryRevision();
        _historyFailed = false;
        _selectedHistoryRow = null;
        _historyRows.Clear();
        HistoryStatus = "";
    }

    private void AddHomeworkHistoryRows(IEnumerable<HomeworkHistoryRow> rows)
    {
        foreach (var row in rows) _historyRows.Add(row);
        if (_selectedHistoryRow is null && _historyRows.FirstOrDefault() is { } first) SelectedHistoryRow = first;
    }

    private void NotifyHomeworkHistoryRows()
    {
        Changed(nameof(SelectedHistoryRow));
        Changed(nameof(HistoryBody));
        Changed(nameof(ShowHistoryVersionInfo));
    }

    private void PublishHomeworkHistoryState()
    {
        Changed(nameof(HistorySubject));
        Changed(nameof(HistoryTitle));
        Changed(nameof(HistoryReturnLabel));
        Changed(nameof(HistorySubtitle));
        NotifyHomeworkHistoryRows();
        Changed(nameof(HistoryOpen));
        PublishHomeworkHistoryRequestState();
    }

    private void PublishHomeworkHistoryRequestState()
    {
        UpdateReadingSteps();
        Changed(nameof(HistoryStatus));
        Changed(nameof(HistoryLoading));
        Changed(nameof(HistoryHasMore));
        Changed(nameof(HistoryCanRetry));
        RaiseCommandStates();
    }

    private static HomeworkHistoryRow HistoryRow(SchoolPublicationVersion version, bool current)
    {
        const string dateTime = "M 月 d 日 HH:mm";
        string changed = version.ChangedAt.ToOffset(TimeSpan.FromHours(8)).ToString(dateTime, CultureInfo.InvariantCulture);
        string subtitle = string.IsNullOrWhiteSpace(version.Actor) ? changed : $"{changed} · {version.Actor}";
        string label = $"第 {version.Revision} 版";
        if (version.IsPurged) return new(version.Revision, label, subtitle, "此版本的正文已清理。", current);
        return new(version.Revision, label, subtitle, HistoryText(version.Title, version.Content, version.Optional,
            version.Bring, version.BringDate?.ToString("M 月 d 日", CultureInfo.InvariantCulture) ?? "", version.Submission,
            version.DueAt?.ToOffset(TimeSpan.FromHours(8)).ToString(dateTime, CultureInfo.InvariantCulture) ?? ""), current);
    }

    private static string HistoryText(string title, string content, string optional, string bring, string bringDate,
        string submission, string deadline)
    {
        var paragraphs = new List<string>();
        if (!string.IsNullOrWhiteSpace(title) && title != content) paragraphs.Add(title);
        if (!string.IsNullOrWhiteSpace(content)) paragraphs.Add(content);
        if (!string.IsNullOrWhiteSpace(optional)) paragraphs.Add($"选做 · {optional}");
        if (!string.IsNullOrWhiteSpace(bring)) paragraphs.Add(string.IsNullOrWhiteSpace(bringDate) ? $"需带 · {bring}" : $"需带 · {bringDate} · {bring}");
        if (!string.IsNullOrWhiteSpace(submission)) paragraphs.Add($"提交 · {submission}");
        if (!string.IsNullOrWhiteSpace(deadline)) paragraphs.Add($"截止 · {deadline}");
        return paragraphs.Count == 0 ? "此版本没有正文。" : string.Join("\n\n", paragraphs);
    }
}
