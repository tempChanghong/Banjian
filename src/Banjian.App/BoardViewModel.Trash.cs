using System.Net;
using System.Windows.Input;
using Banjian.Core;

namespace Banjian;

internal sealed partial class BoardViewModel
{
    private enum TrashPage { Closed, List, Delete, Restore, Conflict, Deleted, Restored, Pending, Error }
    internal sealed record TrashRow(TrashItem Item, string Label)
    {
        public string Preview => Item.Content;
        public string Time => $"{Item.DeletedAt.ToOffset(HomeworkQuickDeadlines.SchoolOffset):HH:mm}  大屏删除，" +
            $"{Item.ExpiresAt.ToOffset(HomeworkQuickDeadlines.SchoolOffset):M月d日 HH:mm} 清除";
    }

    private TrashJournal? _trashJournal;
    private CancellationTokenSource? _trashJob;
    private TrashPage _trashPage;
    private TrashOperation? _deletion;
    private TrashItem? _trashItem;
    private TrashReview? _trashReview;
    private string _trashMessage = "";
    private int _trashGeneration;
    private bool _trashLookupStarted;
    private bool _trashMissing;
    private bool _trashReadFailure;
    public TrashRow[] TrashRows { get; private set; } = [];
    public bool TrashOpen => _trashPage != TrashPage.Closed;
    public bool TrashBusy => _trashJob is not null;
    private bool SupportsTrash => _schoolNotices && !SchoolBoardQuarantined && !PreviewReadOnly && !TemporaryEntry &&
        _liveScreen == _noticeScreen && _liveContext is { SupportsPublicationTrash: true };
    public bool ShowTrashMenu => SupportsTrash || _trashJournal?.Pending is not null;
    public string TrashMenuLabel => _trashJournal?.Pending is null ? "作业回收站" : "回收站 · 结果待核对";
    public string DeleteHomeworkLabel => _trashJournal?.Pending is null ? "删除作业" : "核对原操作";
    public bool ShowDeleteHomework => SupportsTrash && IsSchoolCardEditing && !ShowSchoolEditRecovery &&
        _schoolCardEdit is { } edit && _liveContext!.CanManageTrash(edit.Choice.TargetId) &&
        !ShowSchoolEditReview && _schoolEditBaseline is { IsBoardCopy: false, IsCertified: false, TeacherManaged: false, EditIdentity: not null };
    private bool CanDeleteHomework => ShowDeleteHomework && !TrashOpen && !TrashBusy && CanEditSchoolCardDraft &&
        !SchoolEditConflictNeedsReview && _schoolEditAccess == SchoolEditAccess.Available &&
        _schoolCardEdit is { } edit && IsLiveDestinationAvailable(edit.Choice);
    public string TrashTitle => _trashPage switch
    {
        TrashPage.Delete => "删除这条作业？",
        TrashPage.Restore => "恢复到原日期？",
        TrashPage.Conflict => "作业有变化，请核对",
        TrashPage.Deleted => "已移入回收站",
        TrashPage.Restored => "已恢复作业",
        TrashPage.Pending => "核对原操作",
        _ => "作业回收站",
    };
    public string TrashMessage => _trashMessage;
    public string TrashSummary { get; private set; } = "";
    public string TrashContent { get; private set; } = "";
    public bool TrashCompare => _trashPage == TrashPage.Conflict;
    public string TrashCurrent => _trashReview?.Current.Count > 0
        ? string.Join("\n\n", _trashReview.Current) : "原发布已变化。单独恢复只会在本班增加一条作业。";
    public bool TrashListVisible => _trashPage == TrashPage.List;
    public bool TrashDanger => _trashPage == TrashPage.Delete;
    public string TrashCloseLabel => _trashPage is TrashPage.Delete or TrashPage.Restore or TrashPage.Conflict ? "取消" : "收起";
    public string TrashActionLabel => _trashPage switch
    {
        TrashPage.Delete => "移入回收站",
        TrashPage.Restore => "恢复作业",
        TrashPage.Conflict => "保留现有，单独恢复",
        TrashPage.Deleted => "撤销删除",
        TrashPage.Restored => "查看原日期",
        TrashPage.Pending => "查询回执",
        _ => "刷新",
    };
    public bool TrashCanAcknowledge => _trashMissing && !TrashBusy && _trashPage == TrashPage.Pending;
    public ICommand OpenTrashCommand { get; private set; } = null!;
    public ICommand RequestDeleteCommand { get; private set; } = null!;
    public ICommand PickTrashCommand { get; private set; } = null!;
    public ICommand TrashActionCommand { get; private set; } = null!;
    public ICommand TrashAcknowledgeCommand { get; private set; } = null!;

    private void InitializeTrash()
    {
        OpenTrashCommand = Command(_ =>
        {
            OpenEntry();
            _ = RunTrashAsync(null);
        }, _ => ShowTrashMenu && !EntryOpen && !HasLiveJob && !TrashBusy && !NoticeCenterOpen && !HistoryOpen);
        RequestDeleteCommand = Command(_ =>
        {
            if (!FlushDrafts()) return;
            if (_trashJournal?.Pending is not null || _trashReadFailure) { _ = RunTrashAsync(null); return; }
            var edit = _schoolCardEdit!;
            var baseline = _schoolEditBaseline!;
            _deletion = new(Guid.NewGuid(), edit.Workspace.Scope, edit.Choice.TargetId, edit.Choice.SubjectId,
                edit.Original.PublicationId, baseline.Revision, null);
            TrashSummary = Label(edit.Choice, _deletion.Scope.Date);
            TrashContent = baseline.Content;
            var now = SchoolNow.ToOffset(HomeworkQuickDeadlines.SchoolOffset);
            string until = now.Hour == 23 && now.Minute >= 50
                ? $"距清除只剩约 {60 - now.Minute} 分钟。" : "明天 00:00 前可恢复。";
            Present(TrashPage.Delete, $"仅移走该班组的学校版本。{until}" +
                (CanDiscardSchoolEditDraft ? " 未提交的本机修改会保留。" : ""));
        }, _ => CanDeleteHomework);
        PickTrashCommand = Command(value =>
        {
            var row = (TrashRow)value!;
            _trashItem = row.Item;
            TrashContent = row.Preview;
            TrashSummary = row.Label;
            TrashRows = [];
            Present(TrashPage.Restore, "将恢复到原来的日期和班组，现有作业会保留。");
        }, value => !TrashBusy && TrashListVisible && value is TrashRow row && TrashRows.Contains(row) && row.Item.ExpiresAt > SchoolNow);
        TrashActionCommand = Command(_ => ActOnTrash(), _ => TrashOpen && !TrashBusy);
        TrashAcknowledgeCommand = Command(_ =>
        {
            if (!RunLocal(() => _trashJournal!.Finish(_trashJournal.Pending!, null, SchoolToday))) return;
            _trashMissing = false;
            _ = RunTrashAsync(null);
        }, _ => TrashCanAcknowledge);
    }

    private static string Label(SchoolEntryChoice choice, DateOnly date) => $"{date:M月d日}   {choice.Subject}   {choice.Target}";

    private void Present(TrashPage page, string message)
    {
        _trashPage = page;
        _trashMessage = message;
        if (page != TrashPage.Conflict) _trashReview = null;
        if (page is TrashPage.List or TrashPage.Error or TrashPage.Pending)
        {
            _trashItem = null;
            TrashContent = TrashSummary = "";
        }
        if (page != TrashPage.List) TrashRows = [];
        NotifyTrash();
    }

    private void NotifyTrash()
    {
        foreach (string name in new[] { nameof(TrashTitle), nameof(TrashRows), nameof(TrashContent), nameof(TrashSummary),
            nameof(TrashCurrent), nameof(TrashCompare), nameof(TrashListVisible), nameof(TrashMessage), nameof(TrashCloseLabel),
            nameof(TrashActionLabel), nameof(TrashBusy), nameof(TrashCanAcknowledge), nameof(TrashDanger),
            nameof(ShowTrashMenu), nameof(TrashMenuLabel), nameof(DeleteHomeworkLabel), nameof(ShowRegularComposer), nameof(TrashOpen) })
            Changed(name);
        RaiseCommandStates();
    }

    private void ResetTrash()
    {
        var job = _trashJob;
        _trashJob = null;
        job?.Cancel();
        _deletion = null;
        _trashMissing = false;
        _trashItem = null;
        TrashContent = TrashSummary = "";
        if (TrashOpen) Present(TrashPage.Closed, "");
    }

    private void DismissTrash()
    {
        if (TrashBusy) return;
        if (_trashPage == TrashPage.Delete) { ResetTrash(); UpdateLiveEntry(); }
        else if (_trashPage is TrashPage.Restore or TrashPage.Conflict) _ = RunTrashAsync(null);
        else CloseEntry();
    }

    private void ActOnTrash()
    {
        if (_trashPage == TrashPage.Delete) _ = RunTrashAsync(_deletion);
        else if (_trashPage is TrashPage.Deleted or TrashPage.Restore or TrashPage.Conflict && _trashItem is { } item)
        {
            if (item.ExpiresAt <= SchoolNow) { Present(TrashPage.Error, "已过恢复期限。"); return; }
            var scope = _trashJournal!.Scope with { Date = item.BoardDate };
            _ = RunTrashAsync(new(Guid.NewGuid(), scope, item.WorkspaceId, item.SubjectId,
                item.PublicationId, item.DeletedRevision, item.TrashId), _trashReview?.Token);
        }
        else if (_trashPage == TrashPage.Restored && _trashItem is { } restored)
        {
            CloseEntry();
            if (!EntryOpen && _studyDate is null) SelectBoardDate(restored.BoardDate, followToday: false);
        }
        else _ = RunTrashAsync(null);
    }

    private void ExpireTrash()
    {
        if (!TrashOpen || TrashBusy) return;
        if (_trashItem is { } item && item.ExpiresAt <= SchoolNow && _trashPage != TrashPage.Restored)
            Present(TrashPage.Error, "已过恢复期限。");
        else if (TrashRows.Any(row => row.Item.ExpiresAt <= SchoolNow))
        {
            TrashRows = TrashRows.Where(row => row.Item.ExpiresAt > SchoolNow).ToArray();
            Present(TrashPage.List, TrashRows.Length == 0 ? "今天还没有可恢复的作业。" : "每天 00:00 自动清除");
        }
    }

    private void BindTrash(SavedNoticeScreen saved, SchoolEntryContext context)
    {
        var scope = context.Scope(new Uri(saved.Origin), default);
        if (_trashJournal?.Scope == scope) return;
        ResetTrash();
        _trashJournal = null;
        _trashLookupStarted = false;
        _trashReadFailure = !RunLocal(() => _trashJournal = new(_entryProfile, scope), clearFeedback: false);
        if (_trashJournal is { } journal) ApplyTrashRemovals(journal);
    }

    private void ApplyTrashRemovals(TrashJournal journal)
    {
        _homeworkCache?.ApplyRemovals(journal);
        if (_noticeSnapshot is { } snapshot) _noticeSnapshot = journal.Filter(snapshot);
    }

    private void RecoverTrash()
    {
        if (_trashLookupStarted || _trashJournal?.Pending is null || EntryOpen || TrashBusy || TemporaryEntry) return;
        _trashLookupStarted = true;
        _ = RunTrashAsync(null, silent: true);
    }

    private const string BrowserOriginHint = "学校将请求识别为已停用的网页大屏，请联系管理员检查代理设置。";

    private static bool IsTrashRejection(SchoolNoticeException error) => error.IsKvFailure &&
        (error.Status, error.Code) is
            (HttpStatusCode.Gone, "HOMEWORK_TRASH_EXPIRED") or
            (HttpStatusCode.NotFound, "HOMEWORK_TRASH_NOT_FOUND") or
            (HttpStatusCode.Forbidden, "SCREEN_TARGET_FORBIDDEN" or "HOMEWORK_TRASH_TEACHER_REQUIRED") or
            (HttpStatusCode.PreconditionRequired, "PUBLICATION_REVISION_REQUIRED") or
            (HttpStatusCode.UnprocessableEntity, "HOMEWORK_TRASH_TARGET_REQUIRED" or "HOMEWORK_TRASH_SCOPE") or
            (HttpStatusCode.Conflict, "HOMEWORK_TRASH_CONFLICT" or "PUBLICATION_REVISION_CONFLICT" or
                "HOMEWORK_ALREADY_RESTORED" or "DUPLICATE_ASSIGNMENT_SUSPECTED");

    private async Task RunTrashAsync(TrashOperation? write, string? token = null, bool silent = false)
    {
        if (TrashBusy || _noticeScreen is not { Session: { } session } screen) return;
        if (_trashJournal is null && _liveContext is { } live && !TemporaryEntry) BindTrash(screen, live);
        if (_trashJournal is not { } journal)
        {
            Present(TrashPage.Error, "本机操作记录暂时无法读取，已暂停删除和恢复。");
            return;
        }
        var origin = new Uri(screen.Origin);
        using var job = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        bool Current() => _trashJob == job && _noticeScreen == screen && _trashJournal == journal;
        void Report(TrashPage page, string message)
        {
            if (!Current()) return;
            if (silent) SetLiveSaveNotice(message);
            else Present(page, message);
        }
        _trashJob = job;
        var pending = journal.Pending;
        _trashMissing = false;
        if (!silent)
        {
            if (write is null) Present(pending is null ? TrashPage.List : TrashPage.Pending,
                pending is null ? "正在读取回收站…" : "正在核对原操作…");
            else { _trashMessage = write.Restore ? "正在恢复…" : "正在移入回收站…"; NotifyTrash(); }
        }
        try
        {
            var context = pending is null
                ? await _noticeClient.ReadEntryContextAsync(origin, session, job.Token)
                : await _noticeClient.ReadReceiptContextAsync(origin, session, job.Token);
            if (!Current()) return;
            if (context.Scope(origin, default) != journal.Scope || context.CredentialVersion != _liveContext?.CredentialVersion)
            {
                Report(TrashPage.Error, "学校、学期或班级已变化，请重新打开。");
                _ = RefreshLiveContextAsync(force: true);
                return;
            }
            if (pending is null && !context.SupportsPublicationTrash)
            {
                Report(TrashPage.Error, "学校暂未开放作业回收站。");
                return;
            }
            var op = pending ?? write;
            if (op is null)
            {
                var items = new List<TrashItem>();
                bool incomplete = false;
                if (context.SupportsTrashPages)
                    items.AddRange(await _noticeClient.ReadScreenTrashAsync(origin, session, context, job.Token));
                else
                {
                    foreach (var target in context.Choices.Select(c => c.TargetId).Distinct().Where(context.CanManageTrash))
                    {
                        try { items.AddRange(await _noticeClient.ReadTrashAsync(origin, session, context, target, job.Token)); }
                        catch (SchoolNoticeException e) when (e is { IsKvFailure: true, Status: HttpStatusCode.Forbidden, Code: "SCREEN_TARGET_FORBIDDEN" })
                        { incomplete = true; }
                        if (!Current()) return;
                    }
                }
                if (!Current()) return;
                var choices = context.Choices.ToLookup(c => (c.TargetId, c.SubjectId));
                var entries = new List<TrashRow>();
                foreach (var item in items.Where(i => i.ExpiresAt > SchoolNow))
                {
                    if (choices[(item.WorkspaceId, item.SubjectId)].FirstOrDefault() is { } choice)
                        entries.Add(new(item, Label(choice, item.BoardDate)));
                    else incomplete = true;
                }
                TrashRows = entries.OrderByDescending(row => row.Item.DeletedAt)
                    .ThenByDescending(row => row.Item.TrashId, StringComparer.Ordinal).ToArray();
                Report(TrashPage.List, incomplete ? "部分班组或科目无法核对，仅显示可管理的记录。" :
                    TrashRows.Length == 0 ? "今天还没有可恢复的作业。" : "按删除时间排列，明天 00:00 自动清除。");
                return;
            }

            TrashReceipt receipt;
            if (pending is not null)
            {
                // KV keeps the receipt route readable even when new trash writes are disabled.
                if (!context.SupportsPublicationEditReceiptLookup)
                {
                    Report(TrashPage.Pending, "学校暂不支持查询回执，原操作编号已保留。");
                    return;
                }
                TrashReceipt? found;
                try { found = await _noticeClient.FindTrashReceiptAsync(origin, session, context, pending, job.Token); }
                catch (SchoolNoticeException error) when (error.IsKvFailure && error.Status == HttpStatusCode.NotFound &&
                    error.Code == "HOMEWORK_TRASH_NOT_FOUND")
                { found = null; }
                catch (InvalidDataException) when (journal.RequestConflict)
                { found = null; }
                if (found is null || journal.RequestConflict)
                {
                    if (!Current()) return;
                    var fresh = await _noticeClient.ReadAsync(origin, session, pending.Scope.Date, job.Token);
                    if (!Current()) return;
                    if (!fresh.WorkspaceIds.Contains(pending.WorkspaceId) || SchoolBoardQuarantined)
                    {
                        Report(TrashPage.Pending, "暂时无法核实原班组，操作编号已保留。");
                        return;
                    }
                    var matches = fresh.Assignments.Where(a => a.SubjectId == pending.SubjectId &&
                        fresh.AssignmentTargets.TryGetValue(a.Id, out var ids) && ids.Contains(pending.WorkspaceId));
                    _trashMissing = !silent;
                    Report(TrashPage.Pending, silent ? "回收站有待核对操作，请在更多中查看。" : journal.RequestConflict ?
                        "操作编号冲突，无法确认本次结果。请人工核对学校作业，结束核对不会重发。" :
                        $"学校暂未找到回执，原请求可能还在途中。请核对 {pending.Scope.Date:M月d日} 的学校作业。结束核对不会重发请求。");
                    if (!silent)
                    {
                        TrashSummary = _liveContext?.Choices.FirstOrDefault(c => c.TargetId == pending.WorkspaceId && c.SubjectId == pending.SubjectId)
                            is { } destination ? Label(destination, pending.Scope.Date) : $"{pending.Scope.Date:M月d日}";
                        TrashContent = string.Join("\n\n", matches.Select(a => a.Content));
                        if (TrashContent.Length == 0) TrashContent = "该班组当前没有这科作业。";
                    }
                    RequestLiveBoardRefresh();
                    return;
                }
                receipt = found;
            }
            else
            {
                var choice = context.Choices.FirstOrDefault(c => c.SubjectId == op.SubjectId && c.TargetId == op.WorkspaceId);
                if (choice is null || !context.CanManageTrash(op.WorkspaceId) ||
                    (!op.Restore && (_schoolCardEdit is not { } edit || !CurrentSchoolEditScope ||
                    op.PublicationId != edit.Original.PublicationId || op.Scope != edit.Workspace.Scope || !ShowDeleteHomework ||
                    !SameLiveDestination(choice, edit.Choice) || _schoolEditBaseline?.Revision != op.Revision || ShowSchoolEditRecovery)))
                {
                    Report(TrashPage.Error, "作业或班组有变化，请刷新后重新选择。");
                    return;
                }
                if (op.Restore && (_trashItem is not { } item || item.ExpiresAt <= SchoolNow))
                {
                    Report(TrashPage.Error, "已过恢复期限。");
                    return;
                }
                if (SchoolBoardQuarantined)
                {
                    Report(TrashPage.Error, "请先刷新学校作业板，核实班级后再操作。");
                    return;
                }
                journal.Begin(op);
                try { receipt = await _noticeClient.SendTrashAsync(origin, session, context, op, token, job.Token); }
                catch (SchoolNoticeException error) when (error is { IsKvFailure: true, Status: HttpStatusCode.Conflict,
                    Code: "HOMEWORK_TRASH_REQUEST_CONFLICT" })
                {
                    if (!Current()) return;
                    journal.MarkRequestConflict(op);
                    Report(TrashPage.Pending, RequestConflictHint);
                    return;
                }
                catch (SchoolNoticeException error) when (IsTrashRejection(error))
                {
                    if (!Current()) return;
                    journal.Finish(op, null, SchoolToday);
                    if (error.Code == "HOMEWORK_TRASH_CONFLICT" && op.Restore)
                    {
                        var review = await _noticeClient.ReadTrashReviewAsync(origin, session, op, error, job.Token);
                        if (!Current()) return;
                        _trashReview = review;
                        Report(TrashPage.Conflict, token is null
                            ? "请对照两份内容。单独恢复会保留现有作业。"
                            : "核对期间学校作业再次变化，请重新确认。");
                        return;
                    }
                    throw;
                }
            }
            if (!Current()) return;
            journal.Finish(op, receipt, SchoolToday);
            _trashGeneration++;
            CancelNoticeRequest();
            if (!op.Restore) ApplyTrashRemovals(journal);
            if (!silent)
            {
                _trashItem = new(receipt.TrashId, receipt.PublicationId, op.WorkspaceId, op.SubjectId, op.Scope.Date,
                    receipt.DeletedRevision, SchoolNow, receipt.ExpiresAt, TrashContent);
                var target = context.Choices.FirstOrDefault(c => c.SubjectId == op.SubjectId && c.TargetId == op.WorkspaceId);
                if (target is not null) TrashSummary = Label(target, op.Scope.Date);
                if (IsSchoolCardEditing) ResetSchoolCardEditor();
            }
            UpdateBoard();
            RequestLiveBoardRefresh();
            if (op.Scope.Date != _boardDate) _ = RefreshTrashDateAsync(screen, journal, op.Scope.Date);
            if (pending is not null)
            {
                Report(TrashPage.Error, op.Restore ? "已查到恢复回执，正在刷新学校作业。" : "已查到删除回执，正在刷新学校作业。");
            }
            else Report(op.Restore ? TrashPage.Restored : TrashPage.Deleted,
                op.Restore ? "已恢复到原班组，其他作业保持不变。" : "明天 00:00 前可在「更多 → 作业回收站」恢复。");
        }
        catch (SchoolNoticeException error) when (error.IsBindingRevoked)
        {
            if (Current()) InvalidateNoticeScreen(screen);
        }
        catch (Exception error) when (IsNoticeReadError(error) || IsStorageError(error))
        {
            if (!Current()) return;
            if (error is SchoolNoticeException { IsBrowserScreenRetired: true })
                Report(journal.Pending is null ? TrashPage.Error : TrashPage.Pending,
                    BrowserOriginHint + (journal.Pending is null ? "" : "原操作编号已保留。"));
            else if (journal.Pending is not null)
                Report(TrashPage.Pending, "结果待核对。联网后请查询回执，无需再次提交。");
            else
            {
                Report(TrashPage.Error, error switch
                {
                    SchoolNoticeException { IsKvFailure: true, Status: HttpStatusCode.Conflict, Code: "HOMEWORK_ALREADY_RESTORED" } => "作业已经恢复，请查看原日期。",
                    SchoolNoticeException { IsKvFailure: true, Status: HttpStatusCode.Gone, Code: "HOMEWORK_TRASH_EXPIRED" } => "已过恢复期限。",
                    SchoolNoticeException { IsKvFailure: true, Status: HttpStatusCode.Conflict, Code: "DUPLICATE_ASSIGNMENT_SUSPECTED" } => "已有相同作业，未重复恢复。",
                    SchoolNoticeException { Status: HttpStatusCode.Forbidden } => "这条作业请由有权限的教师管理。",
                    SchoolNoticeException { Status: HttpStatusCode.Conflict or HttpStatusCode.NotFound } =>
                        "作业或班组已变化，请刷新后重新选择。",
                    SchoolNoticeException { Status: HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity or HttpStatusCode.PreconditionRequired }
                        or InvalidDataException => "无法核对版本，请刷新后重新选择。",
                    IOException or UnauthorizedAccessException => "本机未能保存操作编号，未提交。",
                    _ => "暂时无法核对学校作业，请联网后刷新。"
                });
                RequestLiveBoardRefresh();
            }
        }
        finally
        {
            if (_trashJob == job)
            {
                _trashJob = null;
                NotifyTrash();
                UpdateLiveEntry();
            }
        }
    }

    private async Task RefreshTrashDateAsync(SavedNoticeScreen screen, TrashJournal journal, DateOnly date)
    {
        int generation = _trashGeneration;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        try
        {
            var board = await _noticeClient.ReadAsync(new Uri(screen.Origin), screen.Session!, date, timeout.Token);
            if (generation == _trashGeneration && screen == _noticeScreen && _trashJournal == journal && date != _boardDate &&
                (_homeworkCache?.Find(date)?.ObservedAt is not { } previous || previous <= board.ObservedAt))
                RememberHomework(journal.Filter(board));
        }
        catch (Exception error) when (IsNoticeReadError(error)) { /* Next visit reads the school board again. */ }
    }
}
