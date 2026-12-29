using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int CheckEntryReceiptScope(string output, Func<AppBuilder, AppBuilder>? configure = null)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        var builder = AppBuilder.Configure(() => new App { Profile = output });
        if (configure is null) builder.UseBoardDesktop().SetupWithoutStarting();
        else configure(builder).SetupWithoutStarting();
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        string? error = null;
        MainWindow? window = null;

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await CheckEditCommunication();
                await CheckRequestConflicts();
                await CheckTrashCommunication();
                await CheckTrash();
                await CheckTrashRecovery();
                await CheckTrashMismatch();
                await CheckTrashScopeConflict();
                await CheckOfflineBoard(output, checks);
                await CheckRevokedLockedDraft();
                await CheckMidnightDraft();
                await CheckCrossDayRecovery();
                await CheckRenamedDestination();
                await CheckRemovedDestination();
                await CheckMultipleRemovedArchives();
                await CheckRejectedAfterRebinding();
                await CheckCapabilityLoss();
                await CheckLockedCapabilityCache();
                await CheckLateEntryResults();
                await CheckCapabilityDuringReceiptRead();
                await CheckPublishPreflightLoss();
                await CheckFeedScopeRevalidation();
                await CheckScopeChangeWithLockedDraft();
                await CheckPublishedBoardRefresh();
                await CheckEntryContextRevocation(false);
                await CheckEntryContextRevocation(true);
                await CheckNoHomeworkEditOptional();
                await CheckUnchangedEditWhitespace();
                await CheckDeniedPost();
            }
            catch (Exception failure) { error = failure.ToString(); }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(
                    new { status = error is null ? "PASSED" : "FAILED", checks, error },
                    new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        if (error is not null) Console.Error.WriteLine(error);
        return error is null ? 0 : 1;

        async Task CheckRevokedLockedDraft()
        {
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, profile) = await OpenScenario(http);
            var original = await PublishWithoutReply(board, model, feed);
            await EditChinese(board, model, "写入前绑定失效");
            var journal = Directory.EnumerateFiles(Path.Combine(profile, "school-homework"), "*.json")
                .Single(path => Path.GetFileNameWithoutExtension(path).Length == 64);
            using (File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                model.OptionalText = "尚未保存的选做";
                feed.BackgroundSessionRevoked = true;
                model.RefreshNoticesCommand.Execute(null);
                await WaitForNotice(() => !model.NoticeConnectionActive);
                Require(model.HasLiveDraftStorageError && model.EditorText == "" && model.OptionalText == "" &&
                        model.LiveSubjects.Count == 0 && model.LiveRecoveryRecord == "" && !model.ShowLiveRecovery &&
                        model.RecoveryItems.Count == 0 && !model.ShowBoardRecovery && !model.CanPublishLive,
                    "Revocation hides draft fields and receipt details even when the journal cannot be flushed", checks);
            }
            await Invoke(Named<Button>(board, "LiveRetryDraftWrite"));
            await WaitForNotice(() => !model.HasLiveDraftStorageError);
            Require(ReadWorkspace(profile, original.Scope).Drafts.Any(d => d.Optional == "尚未保存的选做") &&
                    feed.Attempts.Length == 1 && feed.ReceiptRequests.Length == 0 && !model.EntryOpen,
                "Retry persists the hidden draft only in the original workspace without sending it", checks);
            board.Close();
        }

        async Task CheckMidnightDraft()
        {
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            string profile = Path.Combine(output, "midnight-" + Guid.NewGuid().ToString("N"));
            new SchoolNoticeProfile(profile).Save(new(EntryReceiptFeed.Origin, "SYNTHETIC", "original",
                new("token-original", "original", "school", "原试验屏")));
            var clock = new DeadlineClock(new DateOnly(2028, 2, 29));
            var (board, model) = await Open(profile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http), schoolClock: clock);
            window = board;
            await WaitForNotice(() => model.LiveSubjects.Count == 2);
            await Invoke(Named<Button>(board, "OpenEntry"));
            await Invoke(SubjectButton(board, "数学"));
            var scope = model.EditableLiveSelection!.Value.Scope;
            clock.Elapsed = TimeSpan.FromDays(1);
            model.RefreshSchoolDate();
            await WaitForLayout();
            model.EditorText = "午夜后补上的最后一题";
            Require(model.EditableLiveSelection?.Scope == scope && model.BoardDateText.Contains("3 月 1 日") &&
                    model.RecoveryItems is [{ Scope: var active }] && active == scope,
                "A midnight roll keeps the open editor pinned to the original date", checks);
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            Require(model.RecoveryItems is [{ Scope: var recovered, RequestId: null }] && recovered == scope,
                "The final flush after midnight is visible from the new day", checks);
            feed.MathRemoved = true;
            await RefreshTargets(model, () => model.LiveSubjects.Count == 1);
            await Invoke(Named<Button>(board, "OpenBoardRecovery"));
            Require(model.EntryOpen && model.ShowLiveDraftReview && !model.CanEditLiveDraft && !model.CanPublishLive &&
                    model.EditorText == "午夜后补上的最后一题" && model.LiveDestinationReview.Contains("数学") &&
                    model.EditableLiveSelection is null && feed.Attempts.Length == 0,
                "Reopening an obsolete draft keeps its original label and never selects the surviving subject", checks);
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            board.Close();
            var previous = ReadWorkspace(profile, scope);
            previous.Queue(previous.DraftLabels.Single());
            (board, model) = await Open(profile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http), schoolClock: clock);
            window = board;
            await WaitForNotice(() => model.LiveSubjects.Count == 1 && model.ShowBoardRecovery);
            await Invoke(Named<Button>(board, "OpenBoardRecovery"));
            Require(model.LiveRecovery is { MayRetry: false, LiveOperation.State: SchoolEntryState.Unsent } &&
                    !model.RetryLiveCommand.CanExecute(model.LiveRecovery) && model.LiveRecoveryDetail.Contains("原去向已失效") &&
                    feed.Attempts.Length == 0,
                "An unsent number cannot be sent to a revoked group", checks);
            board.Close();
        }

        async Task CheckCrossDayRecovery()
        {
            using var feed = new EntryReceiptFeed { EditBaseline = EditFixtureBaseline.WithPreparation };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, profile) = await OpenScenario(http);
            await WaitForNotice(() => model.AllCards is [var card] && model.CanEditBoardCard(card));
            await Invoke(Named<Button>(board, "HomeworkEditAction"));
            await WaitForNotice(() => model.CanEditLiveDraft);
            model.EditorText = "未提交的原作业修改";
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            var original = await PublishWithoutReply(board, model, feed);
            await EditChinese(board, model, "语文课前准备");
            model.OptionalText = "背诵第二段";
            model.BringText = "摘抄本";
            model.BringDateValue = original.Scope.Date.AddDays(2).ToDateTime(TimeOnly.MinValue);
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            board.Close();

            var next = original.Scope.Date.AddDays(1);
            (board, model) = await Open(profile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http),
                schoolClock: new DeadlineClock(next));
            window = board;
            await WaitForNotice(() => model.LiveSubjects.Count == 2);
            Require(model.RecoveryItems.Count == 3 && model.RecoveryItems.Count(i => i.Edit is not null) == 1 &&
                    model.RecoveryItems[0].RequestId == original.RequestId && model.RecoveryItems.All(i => i.Scope == original.Scope) &&
                    model.BoardRecoveryLabel == "待处理 · 3" && !model.HasLiveRecovery,
                "A next-day restart lists the prior pending request once alongside both kinds of draft", checks);

            async Task Choose(BoardViewModel.RecoveryItem item, bool capture = false)
            {
                var dock = Named<Button>(board, "OpenBoardRecovery");
                await Invoke(dock);
                var flyout = (Flyout)FlyoutBase.GetAttachedFlyout(dock)!;
                var content = (Control)flyout.Content!;
                var row = content.GetVisualDescendants().OfType<Button>().Single(button =>
                    AutomationProperties.GetAutomationId(button) == item.AutomationId);
                if (capture)
                {
                    Require(flyout.IsOpen && !model.EntryOpen && feed.ReceiptRequests.Length == 0 &&
                            feed.Attempts.Length == 1 && feed.EditPatches == 0,
                        "Viewing the combined picker sends no lookup, retry or edit", checks);
                    await Snapshot(board, output, "07-cross-day-list.png");
                }
                await Invoke(row);
                await WaitForNotice(() => model.EntryOpen);
                Require(!flyout.IsOpen, "Opening a recovery dismisses the picker", checks);
            }

            await Choose(model.RecoveryItems[0], capture: true);
            Require(model.LiveRecovery?.LiveOperation?.RequestId == original.RequestId &&
                    model.LiveRecoveryRecord.Contains("服务端回包丢失的数学作业") &&
                    model.LiveRecoveryRecord.Contains(original.RequestId.ToString("N")) && feed.ReceiptRequests.Length == 0,
                "The original day and request are restored without automatic lookup", checks);
            await Invoke(Named<Button>(board, "LiveRecordDetails"));
            var details = (Flyout)Named<Button>(board, "LiveRecordDetails").Flyout!;
            var record = ((Control)details.Content!).GetVisualDescendants().OfType<SelectableTextBlock>().Single();
            Require(record.Text == model.LiveRecoveryRecord, "Record details expose the full original text and number", checks);
            details.Hide();
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            await Choose(model.RecoveryItems.Single(i => i.Choice?.SubjectId == "chinese"));
            Require(model.EditableLiveSelection?.Scope == original.Scope && model.EditorText == "语文课前准备" &&
                    model.OptionalText == "背诵第二段" && model.BringText == "摘抄本" && model.BringDateValue?.Date ==
                    original.Scope.Date.AddDays(2).ToDateTime(TimeOnly.MinValue), "The chosen draft resumes all fields on its own date", checks);
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            await WaitForNotice(() => model.LiveRecovery?.MayRetry == true);
            foreach (int height in new[] { 341, 340 })
            {
                model.Resize(840, 600, true, 556 - height);
                await WaitForLayout();
                var title = Named<TextBlock>(board, "LiveRecoveryTitle");
                Require(IsCompleteText([title], "待核实 · 数学 · 试验班") && model.EditorText == "语文课前准备" &&
                        model.LiveComposerCompact == (height == 340),
                    $"At {height} DIP the original subject and class remain visible beside the separate Chinese draft", checks);
            }
            await Invoke(Named<Button>(board, "LiveRetryOperation"));
            AssertRecoveryUI(board, model, Named<Button>(board, "LiveRetryOperation"), "重发 数学");
            await Snapshot(board, output, "08-compact-confirm.png");
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            model.Resize(840, 600, false, 0);
            await Choose(model.RecoveryItems.Single(i => i.Edit is not null));
            await WaitForNotice(() => model.IsSchoolCardEditing && !model.SchoolEditLoading);
            Require(model.EditorText == "未提交的原作业修改" && feed.Attempts.Length == 1 &&
                    feed.ReceiptRequests.SequenceEqual([original.RequestId]) && feed.EditPatches == 0,
                "Opening the modification uses its own editor and does not replay the armed submission", checks);
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            var stale = model.RecoveryItems[0];
            feed.TermId = "other-term";
            await RefreshTargets(model, () => model.RecoveryItems.Count == 0);
            model.OpenRecovery(stale);
            Require(!model.EntryOpen && !model.ShowBoardRecovery && feed.Attempts.Length == 1,
                "A term switch removes all old items and rejects a stale row", checks);
            board.Close();
        }

        async Task CheckRenamedDestination()
        {
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, profile) = await OpenScenario(http);
            var original = await PublishWithoutReply(board, model, feed);
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            Require(model.LiveRecovery?.MayRetry == true && model.LiveRecovery.LiveOperation?.RequestId == original.RequestId,
                "Ordinary 404 leaves the same pending number and offers a same-number retry for a valid destination", checks);
            feed.MathName = "数学课";
            feed.RoomName = "试验班（新名称）";
            feed.ReportedClassName = feed.RoomName;
            await RefreshTargets(model, () => model.LiveChoices.Any(row =>
                row.LiveChoice is { Subject: "数学课", Target: "试验班（新名称）" }));
            Require(model.LiveRecovery?.MayRetry == true && model.LiveRecovery.LiveOperation?.RequestId == original.RequestId,
                "A fresh renamed target still offers the original-number retry", checks);
            Require(model.ClassName == feed.ReportedClassName &&
                    SchoolEntryContextCache.Load(profile, EntryReceiptFeed.Origin,
                        new("token-original", "original", "school", "原试验屏"))?.ClassName == feed.ReportedClassName,
                "A class rename updates the linked board header and keeps the verified name for restart", checks);
            feed.LosePostResponse = false;
            await Invoke(Named<Button>(board, "LiveRetryOperation"));
            Require(feed.Attempts.Length == 1, "The retry asks for explicit confirmation before sending", checks);
            await RemoveMathRule(model, feed);
            Require(!model.RetryLiveCommand.CanExecute(model.LiveRecovery) &&
                    model.LiveRecoveryDetail.Contains("原去向已失效", StringComparison.Ordinal),
                "Removing the destination cancels the armed retry while retaining the original lookup", checks);
            feed.MathRemoved = false;
            await RefreshTargets(model, () => model.LiveSubjects.Any(subject => subject.Id == "math"));
            var restoredRetry = Named<Button>(board, "LiveRetryOperation");
            await Invoke(restoredRetry);
            Require(feed.Attempts.Length == 1 && model.LiveRecovery?.LiveOperation?.RequestId == original.RequestId,
                "Restoring authorization requires a fresh confirmation and does not replay the armed retry", checks);
            AssertRecoveryUI(board, model, restoredRetry, "重发 数学");
            await Snapshot(board, output, "02-retry-after-target-restored.png");
            await Invoke(restoredRetry);
            await WaitForNotice(() => model.RetryReview && !model.HasLiveJob);
            Require(feed.Attempts.Length == 1 && model.ComparisonHeading.Contains(feed.MathName),
                "Without a previous comparison, retry shows the original destination under its current name", checks);
            await Invoke(Named<Button>(board, "AppendLocal"));
            await WaitForNotice(() => !model.HasLiveJob);
            Require(feed.Attempts.Length == 2 && feed.Attempts[0] == feed.Attempts[1] &&
                    ReadWorkspace(profile, original.Scope).Results.Single() is
                        { RequestId: var id, State: SchoolEntryState.Saved } && id == original.RequestId,
                "Renaming the subject and class sends the same original number, IDs and body on retry", checks);
            board.Close();
        }

        async Task CheckRemovedDestination()
        {
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, profile) = await OpenScenario(http);
            var original = await PublishWithoutReply(board, model, feed);
            await RemoveMathRule(model, feed);
            await EditChinese(board, model, "核对旧作业时录入的语文草稿");
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            Require(model.LiveRecovery?.LiveOperation is { State: SchoolEntryState.Pending, RequestId: var pending } &&
                    pending == original.RequestId && model.CanEditLiveDraft && model.CanPublishLive,
                "Ordinary 404 preserves the pending number after its destination is removed while allowing other subjects to publish", checks);

            Require(model.LiveRecovery is { MayRetry: false } && !model.RetryLiveCommand.CanExecute(model.LiveRecovery) &&
                    Named<Button>(board, "LiveVerifyReceipt").IsEffectivelyEnabled &&
                    !board.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                        AutomationProperties.GetAutomationId(button) == "LiveRetryOperation"),
                "The original lookup remains available as a read-only archive while retry is hidden and disabled for an invalid destination", checks);
            AssertRecoveryUI(board, model, Named<Button>(board, "LiveVerifyReceipt"), "原去向已失效");
            await Snapshot(board, output, "01-missing-historical-receipt.png");
            model.RetryLiveCommand.Execute(model.LiveRecovery);
            model.RetryLiveCommand.Execute(model.LiveRecovery);
            await WaitForNotice(() => !model.HasLiveJob);
            Require(feed.Attempts.Length == 1 && ReadWorkspace(profile, original.Scope).Results.Single() is
                    { RequestId: var retained, State: SchoolEntryState.Pending } && retained == original.RequestId,
                "A removed destination cannot produce a POST, a new request number or a new publication", checks);

            // Publish the independent Chinese subject while the revoked Math destination stays archived as Pending (404).
            feed.LosePostResponse = false;
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => !model.HasLiveJob && !model.EntryOpen);
            var afterChinese = ReadWorkspace(profile, original.Scope);
            Guid chineseId = feed.Attempts.Length >= 2 ? feed.Attempts[1].RequestId : Guid.Empty;
            Require(feed.Attempts.Length == 2 && feed.Attempts[1].Subject == "chinese" &&
                    chineseId != original.RequestId &&
                    afterChinese.Results.Any(r => r.RequestId == original.RequestId && r.State == SchoolEntryState.Pending) &&
                    afterChinese.Results.Any(r => r.RequestId == chineseId && r.State == SchoolEntryState.Saved) &&
                    afterChinese.Drafts.Single().SubjectId == "math" && model.ShowEntryAction,
                "Other subjects publish with their own request ID while preserving the revoked destination archive and draft", checks);

            // Reopening via the receipt shortcut must not send anything.
            var recovery = Named<Button>(board, "OpenBoardRecovery");
            Require(model.BoardRecoveryLabel == "待核实 · 1" && model.EntryActionLabel == "录入作业" &&
                BoundsIn(recovery, board).Right <= BoundsIn(Named<Button>(board, "OpenEntry"), board).Left,
                "pending count and regular entry have separate targets", checks);
            await Invoke(recovery);
            Require(Named<Border>(board, "LiveRecovery").IsFocused && feed.Attempts.Length == 2,
                "the pending shortcut focuses the original result without resending", checks);
            Require(model.LiveRecovery?.LiveOperation is { RequestId: var stillPending, State: SchoolEntryState.Pending } &&
                    stillPending == original.RequestId,
                "Reopening still presents the revoked destination read-only archive", checks);

            feed.Receipt = EntryReceiptOutcome.WrongBinding;
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            Require(model.LiveRecovery?.LiveOperation is { RequestId: var mismatch, State: SchoolEntryState.Pending } &&
                    mismatch == original.RequestId,
                "A well-formed original-number reply with a different binding cannot settle the pending request", checks);

            feed.Receipt = EntryReceiptOutcome.Accepted;
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            await WaitForNotice(() => !model.HasLiveJob && !model.HasLiveRecovery);
            var settled = ReadWorkspace(profile, original.Scope);
            Require(settled.Results.Single(r => r.RequestId == original.RequestId) is
                        { RequestId: var accepted, State: SchoolEntryState.Saved, Recovered: true } && accepted == original.RequestId &&
                    settled.Results.Single(r => r.RequestId == chineseId).State == SchoolEntryState.Saved &&
                    settled.Drafts.Count == 0 && feed.Attempts.Length == 2 &&
                    feed.ReceiptRequests.SequenceEqual([original.RequestId, original.RequestId, original.RequestId]),
                "A matching historical success resolves the old number without a POST and preserves the published Chinese assignment", checks);
            board.Close();
        }

        async Task CheckMultipleRemovedArchives()
        {
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, profile) = await OpenScenario(http);
            var first = await PublishWithoutReply(board, model, feed);
            await EditChinese(board, model, "回包丢失的语文作业");
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => !model.HasLiveJob && model.HasMultipleLiveRecoveries);
            Guid secondId = feed.Attempts[1].RequestId;
            feed.MathRemoved = true;
            feed.ChineseRemoved = true;
            await RefreshTargets(model, () => model.LiveSubjects.Count == 0);
            Guid activeFirst = model.LiveRecovery?.LiveOperation?.RequestId ?? Guid.Empty;
            Guid activeOther = activeFirst == first.RequestId ? secondId : first.RequestId;
            Require(model.HasMultipleLiveRecoveries &&
                    (activeFirst == first.RequestId || activeFirst == secondId) &&
                    model.LiveRecovery is { MayRetry: false },
                "Two revoked pending operations expose a switcher while keeping read-only archives", checks);

            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            Require(model.LiveRecovery?.LiveOperation?.RequestId == activeFirst &&
                    model.LiveRecoveryDetail.Contains("原去向已失效", StringComparison.Ordinal),
                "A missing receipt on the first revoked archive leaves it inspectable", checks);

            await Invoke(Named<Button>(board, "LiveNextRecovery"));
            Require(model.LiveRecovery?.LiveOperation?.RequestId == activeOther &&
                    model.LiveRecovery is { MayRetry: false },
                "Switching archives exposes the second revoked pending destination for lookup", checks);

            feed.Receipt = EntryReceiptOutcome.Accepted;
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            await WaitForNotice(() => !model.HasLiveJob && !model.HasMultipleLiveRecoveries);
            var stored = ReadWorkspace(profile, first.Scope);
            Require(model.LiveRecovery?.LiveOperation?.RequestId == activeFirst &&
                    stored.Results.Single(r => r.RequestId == activeFirst) is { State: SchoolEntryState.Pending } &&
                    stored.Results.Single(r => r.RequestId == activeOther) is { State: SchoolEntryState.Saved, Recovered: true },
                "Settling the second revoked archive leaves only the first pending archive reachable", checks);
            board.Close();
        }

        async Task CheckRejectedAfterRebinding()
        {
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, profile) = await OpenScenario(http);
            var original = await PublishWithoutReply(board, model, feed);
            await Rebind(board, model, "other", "另一块屏");
            Require(!model.HasLiveRecovery && model.LiveChoices.All(row => !row.HasBody) &&
                    feed.ReceiptRequests.Length == 0 && feed.Attempts.Length == 1 &&
                    ReadWorkspace(profile, original.Scope).Results.Single().State == SchoolEntryState.Pending,
                "Rebinding the same class to another screen shows no old draft, receipt or automatic read", checks);

            await Rebind(board, model, "original", "原试验屏");
            Require(model.LiveRecovery?.LiveOperation is { State: SchoolEntryState.Pending, RequestId: var pending } &&
                    pending == original.RequestId,
                "Rebinding to the original screen restores its own pending number", checks);
            await RemoveMathRule(model, feed);
            await EditChinese(board, model, "原编号终态后可继续发布的语文");
            feed.Receipt = EntryReceiptOutcome.Rejected;
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            await WaitForNotice(() => !model.HasLiveJob && !model.HasLiveRecovery);
            var stored = ReadWorkspace(profile, original.Scope);
            Require(stored.Results.Single() is { RequestId: var rejected, State: SchoolEntryState.Rejected } &&
                    rejected == original.RequestId && stored.Drafts.Any(draft => draft.SubjectId == "math" &&
                        draft.Body == "服务端回包丢失的数学作业") && model.EntryOpen && model.CanPublishLive &&
                    model.EditorText == "原编号终态后可继续发布的语文",
                "A matching terminal rejection preserves the old draft and unlocks the same-day subject", checks);
            feed.LosePostResponse = false;
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => !model.HasLiveJob && !model.EntryOpen);
            Require(feed.Attempts.Length == 2 && feed.Attempts[1] is { Subject: "chinese", RequestId: var newId } &&
                    newId != original.RequestId && feed.ReceiptRequests.SequenceEqual([original.RequestId]),
                "After a terminal rejection only the separately authored Chinese draft gets a new number", checks);
            board.Close();
        }

        async Task CheckCapabilityLoss()
        {
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, profile) = await OpenScenario(http);
            var original = await PublishWithoutReply(board, model, feed);
            const string otherDraft = "保留确认失效前写下的语文草稿";
            await EditChinese(board, model, otherDraft);

            foreach (var unconfirmed in new[] { EntryCapabilityReply.Offline, EntryCapabilityReply.Malformed, EntryCapabilityReply.WrongBinding })
            {
                feed.Capability = unconfirmed;
                int before = feed.SessionReads;
                await RefreshTargets(model, () => feed.SessionReads > before);
                await WaitForLayout();
                Require(model.CanEditLiveDraft && model.LiveSubjects.Count == 2 && model.EditorText == otherDraft,
                    $"An unconfirmed capability reply ({unconfirmed}) keeps the last verified draft context", checks);
            }

            feed.Capability = EntryCapabilityReply.Disabled;
            await RefreshTargets(model, () => model.LiveSubjects.Count == 0 && !model.CanEditLiveDraft);
            Require(model.EntryOpen && model.EditorText == otherDraft && model.CanReadLiveBody && !model.CanPublishLive &&
                    model.LiveRecovery?.LiveOperation?.RequestId == original.RequestId && model.VerifyLiveCommand.CanExecute(model.LiveRecovery),
                "Explicit capability loss freezes the visible draft but keeps its body and the original lookup", checks);
            feed.Capability = EntryCapabilityReply.Enabled;
            await RefreshTargets(model, () => model.LiveSubjects.Count == 2);
            Require(model.CanEditLiveDraft && model.EditorText == otherDraft && !model.LiveDestinationNeedsConfirmation,
                "Restoring the same verified destination after capability loss makes its draft editable again", checks);
            feed.Capability = EntryCapabilityReply.Disabled;
            await RefreshTargets(model, () => model.LiveSubjects.Count == 0 && !model.CanEditLiveDraft);
            board.Close();

            feed.Capability = EntryCapabilityReply.Offline;
            (board, model) = await Open(profile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http));
            window = board;
            Require(model.LiveSubjects.Count == 0 && model.ShowBoardRecovery && !model.ShowNewEntryAction,
                "Offline restart offers only the original receipt entry and no withdrawn publishing choices", checks);
            await Invoke(Named<Button>(board, "OpenBoardRecovery"));
            Require(model.LiveRecovery?.LiveOperation?.RequestId == original.RequestId &&
                    !model.CanPublishLive && !model.RetryLiveCommand.CanExecute(model.LiveRecovery) &&
                    !model.LiveDestinationNeedsConfirmation && model.EditorText == "",
                "The restored original pending number remains lookup only without holding a revoked draft", checks);

            feed.Capability = EntryCapabilityReply.Disabled;
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            await WaitForNotice(() => !model.HasLiveJob);
            Require(feed.ReceiptRequests.SequenceEqual([original.RequestId]) && feed.Attempts.Length == 1 &&
                    model.LiveRecovery?.LiveOperation?.RequestId == original.RequestId &&
                    !model.RetryLiveCommand.CanExecute(model.LiveRecovery),
                "A missing original receipt never opens resending while the capability is disabled", checks);
            feed.Receipt = EntryReceiptOutcome.Rejected;
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            await WaitForNotice(() => !model.HasLiveJob && !model.HasLiveRecovery);
            var stored = ReadWorkspace(profile, original.Scope);
            Require(stored.Results.Single().State == SchoolEntryState.Rejected &&
                    stored.Drafts.Any(draft => draft.Body == otherDraft) && feed.Attempts.Length == 1,
                "A matching original rejection settles by GET while both drafts stay on disk", checks);

            feed.Capability = EntryCapabilityReply.Enabled;
            await RefreshTargets(model, () => model.LiveSubjects.Count == 2);
            if (!model.EntryOpen) await Invoke(Named<Button>(board, "OpenEntry"));
            await Invoke(SubjectButton(board, "语文"));
            Require(model.CanEditLiveDraft && model.EditorText == otherDraft && feed.Attempts.Length == 1,
                "The same binding can recover the original draft and normal entry when capability returns", checks);
            board.Close();
        }

        async Task CheckLockedCapabilityCache()
        {
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, profile) = await OpenScenario(http);
            var original = await PublishWithoutReply(board, model, feed);
            var saved = new SchoolNoticeProfile(profile).Load()!;
            SchoolEntryContext? Cached() => SchoolEntryContextCache.Load(profile, saved.Origin, saved.Session!);
            string targets = Directory.GetFiles(Path.Combine(profile, "school-homework"), "targets-*.json").Single();

            using (File.Open(targets, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                feed.Capability = EntryCapabilityReply.Disabled;
                await RefreshTargets(model, () => model.LiveSubjects.Count == 0);
                Require(Cached() is { SupportsPublication: false } && model.EntryActionLabel == "查原回执",
                    "A locked targets file does not prevent persisting the withdrawal beside it", checks);

                feed.Capability = EntryCapabilityReply.Enabled;
                feed.MathName = "重新授权的数学";
                await RefreshTargets(model, () => model.LiveChoices.Any(row => row.SubjectInfo.Name == feed.MathName));
                Require(Cached() is { SupportsPublication: false },
                    "A grant that cannot be persisted cannot remove the existing withdrawal marker", checks);

                board.Close();
                feed.Capability = EntryCapabilityReply.Offline;
                (board, model) = await Open(profile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http));
                window = board;
                Require(model.LiveSubjects.Count == 0 && model.ShowEntryAction && model.EntryActionLabel == "查原回执" &&
                        model.LiveRecovery?.LiveOperation?.RequestId == original.RequestId,
                    "Offline restart still restores only the original receipt after a locked withdrawal and grant", checks);
            }

            feed.Capability = EntryCapabilityReply.Enabled;
            await RefreshTargets(model, () => model.LiveChoices.Any(row => row.SubjectInfo.Name == feed.MathName));
            Require(Cached() is { SupportsPublication: true } restored &&
                    restored.Choices.Any(choice => choice.Subject == feed.MathName) &&
                    ReadWorkspace(profile, original.Scope).Drafts.Single().Body == "服务端回包丢失的数学作业" &&
                    ReadWorkspace(profile, original.Scope).Results.Single().RequestId == original.RequestId && feed.Attempts.Length == 1,
                "Unlocking the cache allows a verified grant to replace the old targets while preserving pending data", checks);
            board.Close();
        }

        async Task CheckLateEntryResults()
        {
            foreach (var route in new[] { "publish", "lookup", "retry", "duplicate", "edit" })
            {
                using var feed = new EntryReceiptFeed();
                if (route == "edit") feed.EditBaseline = EditFixtureBaseline.WithPreparation;
                using var http = new HttpClient(feed, disposeHandler: false);
                var (board, model, profile) = await OpenScenario(http);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                SchoolEntryScope scope;
                try
                {
                    if (route is "publish" or "edit")
                    {
                        await Invoke(Named<Button>(board, "OpenEntry"));
                        await Invoke(SubjectButton(board, "数学"));
                        Named<TextBox>(board, "LiveAssignmentEditor").Text = "延迟回包的作业";
                        scope = model.EditableLiveSelection!.Value.Scope;
                        feed.LosePostResponse = false;
                        feed.ReleasePost = release;
                        await Invoke(Named<Button>(board, "LivePublish"));
                        await WaitForNotice(() => feed.Attempts.Length == 1);
                    }
                    else
                    {
                        scope = (await PublishWithoutReply(board, model, feed)).Scope;
                        if (route == "lookup")
                        {
                            feed.Receipt = EntryReceiptOutcome.Accepted;
                            feed.ReleaseReceipt = release;
                            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
                            await WaitForNotice(() => feed.ReceiptRequests.Length == 1);
                        }
                        else
                        {
                            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
                            await WaitForNotice(() => model.LiveRecovery?.MayRetry == true);
                            await EditChinese(board, model, "语文新稿");
                            feed.LosePostResponse = false;
                            if (route == "duplicate")
                            {
                                feed.PostDenial = (HttpStatusCode.Conflict, "SCREEN_PUBLICATION_DUPLICATE_FINAL", true);
                                feed.AcceptOnDuplicate = release;
                            }
                            else feed.ReleasePost = release;
                            await Invoke(Named<Button>(board, "LiveRetryOperation"));
                            await Invoke(Named<Button>(board, "LiveRetryOperation"));
                            await WaitForNotice(() => model.RetryReview && !model.HasLiveJob);
                            await Invoke(Named<Button>(board, "AppendLocal"));
                            await WaitForNotice(() => feed.Attempts.Length == 2 &&
                                (route != "duplicate" || feed.ReceiptRequests.Length == 3));
                        }
                    }
                    if (route is "publish" or "lookup" or "edit")
                    {
                        await Invoke(Named<Button>(board, "LiveCloseEditor"));
                        await Invoke(Named<Button>(board, route == "edit" ? "HomeworkEditAction" : "OpenEntry"));
                        await WaitForNotice(() => model.EntryOpen && (route != "edit" || model.IsSchoolCardEditing && model.CanEditLiveDraft));
                        if (route == "edit") Named<TextBox>(board, "LiveAssignmentEditor").Text = "另一条已发布作业的新修改";
                        else Require(model.LiveSubjects.Single(s => s.IsSelected).Id == "math",
                            $"{route}: the new session reopened the same subject", checks);
                    }
                }
                finally { release.TrySetResult(); }

                await WaitForNotice(() => !model.HasLiveJob);
                await WaitForLayout();
                Require(ReadWorkspace(profile, scope).Results.Single() is { State: SchoolEntryState.Saved } saved &&
                        saved.RequestId == feed.Attempts[0].RequestId && saved.Recovered == (route is "lookup" or "duplicate") &&
                        model.EntryOpen && model.IsSchoolCardEditing == (route == "edit") && model.CanEditLiveDraft &&
                        model.EditorText == (route switch { "edit" => "另一条已发布作业的新修改",
                            "retry" or "duplicate" => "语文新稿", _ => "" }),
                    $"{route}: only the original number settles and the active editor remains usable", checks);
                await Invoke(Named<Button>(board, "LiveCloseEditor"));
                await Invoke(Named<Button>(board, "OpenEntry"));
                Require(model.EntryOpen && !model.IsEditingBoardCard, $"{route}: normal close restores quick entry", checks);
                board.Close();
            }
        }

        async Task CheckCapabilityDuringReceiptRead()
        {
            foreach (bool lookupFirst in new[] { false, true })
            {
                using var feed = new EntryReceiptFeed();
                using var http = new HttpClient(feed, disposeHandler: false);
                var (board, model, profile) = await OpenScenario(http);
                var original = await PublishWithoutReply(board, model, feed);
                var saved = new SchoolNoticeProfile(profile).Load()!;
                var releaseSession = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseReceipt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                feed.ReleaseSession = releaseSession;
                feed.ReleaseReceipt = releaseReceipt;
                feed.Capability = EntryCapabilityReply.Disabled;

                int before = feed.SessionReads;
                var verify = Named<Button>(board, "LiveVerifyReceipt");
                if (lookupFirst) await Invoke(verify);
                await RefreshTargets(model, () => feed.SessionReads > before);
                if (!lookupFirst) await Invoke(verify);
                await WaitForNotice(() => feed.ReceiptRequests.SequenceEqual([original.RequestId]));
                try
                {
                    releaseSession.SetResult();
                    await WaitForNotice(() => model.LiveSubjects.Count == 0);
                    Require(model.HasLiveJob && model.LiveRecovery?.LiveOperation?.RequestId == original.RequestId &&
                            SchoolEntryContextCache.Load(profile, saved.Origin, saved.Session!) is { SupportsPublication: false },
                        "The same-scope withdrawal persists while the original read-only receipt request is still in flight", checks);
                }
                finally { releaseReceipt.TrySetResult(); }

                await WaitForNotice(() => !model.HasLiveJob);
                Require(model.LiveRecovery?.LiveOperation?.RequestId == original.RequestId &&
                        !model.RetryLiveCommand.CanExecute(model.LiveRecovery) && feed.Attempts.Length == 1,
                    "A missing receipt after the simultaneous withdrawal never reopens retry or sends a POST", checks);
                board.Close();
            }
        }

        async Task CheckPublishPreflightLoss()
        {
            foreach (bool removeCapability in new[] { true, false })
            {
                using var feed = new EntryReceiptFeed();
                using var http = new HttpClient(feed, disposeHandler: false);
                var (board, model, profile) = await OpenScenario(http);
                await Invoke(Named<Button>(board, "OpenEntry"));
                await Invoke(SubjectButton(board, "数学"));
                const string draft = "学校更改课务前的原草稿";
                Named<TextBox>(board, "LiveAssignmentEditor").Text = draft;
                var scope = model.EditableLiveSelection!.Value.Scope;
                if (removeCapability) feed.Capability = EntryCapabilityReply.Disabled;
                else feed.MathRemoved = true;
                await Invoke(Named<Button>(board, "LivePublish"));
                await WaitForNotice(() => !model.HasLiveJob);
                Require(feed.Attempts.Length == 0 && !model.CanPublishLive && model.EditorText == draft,
                    "A publish preflight with no authority for the original target sends nothing and keeps the draft", checks);
                if (removeCapability)
                {
                    await Invoke(Named<Button>(board, "LiveCloseEditor"));
                    Require(!model.ShowEntryAction && !model.OpenEntryCommand.CanExecute(null),
                        "Closing a withdrawn editor without a pending operation leaves no quick-entry button", checks);
                }
                board.Close();

                feed.Capability = EntryCapabilityReply.Offline;
                (board, model) = await Open(profile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http));
                window = board;
                Require(model.LiveSubjects.All(subject => subject.Id != "math") && model.ShowEntryAction == !removeCapability &&
                        ReadWorkspace(profile, scope).Drafts.Single().Body == draft,
                    "The publish preflight persists the verified capability or target removal without deleting the draft", checks);
                board.Close();
            }
        }

        async Task CheckFeedScopeRevalidation()
        {
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, _) = await OpenScenario(http);
            feed.Capability = EntryCapabilityReply.Disabled;
            int previousSessionReads = feed.SessionReads;

            feed.FeedStatus = HttpStatusCode.ServiceUnavailable;
            await RefreshTargets(model, () => model.HasNoticeStatus);
            Require(feed.SessionReads == previousSessionReads && model.LiveSubjects.Count == 2,
                "An unavailable feed, even with a scope error code, neither rechecks nor invalidates publishing authority", checks);

            feed.FeedStatus = HttpStatusCode.NotFound;
            await RefreshTargets(model, () => model.LiveSubjects.Count == 0);
            Require(feed.SessionReads == previousSessionReads + 1 && model.HasNoticeStatus && !model.ShowEntryAction && feed.Attempts.Length == 0,
                "A definite course scope error rechecks the session even when no feed can be loaded", checks);

            feed.FeedStatus = HttpStatusCode.TooManyRequests;
            feed.Capability = EntryCapabilityReply.Enabled;
            int verifiedSessionReads = feed.SessionReads;
            await RefreshTargets(model, () => !model.RefreshNoticesCommand.CanExecute(null));
            await WaitForLayout();
            Require(feed.SessionReads == verifiedSessionReads && !model.RefreshNoticesCommand.CanExecute(null) &&
                    model.LiveSubjects.Count == 0,
                "A feed rate limit keeps the previous verified context and its own backoff", checks);
            Require(model.BoardSyncTitle == "学校暂时限制刷新" && !model.ShowBoardSyncRetry,
                "A rate-limited board reports throttling and does not offer a retry before the deadline", checks);
            int feedReads = feed.FeedReads;
            string boardDate = model.BoardDockDate;
            model.PreviousBoardDateCommand.Execute(null);
            await WaitForLayout();
            Require(model.BoardDockDate != boardDate && model.BoardSyncTitle == "学校暂时限制刷新" &&
                    model.NoticeStatus.Contains("将自动重试", StringComparison.Ordinal) &&
                    !model.RefreshNoticesCommand.CanExecute(null) && feed.FeedReads == feedReads,
                "Changing dates during a rate limit preserves the waiting state and sends no feed request", checks);
            model.TodayBoardDateCommand.Execute(null);
            await WaitForLayout();
            Require(model.BoardDockDate == boardDate && model.BoardSyncTitle == "学校暂时限制刷新" &&
                    feed.FeedReads == feedReads, "Returning to today does not bypass the server cooldown", checks);
            string previousDate = DateOnly.ParseExact(feed.LastFeedDate!, "yyyy-MM-dd", null).AddDays(-1)
                .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            model.PreviousBoardDateCommand.Execute(null);
            feed.FeedStatus = HttpStatusCode.OK;
            model.ResetNoticeNextRead();
            await WaitForNotice(() => feed.FeedReads > feedReads && model.NoticeStatus.Length == 0);
            Require(feed.FeedReads == feedReads + 1 && feed.LastFeedDate == previousDate &&
                    model.BoardDockDate != boardDate && !model.ShowBoardSyncStatus,
                "After the cooldown the timer reads exactly the selected date and clears the waiting state", checks);
            board.Close();
        }

        async Task CheckScopeChangeWithLockedDraft()
        {
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, profile) = await OpenScenario(http);
            var session = new SchoolScreenSession("token-original", "original", "school", "原试验屏");
            await Invoke(Named<Button>(board, "OpenEntry"));
            await Invoke(SubjectButton(board, "数学"));
            var editor = Named<TextBox>(board, "LiveAssignmentEditor");
            var scope = model.EditableLiveSelection!.Value.Scope;
            editor.Text = "原学期已写入本机的作业";
            Require(model.FlushDrafts(), "The original term has a saved journal before the local write fails", checks);
            string journal = Directory.EnumerateFiles(Path.Combine(profile, "school-homework"), "*.json")
                .Single(path => !Path.GetFileName(path).StartsWith("targets-", StringComparison.Ordinal));
            const string latestDraft = "学校切换学期时还没保存的数学作业";
            using (File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                editor.Text = latestDraft;
                feed.TermId = "new-term";
                await RefreshTargets(model, () => model.HasLiveDraftStorageError);
                Require(model.EntryOpen && model.EditorText == latestDraft &&
                    SchoolEntryContextCache.Load(profile, EntryReceiptFeed.Origin, session)?.TermId == scope.TermId,
                    "A locked draft keeps the original editor and cache until the new term can be applied", checks);
            }
            int previousReads = feed.SessionReads;
            model.RetryLiveDraftSaveCommand.Execute(null);
            await WaitForNotice(() => feed.SessionReads > previousReads && !model.EntryOpen &&
                SchoolEntryContextCache.Load(profile, EntryReceiptFeed.Origin, session)?.TermId == feed.TermId);
            Require(ReadWorkspace(profile, scope).Drafts.Single().Body == latestDraft && !model.HasLiveDraftStorageError &&
                    feed.Attempts.Length == 0,
                "Retry saves the original draft, then refreshes to the new term without sending homework", checks);
            board.Close();
        }

        async Task CheckDeniedPost()
        {
            foreach (var (status, code, canonical) in new[]
            {
                (HttpStatusCode.Unauthorized, "SCREEN_TOKEN_INVALID", true),
                (HttpStatusCode.Conflict, "SCREEN_BINDING_INACTIVE", true),
                (HttpStatusCode.Unauthorized, "SCREEN_TOKEN_INVALID", false),
                (HttpStatusCode.Forbidden, "SCREEN_TARGET_FORBIDDEN", false),
                (HttpStatusCode.BadRequest, "PUBLICATION_VALIDATION_FAILED", false),
                (HttpStatusCode.Forbidden, "SCREEN_TARGET_FORBIDDEN", true),
            })
            {
                using var feed = new EntryReceiptFeed { PostDenial = (status, code, canonical) };
                using var http = new HttpClient(feed, disposeHandler: false);
                var (board, model, profile) = await OpenScenario(http);
                await Invoke(Named<Button>(board, "OpenEntry"));
                await Invoke(SubjectButton(board, "数学"));
                const string draft = "班级授权校验期间的数学原稿";
                Named<TextBox>(board, "LiveAssignmentEditor").Text = draft;
                var scope = model.EditableLiveSelection!.Value.Scope;
                await Invoke(Named<Button>(board, "LivePublish"));
                await WaitForNotice(() => !model.HasLiveJob);
                var stored = ReadWorkspace(profile, scope);
                var result = stored.Results.Single();
                Require(result.RequestId == feed.Attempts.Single().RequestId && stored.Drafts.Single().Body == draft &&
                        result.State == (canonical ? SchoolEntryState.Rejected : SchoolEntryState.Pending) &&
                        model.HasLiveRecovery == !canonical && feed.ReceiptRequests.Length == 0,
                    $"A first {code} response settles only with a canonical denial and keeps its draft ({canonical})", checks);
                board.Close();
            }

            using var retryFeed = new EntryReceiptFeed();
            using var retryHttp = new HttpClient(retryFeed, disposeHandler: false);
            var (retryBoard, retryModel, retryProfile) = await OpenScenario(retryHttp);
            var original = await PublishWithoutReply(retryBoard, retryModel, retryFeed);
            retryFeed.Receipt = EntryReceiptOutcome.UnconfirmedMissing;
            await Invoke(Named<Button>(retryBoard, "LiveVerifyReceipt"));
            await WaitForNotice(() => !retryModel.HasLiveJob);
            Require(retryModel.LiveRecovery is { MayRetry: false },
                "A noncanonical 404 cannot authorize repeating a publication", checks);
            retryFeed.Receipt = EntryReceiptOutcome.Missing;
            await Invoke(Named<Button>(retryBoard, "LiveVerifyReceipt"));
            await WaitForNotice(() => !retryModel.HasLiveJob && retryModel.LiveRecovery is { MayRetry: true });
            retryFeed.PostDenial = (HttpStatusCode.Unauthorized, "SCREEN_TOKEN_INVALID", true);
            await Invoke(Named<Button>(retryBoard, "LiveRetryOperation"));
            await Invoke(Named<Button>(retryBoard, "LiveRetryOperation"));
            await WaitForNotice(() => retryModel.RetryReview && !retryModel.HasLiveJob);
            await Invoke(Named<Button>(retryBoard, "AppendLocal"));
            await WaitForNotice(() => !retryModel.HasLiveJob);
            var pending = ReadWorkspace(retryProfile, original.Scope).Results.Single();
            Require(pending.State == SchoolEntryState.Pending && pending.RequestId == original.RequestId &&
                    retryModel.LiveRecovery is { MayRetry: false } && !retryModel.RetryLiveCommand.CanExecute(retryModel.LiveRecovery) &&
                    retryFeed.Attempts.Select(post => post.RequestId).SequenceEqual([original.RequestId, original.RequestId]) &&
                    retryModel.LiveRecovery?.LiveOperation?.RequestId == original.RequestId && !retryModel.CanPublishLive,
                "A canonical binding denial on a retry cannot settle an earlier POST whose result was unknown", checks);
            retryFeed.Receipt = EntryReceiptOutcome.Revoked;
            await Invoke(Named<Button>(retryBoard, "LiveVerifyReceipt"));
            await WaitForNotice(() => !retryModel.HasLiveJob);
            Require(!retryModel.NoticeConnectionActive && new SchoolNoticeProfile(retryProfile).Load()?.Session is null &&
                    ReadWorkspace(retryProfile, original.Scope).Results.Single().State == SchoolEntryState.Pending,
                "Revocation during lookup disconnects the screen without settling the pending original", checks);
            retryBoard.Close();
        }

        async Task CheckPublishedBoardRefresh()
        {
            const string body = "保存成功后应立即显示的数学作业";
            using var feed = new EntryReceiptFeed { LosePostResponse = false, ShowPublishedAssignments = true };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, _) = await OpenScenario(http);
            await Invoke(Named<Button>(board, "OpenEntry"));
            await Invoke(SubjectButton(board, "数学"));
            Named<TextBox>(board, "LiveAssignmentEditor").Text = body;
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            feed.ReleaseNextFeed = release;
            int before = feed.FeedReads;
            await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
            model.RefreshNoticesCommand.Execute(null);
            await WaitForNotice(() => feed.FeedReads > before);
            try
            {
                await Invoke(Named<Button>(board, "LivePublish"));
                await WaitForNotice(() => !model.HasLiveJob && feed.Attempts.Length == 1);
                Require(feed.FeedReads >= before + 2,
                    "An accepted write starts a fresh board fetch while the older response is still held", checks);
                await WaitForNotice(() => model.AllCards.Any(card => card.Body == body));
            }
            finally { release.TrySetResult(); }
            await WaitForLayout();
            Require(model.AllCards.Single().Body == body && feed.Attempts.Length == 1,
                "The late pre-save board response cannot replace accepted homework or repeat the write", checks);
            board.Close();
        }

        async Task CheckEntryContextRevocation(bool onPublish)
        {
            using var feed = new EntryReceiptFeed();
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, profile) = await OpenScenario(http);
            await Invoke(Named<Button>(board, "OpenEntry"));
            await Invoke(SubjectButton(board, "数学"));
            const string draft = "凭据失效前尚未发送的草稿";
            Named<TextBox>(board, "LiveAssignmentEditor").Text = draft;
            var scope = model.EditableLiveSelection!.Value.Scope;
            feed.BackgroundSessionRevoked = true;
            if (onPublish) await Invoke(Named<Button>(board, "LivePublish"));
            else model.RefreshNoticesCommand.Execute(null);
            await WaitForNotice(() => !model.NoticeConnectionActive);
            Require(!model.NoticeConnectionActive && model.BoardSyncTitle == "学校绑定已失效" &&
                ReadWorkspace(profile, scope).Drafts.Single().Body == draft &&
                new SchoolNoticeProfile(profile).Load()?.Session is null && feed.Attempts.Length == 0,
                $"Context revocation clears the binding and retains the unsent draft (publish preflight={onPublish})", checks);
            board.Close();
        }

        async Task CheckNoHomeworkEditOptional()
        {
            const string optional = "第 8 题选做";
            using var feed = new EntryReceiptFeed { EditBaseline = EditFixtureBaseline.NoHomework };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, workspace) = await OpenSchoolEditScenario(http, feed);
            var field = Named<TextBox>(board, "LiveOptional");
            var save = Named<Button>(board, "LivePublish");
            Require(model.EditorText == "本日该科目无作业。" && model.LivePublishLabel == "保存修改",
                "The no-homework publication opens in the normal card editor", checks);
            field.Text = optional;
            await Invoke(save);
            await WaitForNotice(() => !model.SchoolEditLoading && model.HasSchoolEditStatus);
            const string instruction = "请先将“今日无作业”改为实际作业内容，再填写选做内容。";
            Require(model.SchoolEditStatus == instruction && Named<TextBlock>(board, "SchoolEditStatus").Text == instruction,
                "Saving an optional field on the no-homework marker explains the required body change", checks);
            Require(model.EntryOpen && model.CanEditLiveDraft && field.Text == optional && model.FlushDrafts() &&
                    new SchoolPublicationEditWorkspace(workspace.Profile, workspace.Scope).UnsentDrafts is
                        [{ Draft.Optional: optional, Draft.Body: "本日该科目无作业。" }] &&
                    feed.EditPatches == 0 && !model.HasPendingSchoolEdit,
                "No-homework validation retains the unsent draft and creates no PATCH or pending request", checks);
            board.Close();
        }

        static HttpResponseMessage Failure(HttpStatusCode status, string? code) => new(status)
        {
            Content = code is null ? new StringContent("<html>gateway</html>")
                : JsonContent.Create(new { success = false, code })
        };

        async Task CheckEditCommunication()
        {
            using var feed = new EntryReceiptFeed { EditBaseline = EditFixtureBaseline.WithPreparation };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, workspace) = await OpenSchoolEditScenario(http, feed);
            model.EditorText = "断网前修改";
            feed.CatalogDown = true;
            model.PublishLiveCommand.Execute(null);
            await WaitForNotice(() => !model.SchoolEditLoading);
            Require(feed.EditPatches == 0 && !model.HasPendingSchoolEdit && model.EditorText == "断网前修改",
                "A catalogue outage before PATCH leaves a local draft, no pending write", checks);
            feed.CatalogDown = false;
            model.ReloadSchoolEditVersionCommand.Execute(null);
            await WaitForNotice(() => !model.SchoolEditLoading && model.CanPublishLive);
            feed.EditResponse = () => Failure(HttpStatusCode.BadGateway, "PUBLICATION_VALIDATION_FAILED");
            model.PublishLiveCommand.Execute(null);
            await WaitForNotice(() => !model.SchoolEditLoading);
            string id = model.SchoolEditRequestNumber;
            Require(id.Length == 32 && feed.EditPatches == 1, "A 502 with a rejection code cannot settle a PATCH", checks);
            feed.CatalogDown = true;
            int reads = feed.CatalogReads;
            foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound,
                HttpStatusCode.Conflict, HttpStatusCode.Gone, HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable })
            {
                feed.LookupResponse = () => Failure(status, status == HttpStatusCode.NotFound ? null : "SCREEN_PUBLICATION_EDIT_RECEIPT_NOT_FOUND");
                model.VerifySchoolEditCommand.Execute(null);
                await WaitForNotice(() => !model.SchoolEditLoading);
                Require(model.SchoolEditRequestNumber == id && !model.CanRetrySchoolEdit && feed.EditPatches == 1 &&
                    feed.CatalogReads == reads, $"Unconfirmed edit lookup {(int)status} keeps the same id without authorizing retry", checks);
            }
            feed.LookupResponse = null;
            model.VerifySchoolEditCommand.Execute(null);
            await WaitForNotice(() => !model.SchoolEditLoading);
            Require(feed.EditLookups == 8 && feed.EditPatches == 1 && !model.HasPendingSchoolEdit && model.LiveSubjects.Count == 2 &&
                new SchoolPublicationEditWorkspace(workspace.Profile, workspace.Scope).Results.Single() is
                    { Recovered: true, State: SchoolPublicationEditState.Saved },
                "An edit receipt can be recovered with the catalogue down, without replacing live choices", checks);
            board.Close();
        }

        async Task CheckRequestConflicts()
        {
            foreach (bool moved in new[] { true, false })
            {
                using var feed = new EntryReceiptFeed { EditBaseline = EditFixtureBaseline.WithPreparation,
                    EditResponse = () => Failure(HttpStatusCode.Conflict, moved
                        ? "SCREEN_PUBLICATION_EDIT_SCOPE_CHANGED" : "SCREEN_PUBLICATION_EDIT_REQUEST_CONFLICT") };
                using var http = new HttpClient(feed, disposeHandler: false);
                var (board, model, workspace) = await OpenSchoolEditScenario(http, feed);
                model.EditorText = "需保留的草稿";
                int reads = feed.CurrentReads;
                model.PublishLiveCommand.Execute(null);
                await WaitForNotice(() => !model.SchoolEditLoading);
                if (moved)
                    Require(!model.ShowSchoolEditReview && !model.CanReloadSchoolEditVersion && feed.CurrentReads == reads &&
                        model.SchoolEditDraftUnavailable && model.SchoolEditStatus.Contains("重新选择"),
                        "A moved publication stops comparison and does not re-read the stale scope", checks);
                else
                {
                    Require(new SchoolPublicationEditWorkspace(workspace.Profile, workspace.Scope).Results.Single().RequestConflict,
                        "An edit number collision survives journal reload", checks);
                    feed.LookupResponse = () => Failure(HttpStatusCode.NotFound, "SCREEN_PUBLICATION_EDIT_RECEIPT_NOT_FOUND");
                    model.VerifySchoolEditCommand.Execute(null);
                    await WaitForNotice(() => !model.SchoolEditLoading);
                    Require(model.CanVerifySchoolEdit && !model.CanRetrySchoolEdit, "A conflicting number is never eligible for retry", checks);
                    feed.LookupResponse = null;
                    model.VerifySchoolEditCommand.Execute(null);
                    await WaitForNotice(() => !model.SchoolEditLoading);
                    Require(model.SchoolEditStatus.Contains("人工核对") && feed.EditLookups == 2,
                        "Even a matching destination cannot prove which body won the edit number", checks);
                }
                Require(!model.CanPublishLive && feed.EditPatches == 1 && model.EditorText == "需保留的草稿" &&
                    new SchoolPublicationEditWorkspace(workspace.Profile, workspace.Scope).UnsentDrafts.Single().Draft.Body == model.EditorText,
                    "The original draft remains available without another write", checks);
                board.Close();
            }
            using var creation = new EntryReceiptFeed { PostDenial = (HttpStatusCode.Conflict, "PUBLICATION_REQUEST_CONFLICT", true),
                Receipt = EntryReceiptOutcome.Accepted };
            using var client = new HttpClient(creation, disposeHandler: false);
            var (window, vm, profile) = await OpenScenario(client);
            var original = await PublishWithoutReply(window, vm, creation);
            await Invoke(Named<Button>(window, "LiveVerifyReceipt"));
            await WaitForNotice(() => !vm.HasLiveJob);
            Require(ReadWorkspace(profile, original.Scope).Results.Single() is { RequestConflict: true, State: SchoolEntryState.Rejected }
                && creation.Attempts.Length == 1 && creation.ReceiptRequests.Single() == original.RequestId &&
                vm.EditorText.Contains("数学作业"), "A colliding POST receipt cannot consume the local draft", checks);
            window.Close();
        }

        async Task CheckTrashCommunication()
        {
            foreach (string code in new[] { "BROWSER_SCREEN_RETIRED", "HOMEWORK_TRASH_REQUEST_CONFLICT", "HOMEWORK_TRASH_EXPIRED" })
            {
                bool conflict = code == "HOMEWORK_TRASH_REQUEST_CONFLICT";
                using var feed = new EntryReceiptFeed { TrashEnabled = true, EditBaseline = EditFixtureBaseline.WithPreparation,
                    TrashResponse = () => Failure(conflict ? HttpStatusCode.Conflict : HttpStatusCode.Gone, code) };
                using var http = new HttpClient(feed, disposeHandler: false);
                var (board, model, workspace) = await OpenSchoolEditScenario(http, feed);
                model.RequestDeleteCommand.Execute(null);
                model.TrashActionCommand.Execute(null);
                await WaitForNotice(() => !model.TrashBusy);
                var journal = new TrashJournal(workspace.Profile, workspace.Scope);
                if (code == "HOMEWORK_TRASH_EXPIRED")
                {
                    Require(journal.Pending is null && model.TrashMessage.Contains("已过恢复期限"), "Only a business expiry settles as expired", checks);
                    board.Close();
                    continue;
                }
                Require(journal.Pending is not null && journal.RequestConflict == conflict &&
                    model.TrashMessage.Contains(conflict ? "编号" : "网页大屏") && !model.TrashMessage.Contains("过恢复期限"),
                    $"{code} keeps the trash journal without reporting expiry", checks);
                feed.CatalogDown = true;
                int reads = feed.CatalogReads;
                feed.LookupResponse = () => Failure(HttpStatusCode.ServiceUnavailable, "HOMEWORK_TRASH_NOT_FOUND");
                model.TrashActionCommand.Execute(null);
                await WaitForNotice(() => !model.TrashBusy);
                Require(!model.TrashCanAcknowledge && model.TrashActionLabel == "查询回执",
                    "Incorrect status cannot enable manual trash resolution", checks);
                feed.LookupResponse = null;
                model.TrashActionCommand.Execute(null);
                await WaitForNotice(() => !model.TrashBusy);
                Require(feed.TrashLookups == 2 && feed.TrashPosts == 1 && feed.CatalogReads == reads &&
                    model.TrashCanAcknowledge == conflict &&
                    (new TrashJournal(workspace.Profile, workspace.Scope).Pending is not null) == conflict,
                    "Trash lookup skips the broken catalogue and preserves conflicts for human review", checks);
                board.Close();
            }
        }

        async Task CheckTrash()
        {
            using var feed = new EntryReceiptFeed { TrashEnabled = true, EditBaseline = EditFixtureBaseline.WithPreparation };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, workspace) = await OpenSchoolEditScenario(http, feed);
            await WaitForLayout();
            var delete = Named<Button>(board, "DeleteSchoolHomework");
            Require(delete.Bounds.Height >= 44 && !model.CanPublishLive && delete.IsEffectivelyEnabled,
                "Delete is a separate touch action on an unchanged school assignment", checks);
            foreach (bool left in new[] { true, false })
            {
                model.SetDockLeft(left);
                await SimulateInputPane(board, new Rect(0, 380, 840, 220));
                var area = BoundsIn(delete, board);
                Require(area.Left >= 0 && area.Right <= 840 && area.Bottom <= 381 && area.Top >= 0 && delete.IsEffectivelyVisible,
                    $"Delete stays above a docked keyboard on either side (left={left}, bounds={area})", checks);
                await SimulateInputPane(board, null);
            }
            await Snapshot(board, output, "trash-edit.png");
            await Invoke(delete);
            await WaitForLayout();
            Require(Named<Button>(board, "TrashCancel").IsFocused, "Cancel has default focus", checks);
            await Snapshot(board, output, "trash-confirm.png");
            Require(model.TrashContent.Contains("第 6 题") && model.TrashDanger && feed.TrashPosts == 0,
                "Delete confirmation identifies the selected school version before writing", checks);
            await Invoke(Named<Button>(board, "TrashCancel"));
            Require(!model.TrashOpen && model.IsSchoolCardEditing && feed.TrashPosts == 0,
                "Cancel returns to the same editor", checks);
            Named<TextBox>(board, "LiveBring").Text = "未提交的修改";
            await Invoke(delete);
            await Invoke(Named<Button>(board, "TrashAction"));
            await WaitForNotice(() => !model.TrashBusy);
            Require(model.TrashActionLabel == "撤销删除" && feed.TrashPosts == 1 && model.AllCards.Count == 0 &&
                new SchoolPublicationEditWorkspace(workspace.Profile, workspace.Scope).UnsentDrafts.Count == 1,
                "A stale board response cannot revive a deletion and the local draft survives: " + model.TrashMessage, checks);
            await Invoke(Named<Button>(board, "TrashAction"));
            await WaitForNotice(() => !model.TrashBusy);
            Require(model.TrashCompare && model.TrashCurrent.Contains("整理本周错题") && model.TrashContent.Contains("第 6 题") &&
                feed.TrashPosts == 2, "Undo stops for a versioned side-by-side review: " + model.TrashMessage, checks);
            await Invoke(Named<Button>(board, "TrashCancel"));
            await WaitForNotice(() => !model.TrashBusy);
            Require(model.TrashRows is [{ Item.TrashId: "recycle" }] && feed.TrashPosts == 2,
                "Cancel does not force a restore and expired entries are hidden", checks);
            await Invoke(Named<Button>(board, "PickTrashItem"));
            await Invoke(Named<Button>(board, "TrashAction"));
            await WaitForNotice(() => !model.TrashBusy && model.TrashCompare);
            await Invoke(Named<Button>(board, "TrashAction"));
            await WaitForNotice(() => !model.TrashBusy);
            Require(!feed.Restored && feed.TrashPosts == 4 && model.TrashCompare && model.TrashCurrent.Contains("再次修改") &&
                model.TrashMessage.Contains("再次变化"),
                "A changed peer requires another review and no automatic replay", checks);
            await Snapshot(board, output, "trash-compare.png");
            await Invoke(Named<Button>(board, "TrashAction"));
            await WaitForNotice(() => !model.TrashBusy);
            Require(feed.Restored && feed.TrashPosts == 5 && model.TrashTitle == "已恢复作业",
                "Only explicit review sends the new request with the current token", checks);
            await Invoke(Named<Button>(board, "TrashAction"));
            await WaitForNotice(() => !model.EntryOpen && model.AllCards.Count > 0);
            board.Close();
        }

        async Task CheckTrashRecovery()
        {
            using var feed = new EntryReceiptFeed { TrashEnabled = true, LoseTrashResponse = true,
                EditBaseline = EditFixtureBaseline.WithPreparation };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, workspace) = await OpenSchoolEditScenario(http, feed);
            await Invoke(Named<Button>(board, "DeleteSchoolHomework"));
            await Invoke(Named<Button>(board, "TrashAction"));
            await WaitForNotice(() => !model.TrashBusy);
            Require(model.TrashActionLabel == "查询回执" && new TrashJournal(workspace.Profile, workspace.Scope).Pending is not null,
                "Unknown write result is durable", checks);
            board.Close();
            var (again, next) = await Open(workspace.Profile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http));
            window = again;
            await WaitForNotice(() => feed.TrashLookups > 0 && !next.TrashBusy);
            Require(feed.TrashPosts == 1 && new TrashJournal(workspace.Profile, workspace.Scope).Pending is null &&
                !new TrashJournal(workspace.Profile, workspace.Scope with { ClassId = "other" }).IsRemoved("edit-fixture", workspace.Scope.Date, 1),
                "Restart looks up the receipt once without resending or crossing classes", checks);
            var more = Named<Button>(again, "DockTools");
            var menu = (Flyout)more.Flyout!;
            menu.ShowAt(more);
            await WaitForLayout();
            await Invoke(((Control)menu.Content!).GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetAutomationId(button) == "ToolsTrash"));
            await WaitForNotice(() => next.TrashListVisible && !next.TrashBusy);
            Require(next.TrashRows.Length == 1 && next.AllCards.Count == 0,
                "The classroom trash list and the filtered board agree after restart", checks);
            again.Close();
        }

        async Task CheckTrashScopeConflict()
        {
            using var feed = new EntryReceiptFeed { TrashEnabled = true, TwoAssignments = true,
                EditBaseline = EditFixtureBaseline.WithPreparation };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, _) = await OpenScenario(http);
            await WaitForNotice(() => model.AllCards.Count == 2 && model.AllCards.All(model.CanEditBoardCard));
            await Invoke(CardButtons(board).Single(button => button.CommandParameter is BoardCard { RecordId: "edit-second" }));
            await WaitForNotice(() => model.CanEditLiveDraft);
            Require(!model.ShowDeleteHomework, "A teacher assignment in a same-subject group has no screen delete action", checks);
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            await WaitForNotice(() => !model.EntryOpen && !board.IsQuickEntryAnimating);
            await Invoke(CardButtons(board).Single(button => button.CommandParameter is BoardCard { RecordId: "edit-fixture" }));
            await WaitForNotice(() => model.CanEditLiveDraft);
            await Invoke(Named<Button>(board, "DeleteSchoolHomework"));
            await Invoke(Named<Button>(board, "TrashAction"));
            await WaitForNotice(() => !model.TrashBusy);
            Require(model.TrashMessage.Contains("已变化") && feed.TrashPosts == 1 && model.AllCards.Count == 2 &&
                model.TrashMenuLabel == "作业回收站", "Revision conflict leaves both assignments intact and requires re-selection", checks);
            board.Close();
        }

        async Task CheckTrashMismatch()
        {
            using var feed = new EntryReceiptFeed { TrashEnabled = true, BadReceipt = true,
                EditBaseline = EditFixtureBaseline.WithPreparation };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, workspace) = await OpenSchoolEditScenario(http, feed);
            await Invoke(Named<Button>(board, "DeleteSchoolHomework"));
            await Invoke(Named<Button>(board, "TrashAction"));
            await WaitForNotice(() => !model.TrashBusy);
            Require(model.TrashActionLabel == "查询回执" && model.DeleteHomeworkLabel == "核对原操作" && model.AllCards.Count == 1,
                "A receipt for a different class cannot authorize a removal", checks);
            await Invoke(Named<Button>(board, "TrashAction"));
            await WaitForNotice(() => !model.TrashBusy);
            Require(model.TrashCanAcknowledge && model.TrashContent.Contains("第 6 题") && feed.TrashPosts == 1 &&
                new TrashJournal(workspace.Profile, workspace.Scope).Pending is not null,
                "Missing receipt shows current school data and never triggers a retry", checks);
            board.Close();
        }

        async Task CheckUnchangedEditWhitespace()
        {
            using var feed = new EntryReceiptFeed { EditBaseline = EditFixtureBaseline.WithPreparation };
            using var http = new HttpClient(feed, disposeHandler: false);
            var (board, model, _) = await OpenSchoolEditScenario(http, feed);
            var optional = Named<TextBox>(board, "LiveOptional");
            var bring = Named<TextBox>(board, "LiveBring");
            var save = Named<Button>(board, "LivePublish");
            Require(!model.ShowDeleteHomework && !model.ShowTrashMenu, "Legacy KV hides trash controls", checks);
            Require(optional.Text == "第 9 题" && bring.Text == "直尺" && !save.IsEffectivelyEnabled,
                "The original optional and bring values are loaded without enabling Save", checks);
            optional.Text = "  第 9 题  ";
            await AssertUnchanged("Outer optional whitespace");
            bring.Text = "  直尺  ";
            await AssertUnchanged("Outer bring whitespace alongside optional whitespace");
            optional.Text = "第 9 题";
            await AssertUnchanged("Outer bring whitespace alone");
            bring.Text = "直尺和铅笔";
            await WaitForNotice(() => save.IsEffectivelyEnabled);
            Require(model.CanPublishLive && model.CanDiscardSchoolEditDraft && feed.EditPatches == 0,
                "A real bring change still enables Save and creates an unsent draft", checks);
            board.Close();

            async Task AssertUnchanged(string label)
            {
                await WaitForLayout();
                Require(!model.CanPublishLive && !save.IsEffectivelyEnabled && !model.PublishLiveCommand.CanExecute(null) &&
                    !model.CanDiscardSchoolEditDraft && !model.HasSchoolEditEntries && feed.EditPatches == 0,
                    $"{label} neither enables Save nor creates a listed draft", checks);
            }
        }

        async Task<(MainWindow Window, BoardViewModel Model, (string Profile, SchoolEntryScope Scope) Workspace)>
            OpenSchoolEditScenario(HttpClient http, EntryReceiptFeed feed)
        {
            var (board, model, profile) = await OpenScenario(http);
            await WaitForNotice(() => model.AllCards is [var card] && model.CanEditBoardCard(card));
            var body = CardButtons(board).Single();
            Require(body.Command == model.OpenCardCommand && body.Command == Named<Button>(board, "HomeworkEditAction").Command,
                "The board body and pencil open the same school edit", checks);
            await Invoke(body);
            await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft);
            var date = DateOnly.ParseExact(feed.LastFeedDate!, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            return (board, model, (profile, new(EntryReceiptFeed.Origin, "school", "term", "original", "room", date)));
        }

        async Task<(MainWindow Window, BoardViewModel Model, string Profile)> OpenScenario(HttpClient http)
        {
            string profile = Path.Combine(output, "profile-" + Guid.NewGuid().ToString("N"));
            new SchoolNoticeProfile(profile).Save(new(EntryReceiptFeed.Origin, "SYNTHETIC", "original",
                new("token-original", "original", "school", "原试验屏")));
            var (board, model) = await Open(profile, 840, 600, BoardPresentation.Spread, new SchoolNoticeClient(http));
            window = board;
            await WaitForNotice(() => model.LiveSubjects.Count == 2 && model.RefreshNoticesCommand.CanExecute(null));
            return (board, model, profile);
        }

        async Task<(Guid RequestId, SchoolEntryScope Scope)> PublishWithoutReply(
            MainWindow board, BoardViewModel model, EntryReceiptFeed feed)
        {
            await Invoke(Named<Button>(board, "OpenEntry"));
            await Invoke(SubjectButton(board, "数学"));
            Named<TextBox>(board, "LiveAssignmentEditor").Text = "服务端回包丢失的数学作业";
            var scope = model.EditableLiveSelection!.Value.Scope;
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => !model.HasLiveJob && model.HasLiveRecovery);
            var pending = model.LiveRecovery!.LiveOperation!;
            Require(pending.State == SchoolEntryState.Pending && feed.Attempts.Single().RequestId == pending.RequestId,
                "A lost POST response records one stable pending number", checks);
            return (pending.RequestId, scope);
        }

        async Task RemoveMathRule(BoardViewModel model, EntryReceiptFeed feed)
        {
            feed.MathRemoved = true;
            await RefreshTargets(model, () => model.LiveSubjects.Count == 1 && model.LiveSubjects[0].Id == "chinese");
        }

        async Task RefreshTargets(BoardViewModel model, Func<bool> changed)
        {
            await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
            model.RefreshNoticesCommand.Execute(null);
            await WaitForNotice(changed);
        }

        async Task EditChinese(MainWindow board, BoardViewModel model, string draft)
        {
            await Invoke(SubjectButton(board, "语文"));
            if (!model.CanEditLiveDraft) await Invoke(Target(board, "行政班 · 试验班"));
            Named<TextBox>(board, "LiveAssignmentEditor").Text = draft;
            Require(model.CanEditLiveDraft && model.CanPublishLive && model.EditorText == draft,
                "An unrelated same-day draft remains editable and publishable while another destination's original number is pending", checks);
        }

        async Task Rebind(MainWindow board, BoardViewModel model, string login, string className)
        {
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            await OpenSchoolSettingsFromTools(board);
            Named<TextBox>(board, "NoticeLoginCode").Text = login;
            Named<TextBox>(board, "NoticePin").Text = "2468";
            await Invoke(Named<Button>(board, "ConnectNotices"));
            await WaitForNotice(() => model.ClassName == className && model.ShowEntryAction);
            await Invoke(Named<Button>(board, "CloseNotices"));
            await Invoke(Named<Button>(board, "OpenEntry"));
        }

        void AssertRecoveryUI(MainWindow board, BoardViewModel model, Button action, string text)
        {
            var detail = Named<TextBlock>(board, "LiveRecoveryDetail");
            Require(IsCompleteText([detail], model.LiveRecoveryDetail) &&
                    model.LiveRecoveryDetail.Contains(text, StringComparison.Ordinal) &&
                    action.IsEffectivelyEnabled && action.Bounds.Width >= 44 && action.Bounds.Height >= 44 &&
                    detail.TranslatePoint(new Point(0, detail.Bounds.Height), board) is { } bottom &&
                    bottom.Y <= board.ClientSize.Height,
                "At 840x600 the full recovery guidance and a 44-DIP action fit in the native window", checks);
        }

        static SchoolEntryWorkspace ReadWorkspace(string profile, SchoolEntryScope scope) => new(profile, scope);
    }

    private enum EntryReceiptOutcome { Missing, UnconfirmedMissing, Revoked, WrongBinding, Accepted, Rejected }
    private enum EntryCapabilityReply { Enabled, Disabled, Offline, Malformed, WrongBinding }
    private enum EditFixtureBaseline { NoHomework, WithPreparation }

    private sealed record EntryReceiptPost(Guid RequestId, string Binding, string Date, string Subject, string Target, string Body);

    private sealed class EntryReceiptFeed : HttpMessageHandler
    {
        internal bool TwoAssignments { get; init; }
        internal bool BadReceipt { get; init; }
        internal bool TrashEnabled { get; init; }
        internal bool LoseTrashResponse { get; init; }
        internal bool CatalogDown { get; set; }
        internal int CatalogReads { get; private set; }
        internal int CurrentReads { get; private set; }
        internal int EditLookups { get; private set; }
        internal Func<HttpResponseMessage>? EditResponse { get; set; }
        internal Func<HttpResponseMessage>? TrashResponse { get; init; }
        internal Func<HttpResponseMessage>? LookupResponse { get; set; }
        private string? _editId;
        internal bool Restored { get; private set; }
        internal int TrashLookups { get; private set; }
        internal int TrashPosts => _trashIds.Count;
        private readonly HashSet<string> _trashIds = [];
        private string? _deleteId;
        internal const string Origin = "https://127.0.0.1/";
        private readonly ConcurrentQueue<EntryReceiptPost> _attempts = new();
        private readonly ConcurrentQueue<Guid> _receiptRequests = new();
        private int _sessionReads;
        private int _feedReads;
        private int _editPatches;
        internal int EditPatches => Volatile.Read(ref _editPatches);
        internal EditFixtureBaseline? EditBaseline { get; set; }
        internal bool RemoteEdit { get; set; }
        internal int FeedReads => Volatile.Read(ref _feedReads);
        internal string? LastFeedDate { get; private set; }
        internal TaskCompletionSource? ReleaseNextFeed { get; set; }
        internal Func<string, object>? BoardResponse { get; set; }
        internal bool ShowPublishedAssignments { get; set; }
        internal TaskCompletionSource? AcceptOnDuplicate { get; set; }
        internal bool BackgroundSessionRevoked { get; set; }
        internal int SessionReads => Volatile.Read(ref _sessionReads);
        internal TaskCompletionSource? ReleaseSession { get; set; }
        internal TaskCompletionSource? ReleasePost { get; set; }
        internal TaskCompletionSource? ReleaseReceipt { get; set; }
        internal EntryCapabilityReply Capability { get; set; }
        internal HttpStatusCode FeedStatus { get; set; } = HttpStatusCode.OK;
        internal bool GatewayError { get; set; }
        internal string FeedErrorCode { get; set; } = "WORKSPACE_NOT_FOUND";
        internal List<NoticeDelivery[]> Deliveries { get; } = [];
        internal bool DropDelivery { get; set; }
        internal bool RevokeDelivery { get; set; }
        internal EntryReceiptPost[] Attempts => _attempts.ToArray();
        internal Guid[] ReceiptRequests => _receiptRequests.ToArray();
        internal string MathName { get; set; } = "数学";
        internal string RoomName { get; set; } = "试验班";
        internal string? ReportedClassName { get; set; }
        internal string TermId { get; set; } = "term";
        internal long CredentialVersion { get; set; } = 1;
        internal bool MathRemoved { get; set; }
        internal bool ChineseRemoved { get; set; }
        internal bool Offline { get; set; }
        internal bool LosePostResponse { get; set; } = true;
        internal (HttpStatusCode Status, string Code, bool Canonical)? PostDenial { get; set; }
        internal EntryReceiptOutcome Receipt { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Offline) throw new HttpRequestException("Simulated outage");
            const string screen = "/api/v2/classroom-screens/";
            var uri = request.RequestUri!;
            string path = uri.AbsolutePath;
            if (path == "/api/v2/catalog/subjects")
            {
                CatalogReads++;
                if (CatalogDown) throw new HttpRequestException("Synthetic catalogue outage");
            }
            if (_editId is not null && path == screen + "publication-edit-requests/" + _editId && request.Method == HttpMethod.Get)
            {
                EditLookups++;
                return LookupResponse?.Invoke() ?? Success(new SchoolPublicationEditReceipt(_editId, "edit-fixture",
                    "edit-fixture", 1, 2, "original", "school", "term", "room", LastFeedDate!, "math", "room"));
            }
            string binding = request.Headers.TryGetValues("X-Classworks-Screen-Token", out var headers)
                ? headers.Single()["token-".Length..] : "original";

            if (path == screen + "notification-deliveries/banjian")
            {
                if (request.Method != HttpMethod.Post || binding != "original") throw new InvalidOperationException("Unexpected delivery identity");
                using var body = await request.Content!.ReadFromJsonAsync<JsonDocument>(cancellationToken);
                var items = body!.RootElement.GetProperty("items");
                if (items.EnumerateArray().Any(item => item.TryGetProperty("acknowledged", out _)))
                    throw new InvalidOperationException("Unexpected manual confirmation");
                var batch = items.Deserialize<NoticeDelivery[]>(JsonSerializerOptions.Web)!;
                Deliveries.Add(batch);
                if (DropDelivery) throw new HttpRequestException("Lost receipt");
                if (RevokeDelivery)
                    return new(HttpStatusCode.Unauthorized) { Content = JsonContent.Create(new { success = false, code = "SCREEN_TOKEN_INVALID" }) };
                return Success(new { items = batch });
            }

            if (TrashEnabled && path.Contains("/trash", StringComparison.Ordinal))
            {
                var now = DateTimeOffset.UtcNow;
                var expiresAt = now.AddHours(1);
                var boardDate = LastFeedDate!;
                HttpResponseMessage Receipt(string? clientRequestId, bool restore = false) => Success(new
                {
                    action = restore ? "RESTORE" : "TRASH", clientRequestId, trashId = "recycle", publicationId = "edit-fixture",
                    workspaceId = BadReceipt ? "other" : "room", subjectId = "math", boardDate, deletedRevision = 2, acceptedRevision = restore ? 3 : 2, expiresAt
                });
                if (request.Method == HttpMethod.Get && path == screen + "publications/trash-requests/" + _deleteId)
                {
                    TrashLookups++;
                    if (LookupResponse is not null) return LookupResponse();
                    if (BadReceipt) return new(HttpStatusCode.NotFound) { Content = JsonContent.Create(new
                        { success = false, code = "HOMEWORK_TRASH_NOT_FOUND" }) };
                    return Receipt(_deleteId);
                }
                if (request.Method == HttpMethod.Get && path == screen + "publications/trash" && uri.Query == "?workspaceId=room")
                    return Success(new[]
                    {
                        new { trashId = "expired", publicationId = "old", workspaceId = "room", subjectId = "math",
                            boardDate, deletedRevision = 2, deletedAt = now.AddDays(-1), expiresAt = now.AddSeconds(-1), content = "已过期" },
                        new { trashId = "recycle", publicationId = "edit-fixture", workspaceId = "room", subjectId = "math",
                            boardDate, deletedRevision = 2, deletedAt = now, expiresAt, content = "写出第 6 题的过程。" }
                    });
                using var json = await request.Content!.ReadFromJsonAsync<JsonDocument>(cancellationToken);
                var input = json!.RootElement;
                var id = input.GetProperty("clientRequestId").GetString()!;
                if (!Guid.TryParseExact(id, "N", out _) || !_trashIds.Add(id) || request.Method != HttpMethod.Post ||
                    input.GetProperty("workspaceId").GetString() != "room") throw new InvalidOperationException("Wrong trash request");
                var revision = request.Headers.IfMatch.Single().Tag.Trim('"');
                if (path == screen + "publications/edit-fixture/trash" && revision == "1" &&
                    input.GetProperty("boardDate").GetString() == boardDate && input.GetProperty("subjectId").GetString() == "math")
                {
                    if (TwoAssignments) return new(HttpStatusCode.Conflict) { Content = JsonContent.Create(new
                        { success = false, code = "PUBLICATION_REVISION_CONFLICT" }) };
                    _deleteId = id;
                    if (TrashResponse is not null) return TrashResponse();
                    if (LoseTrashResponse) throw new HttpRequestException("Lost response");
                    return Receipt(id);
                }
                if (path != screen + "publications/trash/recycle/restore" || revision != "2")
                    throw new InvalidOperationException("Wrong restore version");
                if (!input.TryGetProperty("reviewToken", out var token) || TrashPosts == 4)
                    return new(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { success = false, code = "HOMEWORK_TRASH_CONFLICT",
                        details = new { reviewToken = "review-" + TrashPosts, current = new[] { new { id = "edit-second", revision = TrashPosts == 4 ? 2 : 1 } } } }) };
                if (token.GetString() != "review-" + (TrashPosts - 1)) throw new InvalidOperationException("Stale token");
                Restored = true;
                return Receipt(id, true);
            }

            if (path == screen + "login")
            {
                using var body = await request.Content!.ReadFromJsonAsync<JsonDocument>(cancellationToken);
                binding = body!.RootElement.GetProperty("loginCode").GetString()!;
                string name = binding switch
                {
                    "original" => "原试验屏",
                    "other" => "另一块屏",
                    _ => throw new InvalidOperationException("Unexpected fixture login")
                };
                return Success(new { token = "token-" + binding, binding = new { id = binding, schoolId = "school",
                    administrativeClass = new { name } } });
            }

            if (path == screen + "publications" && request.Method == HttpMethod.Post)
            {
                using var body = await request.Content!.ReadFromJsonAsync<JsonDocument>(cancellationToken);
                JsonElement post = body!.RootElement;
                var id = Guid.ParseExact(post.GetProperty("clientRequestId").GetString()!, "N");
                _attempts.Enqueue(new(id, binding, post.GetProperty("boardDate").GetString()!,
                    post.GetProperty("subjectId").GetString()!, post.GetProperty("targetWorkspaceIds")[0].GetString()!,
                    post.GetProperty("content").GetString()!));
                if (ReleasePost is { } heldPost)
                    await heldPost.Task.WaitAsync(cancellationToken);
                if (AcceptOnDuplicate is { } duplicate)
                {
                    Receipt = EntryReceiptOutcome.Accepted;
                    ReleaseReceipt = duplicate;
                }
                if (PostDenial is { } denial)
                    return new(denial.Status) { Content = denial.Canonical
                        ? JsonContent.Create(new { success = false, code = denial.Code })
                        : JsonContent.Create(new { code = denial.Code }) };
                if (LosePostResponse) throw new HttpRequestException("The synthetic POST response was lost.");
                return Success(new { id = id.ToString("N"), creationRequestId = id.ToString("N"), creationScreenBindingId = binding });
            }

            if ((path == screen + "publications/edit-fixture" || path == screen + "publications/edit-second") &&
                EditBaseline is { } edit)
            {
                if (request.Method == HttpMethod.Get)
                {
                    CurrentReads++;
                    return Success(EditPublication(edit, LastFeedDate!, path.Split('/')[^1]));
                }
                if (request.Method == HttpMethod.Patch)
                {
                    Interlocked.Increment(ref _editPatches);
                    using var patch = await request.Content!.ReadFromJsonAsync<JsonDocument>(cancellationToken);
                    _editId = patch!.RootElement.GetProperty("clientRequestId").GetString();
                    if (EditResponse is not null) return EditResponse();
                    return new(HttpStatusCode.BadRequest)
                        { Content = JsonContent.Create(new { success = false, code = "PUBLICATION_VALIDATION_FAILED" }) };
                }
            }

            if (path.StartsWith(screen + "publication-requests/", StringComparison.Ordinal))
            {
                var id = Guid.ParseExact(path[(screen + "publication-requests/").Length..], "N");
                _receiptRequests.Enqueue(id);
                if (ReleaseReceipt is { } heldReceipt)
                    await heldReceipt.Task.WaitAsync(cancellationToken);
                var original = Attempts.Distinct().SingleOrDefault(post => post.RequestId == id && post.Binding == binding);
                if (Receipt == EntryReceiptOutcome.Revoked)
                    return new(HttpStatusCode.Unauthorized) { Content = JsonContent.Create(new { success = false, code = "SCREEN_TOKEN_INVALID" }) };
                if (Receipt == EntryReceiptOutcome.UnconfirmedMissing)
                    return new(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { code = "SCREEN_PUBLICATION_RECEIPT_NOT_FOUND" }) };
                if (original is null || Receipt == EntryReceiptOutcome.Missing)
                    return new(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { success = false,
                        code = "SCREEN_PUBLICATION_RECEIPT_NOT_FOUND" }) };
                bool rejected = Receipt == EntryReceiptOutcome.Rejected;
                return Success(new SchoolEntryReceipt(id.ToString("N"), rejected ? null : id.ToString("N"),
                    Receipt == EntryReceiptOutcome.WrongBinding ? "other" : binding, "school", "term", "room",
                    original.Date, original.Subject, original.Target, rejected ? 0 : 1)
                    { RejectionCode = rejected ? "DUPLICATE_ASSIGNMENT_SUSPECTED" : null });
            }

            if (path == screen + "feed") Interlocked.Increment(ref _feedReads);
            if (path == screen + "feed" && FeedStatus != HttpStatusCode.OK)
                return new(FeedStatus)
                {
                    Content = GatewayError ? new StringContent("<html>gateway</html>", System.Text.Encoding.UTF8, "text/html")
                        : JsonContent.Create(new { success = false, code = FeedErrorCode })
                };

            if (path == screen + "session")
            {
                Interlocked.Increment(ref _sessionReads);
                if (ReleaseSession is { } heldSession)
                    await heldSession.Task.WaitAsync(cancellationToken);
                if (BackgroundSessionRevoked)
                    return new(HttpStatusCode.Unauthorized) { Content = JsonContent.Create(new { success = false, code = "SCREEN_TOKEN_INVALID" }) };
                if (Capability == EntryCapabilityReply.Offline) throw new HttpRequestException("Synthetic session interruption.");
            }

            if (path == screen + "feed")
            {
                string? date = System.Web.HttpUtility.ParseQueryString(uri.Query)["boardDate"];
                LastFeedDate = date;
                if (BoardResponse is { } respond)
                {
                    if (System.Web.HttpUtility.ParseQueryString(uri.Query)["includePreparations"] != "true")
                        throw new InvalidOperationException("The school board did not request preparations.");
                    return Success(respond(date!));
                }
                object[] items = ShowPublishedAssignments
                    ? Attempts.Where(post => post.Date == date).DistinctBy(post => post.RequestId).Select(post => (object)new
                    {
                        id = post.RequestId.ToString("N"), status = "PUBLISHED", type = "ASSIGNMENT", boardDate = date,
                        title = "作业", content = post.Body, subject = new { id = post.Subject, name = MathName },
                        publishAt = DateTimeOffset.UtcNow.AddMinutes(-1),
                        targets = new[] { new { workspaceId = "room", workspace = new { type = "ADMIN_CLASS" } } },
                    }).ToArray() : EditBaseline is { } editFeed
                        ? TwoAssignments ? [EditPublication(editFeed, date!), EditPublication(editFeed, date!, "edit-second")]
                            : [EditPublication(editFeed, date!)]
                        : [];
                if (ReleaseNextFeed is { } release)
                {
                    ReleaseNextFeed = null;
                    await release.Task;
                }

                return Success(new
                {
                    boardDate = date, generatedAt = DateTimeOffset.UtcNow, workspaceIds = new[] { "room" },
                    nextAfterId = (string?)null, items
                });
            }

            object data = path switch
            {
                screen + "session" => new
                {
                    publicationReceiptLookup = Capability == EntryCapabilityReply.Malformed ? (object)"false" :
                        Capability == EntryCapabilityReply.Enabled,
                    publicationTerminalRejection = true,
                    publicationEditReceiptLookup = EditBaseline is not null,
                    publicationTrash = TrashEnabled,
                    binding = new { schoolId = "school", id = Capability == EntryCapabilityReply.WrongBinding ? "foreign" : binding, administrativeClassId = "room",
                        administrativeClass = new { termId = TermId, name = ReportedClassName }, credentialVersion = CredentialVersion },
                    workspaces = new[] { new { termId = TermId, id = "room", name = RoomName, type = "ADMIN_CLASS",
                        subjectRules = new[] { "math", "chinese" }
                            .Where(subjectId => (subjectId != "math" || !MathRemoved) && (subjectId != "chinese" || !ChineseRemoved))
                            .Select(subjectId =>
                            new { deliveryMode = "ADMIN_CLASS", subjectId }) } }
                },
                "/api/v2/catalog/subjects" => new[] { new { id = "math", name = MathName }, new { id = "chinese", name = "语文" } },

                _ => throw new InvalidOperationException($"Unexpected request in the original receipt fixture: {path}")
            };
            return Success(data);
        }

        internal object EditPublication(EditFixtureBaseline baseline, string date, string id = "edit-fixture") => new
        {
            id, revision = Restored && id == "edit-fixture" ? 3 : RemoteEdit || id == "edit-second" && TrashPosts == 4 ? 2 : 1,
            latestActorType = TwoAssignments && id == "edit-second" ? "ACCOUNT" : "CLASSROOM_SCREEN",
            boardDate = date, type = "ASSIGNMENT", status = "PUBLISHED",
            subjectId = "math", subject = new { id = "math", name = MathName },
            title = baseline == EditFixtureBaseline.NoHomework ? "今日无作业" : "课堂练习",
            content = RemoteEdit ? "学校改为第八题" : id == "edit-second" ? TrashPosts == 4 ? "再次修改" : "整理本周错题。" : baseline == EditFixtureBaseline.NoHomework ? "本日该科目无作业。" : "写出第 6 题的过程。",
            contentJson = baseline == EditFixtureBaseline.NoHomework
                ? (object)new { kind = "NO_HOMEWORK", version = 1 }
                : new { optionalContent = "第 9 题", preparation = new { text = "直尺", date } },
            publishAt = DateTimeOffset.UtcNow.AddMinutes(-1), updatedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            targets = new[] { new { workspaceId = "room", workspace = new { type = "ADMIN_CLASS" } } },
        };

        private static HttpResponseMessage Success(object data) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(new { success = true, data }) };
    }
}
