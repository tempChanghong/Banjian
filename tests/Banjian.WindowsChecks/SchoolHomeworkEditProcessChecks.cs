using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private sealed record HomeworkEditFixture(string Origin, string Cert, string SchoolCode, string LoginCode,
        string Pin, string Control, string CourseId, string RoomId, string Today, HomeworkEditSeed Edit);
    private sealed record HomeworkEditSeed(string PublicationId, string ConflictPublicationId, string OtherCourseId,
        string Title, string Original, string Updated, int BaseRevision, string TeacherBody,
        string TeacherOptional, string TeacherBring, string TeacherBringDate, string OtherPublicationId,
        string OtherOriginal, string OtherUpdated, string DraftPublicationId, string DraftOriginal, string DraftBody,
        string DraftOptional, string DraftBring, string DraftBringDate);
    private sealed record HomeworkEditProcessState(string RequestId, string ResultId, string OriginalDate,
        string OtherRequestId, string OtherDate, string DraftDate, int SeedPid, int Writes, int Reads);
    private sealed record EditAttempt(string PublicationId, string? RequestId, string[] TargetIds, int BaseRevision);
    private sealed record EditReceipt(string ClientRequestId, string OriginalPublicationId, string PublicationId,
        int BaseRevision, int AcceptedRevision, string TargetWorkspaceId);
    private sealed record EditTarget(string WorkspaceId);
    private sealed record EditVersionCount(int Revisions);
    private sealed record EditPublication(string Id, string Content, int Revision, string Status, JsonElement ContentJson, EditTarget[] Targets,
        [property: System.Text.Json.Serialization.JsonPropertyName("_count")] EditVersionCount Versions);
    private sealed record HomeworkEditStats(EditAttempt[] Attempts, string[] Lookups, EditReceipt[] Receipts, EditPublication[] Publications);
    private sealed record HomeworkEditControlResult(HomeworkEditStats Edit, int EntryPosts, string? Backend,
        int LegacySessions, int LegacyFeeds, int CurrentSessions, int LegacySessionsWithoutEditCapability,
        int CurrentSessionsWithEditCapability);
    private sealed class HomeworkEditClock(DateOnly today) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(today.ToDateTime(new TimeOnly(4, 0)), TimeSpan.Zero);
    }

    [SupportedOSPlatform("windows")]
    private static int CheckSchoolHomeworkEditProcess(string output, string fixturePath, string phase)
    {
        if (!CloakWindows) throw new InvalidOperationException("Run the edit fixture with the native window cloaked.");
        output = Path.GetFullPath(output);
        fixturePath = Path.GetFullPath(fixturePath);
        Directory.CreateDirectory(output);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var fixture = JsonSerializer.Deserialize<HomeworkEditFixture>(File.ReadAllText(fixturePath), json)!;
        var origin = new Uri(fixture.Origin);
        if (!origin.IsLoopback || origin.Scheme != Uri.UriSchemeHttps || fixture.Edit is null)
            throw new InvalidOperationException("Use the isolated loopback HTTPS homework edit fixture.");
        var schoolClock = new HomeworkEditClock(DateOnly.ParseExact(fixture.Today, "yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(
            Path.GetFullPath(fixture.Cert, Path.GetDirectoryName(fixturePath)!)));
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = (request, peer, _, _) =>
                request.RequestUri?.GetLeftPart(UriPartial.Authority) == origin.GetLeftPart(UriPartial.Authority) &&
                peer is not null && peer.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span)
        };
        using var http = new HttpClient(handler) { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(10) };
        string profile = Path.Combine(output, "edit-profile");
        string seedPath = Path.Combine(output, "edit-seed-state.json");
        bool fresh = phase is "seed" or "rollback" or "trash";
        if (fresh && (File.Exists(seedPath) || Directory.Exists(profile)))
            throw new InvalidOperationException("Choose a new fixture output directory.");

        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        MainWindow? window = null;
        string? error = null;
        object? outcome = null;
        AppBuilder.Configure(() => new App { Profile = profile }).UseBoardDesktop().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                (window, var model) = await Open(profile, phase is "seed" or "trash" ? 1280 : 840, phase is "seed" or "trash" ? 720 : 600,
                    BoardPresentation.Spread, new SchoolNoticeClient(http), schoolClock: schoolClock);
                nint handle = window.TryGetPlatformHandle()?.Handle ?? 0;
                outcome = phase switch
                {
                    "seed" => await Seed(window, model),
                    "trash" => await CheckTrash(window, model),
                    "rollback" => await Rollback(window, model),
                    _ => await Recover(window, model)
                };
                Require(IsCloaked(window, handle), "The actual Windows window remained cloaked", checks);
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, $"edit-{phase}-result.json"),
                    JsonSerializer.Serialize(new { status = error is null ? "PASSED" : "FAILED", processId = Environment.ProcessId, os = Environment.OSVersion.VersionString,
                        checks, outcome, error }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task<object> CheckTrash(MainWindow board, BoardViewModel model)
        {
            await Connect(board, model);
            var session = new SchoolNoticeProfile(profile).Load()!.Session!;
            var client = new SchoolNoticeClient(http);
            var context = await client.ReadEntryContextAsync(origin, session, default);
            var choice = context.Choices.First(x => x.Subject == "数学");
            var day = DateOnly.ParseExact(fixture.Today, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var scope = context.Scope(origin, day);
            Require(context.SupportsPublicationTrash, "Real screen session opted in to trash", checks);
            Task<TrashItem[]> ReadList() => context.SupportsTrashPages
                ? client.ReadScreenTrashAsync(origin, session, context, default)
                : client.ReadTrashAsync(origin, session, context, choice.TargetId, default);
            Require(context.CanManageTrash(choice.TargetId),
                context.SupportsTrashPages ? "Screen-wide trash covers the selected target" : "Legacy single-target trash", checks);

            async Task<string> Publish(string body) => await client.SubmitEntryAsync(origin, session, scope,
                new(Guid.NewGuid(), new(choice.SubjectId, choice.TargetId, body, "", "", ""), choice, SchoolEntryState.Pending),
                default) ?? throw new InvalidDataException("Missing publication ID.");

            var first = await Publish("作业回收联验，解题过程写在纸上。");
            var remove = new TrashOperation(Guid.NewGuid(), scope, choice.TargetId, choice.SubjectId, first, 1, null);
            var deleted = await client.SendTrashAsync(origin, session, context, remove, null, default);
            Require(deleted == await client.FindTrashReceiptAsync(origin, session, context, remove, default),
                "The delete response matches the original receipt", checks);
            var item = (await ReadList())
                .Single(i => i.TrashId == deleted.TrashId);
            Require(item.PublicationId == first && !(await client.ReadAsync(origin, session, day, default)).Assignments.Any(a => a.Id == first),
                "The removed assignment is in trash and absent from the school feed", checks);

            var second = await Publish("联验新增一份，预习新章节。");
            var restore = new TrashOperation(Guid.NewGuid(), scope, choice.TargetId, choice.SubjectId, first,
                item.DeletedRevision, item.TrashId);
            TrashReview review;
            try
            {
                await client.SendTrashAsync(origin, session, context, restore, null, default);
                throw new InvalidOperationException("Expected a same-subject conflict.");
            }
            catch (SchoolNoticeException ex) when (ex.Code == "HOMEWORK_TRASH_CONFLICT")
            {
                review = await client.ReadTrashReviewAsync(origin, session, restore, ex, default);
            }
            Require(review.Current.Any(body => body.Contains("预习新章节")), "Review includes the new assignment", checks);
            restore = restore with { RequestId = Guid.NewGuid() };
            var receipt = await client.SendTrashAsync(origin, session, context, restore, review.Token, default);
            var after = await client.ReadAsync(origin, session, day, default);
            Require(after.Assignments.Any(a => a.Id == receipt.PublicationId) && after.Assignments.Any(a => a.Id == second) &&
                !(await ReadList()).Any(i => i.TrashId == item.TrashId),
                "Both assignments are visible and the recovered item has left the trash", checks);
            return new { restored = true };
        }

        async Task<HomeworkEditControlResult> StartPendingEdit(MainWindow board, BoardViewModel model)
        {
            await Connect(board, model);
            await WaitForNotice(() => FindEditButton(board, fixture.Edit.PublicationId) is { IsEffectivelyEnabled: true });
            var publicationCard = CardButtons(board).Single(button => button.CommandParameter is BoardCard card &&
                card.SubjectId == fixture.Edit.PublicationId);
            await Invoke(ReaderFor(board, publicationCard));
            await WaitForNotice(() => model.HasDetail && !board.IsReadingOverlayAnimating);
            var edit = Named<Button>(board, "DetailEdit");
            Require(model.Detail?.RecordId == fixture.Edit.PublicationId && !model.EntryOpen &&
                    edit.IsEffectivelyVisible && edit.IsEffectivelyEnabled,
                "The separate reader opens the original publication with an available edit action", checks);
            await Invoke(edit);
            await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft);
            var editor = Named<TextBox>(board, "LiveAssignmentEditor");
            Require(editor.Text == fixture.Edit.Original && model.LivePublishLabel == "保存修改" &&
                    model.LiveSaveDestination.Contains("物理走班 A 组", StringComparison.Ordinal) &&
                    VisibleButton(board, "SchoolEditDiscardDraft") is null,
                "The A-group card shows its original text and locked target without offering to discard an unchanged draft", checks);

            editor.Text = fixture.Edit.Updated;
            await WaitForNotice(() => model.CanPublishLive);
            await Control("lose-edit-response");
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => model.ShowSchoolEditRecovery && !model.CanEditLiveDraft && model.CanVerifySchoolEdit,
                timeoutSeconds: 18);
            var state = await Control("stats");
            var stats = state.Edit;
            Require(stats.Attempts is [var attempt] && stats.Lookups.Length == 0 && state.EntryPosts == 0 &&
                    attempt.PublicationId == fixture.Edit.PublicationId && attempt.BaseRevision == fixture.Edit.BaseRevision &&
                    attempt.TargetIds.SequenceEqual([fixture.CourseId]) && Guid.TryParseExact(attempt.RequestId, "N", out _) &&
                    stats.Receipts is [var result] && result.ClientRequestId == attempt.RequestId &&
                    result.OriginalPublicationId == fixture.Edit.PublicationId && result.PublicationId != fixture.Edit.PublicationId &&
                    result.TargetWorkspaceId == fixture.CourseId && result.AcceptedRevision == 2 &&
                    SameSplit(stats, result.PublicationId),
                "Dropping the real success response leaves one original edit, one A-group fork and the intact B-group assignment", checks);
            var receipt = stats.Receipts.Single();
            Require(model.SchoolEditRequestNumber == receipt.ClientRequestId && model.SchoolEditStatus.Contains("待核实", StringComparison.Ordinal),
                "The composer keeps the exact unresolved request number instead of assuming a result", checks);
            Require(VisibleButton(board, "SchoolEditDiscardDraft") is null &&
                    VisibleButton(board, "SchoolEditConfirmDiscard") is null,
                "An unresolved sent edit never offers a discard action", checks);
            return state;
        }

        async Task<object> Seed(MainWindow board, BoardViewModel model)
        {
            var receipt = (await StartPendingEdit(board, model)).Edit.Receipts.Single();
            var editor = Named<TextBox>(board, "LiveAssignmentEditor");
            await Snapshot(board, output, "01-edit-pending.png");

            string originalDate = model.BoardDateText;
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            await WaitForNotice(() => FindEditButton(board, fixture.Edit.ConflictPublicationId) is { IsEffectivelyEnabled: true });
            Require(model.HasPendingSchoolEdit && FindEditButton(board, fixture.Edit.ConflictPublicationId) is { IsEffectivelyEnabled: true },
                "The first pending edit leaves a different card on the same board editable", checks);
            await Invoke(Named<Button>(board, "BoardPreviousDate"));
            string otherDate = model.BoardDateText;
            await WaitForNotice(() => FindEditButton(board, fixture.Edit.OtherPublicationId) is { IsEffectivelyEnabled: true });
            await Invoke(FindEditButton(board, fixture.Edit.OtherPublicationId)!);
            await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft);
            Require(originalDate != otherDate && editor.Text == fixture.Edit.OtherOriginal &&
                    model.LiveSaveDestination.Contains("高二 4 班", StringComparison.Ordinal),
                "With Physics still pending, the previous day's Math opens with its own text and administrative class", checks);
            editor.Text = fixture.Edit.OtherUpdated;
            await WaitForNotice(() => model.CanPublishLive);
            await Control("lose-other-edit-response");
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => model.ShowSchoolEditRecovery && !model.CanEditLiveDraft && model.CanVerifySchoolEdit,
                timeoutSeconds: 18);
            var both = await Control("stats");
            string otherId = model.SchoolEditRequestNumber;
            var otherAttempt = both.Edit.Attempts.Last();
            Require(Guid.TryParseExact(otherId, "N", out _) && otherId != receipt.ClientRequestId &&
                    both.EntryPosts == 0 && both.Edit.Attempts.Length == 2 && both.Edit.Lookups.Length == 0 &&
                    otherAttempt.RequestId == otherId &&
                    otherAttempt.PublicationId == fixture.Edit.OtherPublicationId && otherAttempt.BaseRevision == 1 &&
                    otherAttempt.TargetIds.SequenceEqual([fixture.RoomId]) &&
                    both.Edit.Receipts.Length == 2 && SameSplit(both.Edit, receipt.PublicationId) &&
                    HasOtherReceipt(both.Edit, otherId),
                "Both real commits have their own original number and one receipt each after losing both responses", checks);

            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            await Invoke(Named<Button>(board, "BoardPreviousDate"));
            string draftDate = model.BoardDateText;
            await WaitForNotice(() => FindEditButton(board, fixture.Edit.DraftPublicationId) is { IsEffectivelyEnabled: true });
            await Invoke(FindEditButton(board, fixture.Edit.DraftPublicationId)!);
            await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft);
            Require(draftDate != originalDate && draftDate != otherDate && editor.Text == fixture.Edit.DraftOriginal,
                "The older assignment opens on its own date before an unsent draft is entered", checks);
            editor.Text = fixture.Edit.DraftBody;
            Named<TextBox>(board, "LiveOptional").Text = fixture.Edit.DraftOptional;
            Named<TextBox>(board, "LiveBring").Text = fixture.Edit.DraftBring;
            Named<TextBox>(board, "LiveBringDate").Text = fixture.Edit.DraftBringDate;
            await WaitForNotice(() => HasDraftFields(model) && model.CanPublishLive);
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            var afterDraft = await Control("stats");
            Require(!model.ShowLiveComposer && afterDraft.EntryPosts == 0 &&
                    afterDraft.Edit.Attempts.Length == both.Edit.Attempts.Length && afterDraft.Edit.Receipts.Length == both.Edit.Receipts.Length &&
                    afterDraft.Edit.Lookups.SequenceEqual(both.Edit.Lookups) && DraftOriginalIsUnchanged(afterDraft.Edit),
                "Closing the editor keeps the third assignment as an unsent local draft with no write or receipt", checks);

            await Control("offline");
            File.WriteAllText(seedPath, JsonSerializer.Serialize(new HomeworkEditProcessState(receipt.ClientRequestId,
                receipt.PublicationId, originalDate, otherId, otherDate, draftDate, Environment.ProcessId,
                both.Edit.Attempts.Length, both.Edit.Lookups.Length)));
            return new { requestId = receipt.ClientRequestId, resultId = receipt.PublicationId, otherRequestId = otherId,
                window = WindowSize(board) };
        }

        async Task<object> Rollback(MainWindow board, BoardViewModel model)
        {
            var committed = await StartPendingEdit(board, model);
            var receipt = committed.Edit.Receipts.Single();
            string requestId = receipt.ClientRequestId;
            var entry = model.SchoolEditEntries.Single(row => row.IsPending);
            var originalDraft = new SchoolPublicationEditWorkspace(profile, entry.Scope)
                .FindDraft(entry.PublicationId, entry.TargetId)?.Draft;
            string originalDate = model.BoardDateText;
            nint handle = board.TryGetPlatformHandle()?.Handle ?? 0;
            Require(committed.Backend == "current" && committed.CurrentSessionsWithEditCapability > 0 &&
                    originalDraft is { Optional.Length: > 0, Bring.Length: > 0, BringDate.Length: > 0 } &&
                    originalDraft.Body == fixture.Edit.Updated && PendingDraftOnDisk(),
                "The current KV committed once, and the original request and draft are pending on disk", checks);
            await Snapshot(board, output, "rollback-01-pending-current.png");

            await Control("edit-receipt-missing-once");
            await Invoke(Named<Button>(board, "SchoolEditLookup"));
            await WaitForNotice(() => !model.SchoolEditLoading && model.CanRetrySchoolEdit);
            Require(model.SchoolEditRequestNumber == requestId && PendingDraftOnDisk(),
                "A missing receipt temporarily permits resending the original request", checks);
            await Control("offline");
            await Invoke(Named<Button>(board, "SchoolEditLookup"));
            await WaitForNotice(() => !model.SchoolEditLoading &&
                model.SchoolEditStatus.Contains("暂时无法查询原修改", StringComparison.Ordinal));
            Require(PendingEditor() && PendingDraftOnDisk() && SameEditKvActivity(committed, await Control("stats")),
                "A newer failed lookup withdraws permission to resend while retaining the exact pending request and draft", checks);
            await Control("online");

            var switched = await Control("use-legacy-kv");
            Require(switched.Backend == "legacy" && SameEditKvActivity(committed, switched),
                "The same HTTPS origin now serves the legacy KV without changing the committed edit", checks);
            bool legacyReceipts = Environment.GetEnvironmentVariable("BANJIAN_TEST_LEGACY_EDIT_RECEIPTS") == "true";
            HomeworkEditControlResult legacy;
            if (legacyReceipts)
            {
                await RefreshBoard();
                legacy = await Control("stats");
                Require(legacy.Backend == "legacy" && legacy.LegacySessions > switched.LegacySessions &&
                        legacy.LegacySessionsWithoutEditCapability == switched.LegacySessionsWithoutEditCapability &&
                        legacy.LegacyFeeds > switched.LegacyFeeds && legacy.CurrentSessions == switched.CurrentSessions &&
                        !model.HasNoticeStatus && model.CanVerifySchoolEdit && PendingEditor() && PendingDraftOnDisk() &&
                        SameEditKvActivity(committed, legacy),
                    "Receipt-capable previous KV preserves the pending edit without automatic lookup or replay", checks);
                await Snapshot(board, output, "rollback-02-legacy-capability.png");
            }
            else
            {
                await Invoke(Named<Button>(board, "SchoolEditLookup"));
                await WaitForNotice(() => !model.SchoolEditLoading &&
                    model.SchoolEditStatus.Contains("当前不支持修改回执", StringComparison.Ordinal));
                await RefreshBoard();
                legacy = await Control("stats");
                Require(legacy is { Backend: "legacy" } && legacy.LegacySessions > switched.LegacySessions &&
                        legacy.LegacySessionsWithoutEditCapability - switched.LegacySessionsWithoutEditCapability ==
                        legacy.LegacySessions - switched.LegacySessions &&
                        legacy.LegacyFeeds > switched.LegacyFeeds && legacy.CurrentSessions == switched.CurrentSessions &&
                        !model.HasNoticeStatus && model.AllCards.Any(card => card.SubjectId == receipt.PublicationId &&
                            card.Body == fixture.Edit.Updated),
                    "Real legacy KV successfully serves the bound session and feed while lacking the edit receipt capability", checks);
                Require(PendingEditor() && PendingDraftOnDisk() && SameEditKvActivity(committed, legacy) &&
                        model.SchoolEditStatus.Contains("原编号和草稿已保留", StringComparison.Ordinal),
                    "The capability message leaves the pending request and exact draft intact with zero receipt reads or writes", checks);
                await Snapshot(board, output, "rollback-02-legacy-capability.png");

                await Invoke(Named<Button>(board, "LiveCloseEditor"));
                await WaitForNotice(() => model.CanOpenSchoolEditEntries && !model.ShowLiveComposer);
                Require(model.AllCards.All(card => FindEditButton(board, card.SubjectId) is null),
                    "The legacy board continues to show homework while new edit actions are unavailable", checks);
                await Invoke(Named<Button>(board, "OpenBoardRecovery"));
                await WaitForNotice(() => model.ShowSchoolEditRecovery);
                var reopened = await Control("stats");
                Require(PendingEditor() && PendingDraftOnDisk() && SameEditKvActivity(legacy, reopened),
                    "Closing and reopening from the dock on legacy restores the original draft, date and number without any receipt request", checks);
                await Snapshot(board, output, "rollback-03-reopened-legacy.png");
            }

            async Task<int> RestoreCurrent(HomeworkEditControlResult before, bool pending)
            {
                var restored = await Control("use-current-kv");
                int availability = model.SchoolEditAvailabilityVersion;
                await RefreshBoard();
                // Only the no-receipts backend changes the capability when we switch back.
                if (pending)
                    await WaitForNotice(() => model.SchoolEditAvailabilityVersion != availability && model.CanVerifySchoolEdit);
                var refreshed = await Control("stats");
                Require(refreshed.Backend == "current" && refreshed.CurrentSessionsWithEditCapability > restored.CurrentSessionsWithEditCapability &&
                        refreshed.LegacySessions == restored.LegacySessions && !model.HasNoticeStatus && SameEditKvActivity(before, refreshed) &&
                        (pending ? PendingEditor() && PendingDraftOnDisk() : !model.HasPendingSchoolEdit &&
                            model.AllCards.Any(card => card.SubjectId == receipt.PublicationId && card.Body == fixture.Edit.Updated)),
                    "Refreshing the restored KV preserves the edit state without a receipt request or write", checks);
                return refreshed.CurrentSessionsWithEditCapability - restored.CurrentSessionsWithEditCapability;
            }

            int currentSessionsAfterRestore = legacyReceipts ? 0 : await RestoreCurrent(legacy, pending: true);
            await Invoke(Named<Button>(board, "SchoolEditLookup"));
            await WaitForNotice(() => !model.HasPendingSchoolEdit && !model.ShowLiveComposer &&
                model.AllCards.Any(card => card.SubjectId == receipt.PublicationId && card.Body == fixture.Edit.Updated),
                timeoutSeconds: 18);
            var recovered = await Control("stats");
            var journal = new SchoolPublicationEditWorkspace(profile, entry.Scope);
            Require(recovered.Backend == (legacyReceipts ? "legacy" : "current") && recovered.Edit.Lookups.SequenceEqual([requestId]) &&
                    recovered.Edit.Attempts.Length == 1 && recovered.EntryPosts == 0 &&
                    recovered.Edit.Receipts.SequenceEqual(committed.Edit.Receipts) && SameSplit(recovered.Edit, receipt.PublicationId) &&
                    journal.FindResult(entry.PublicationId, entry.TargetId) is
                        { State: SchoolPublicationEditState.Saved, Recovered: true, Receipt: { } accepted } saved &&
                    saved.Operation.RequestId == entry.RequestId && accepted.ClientRequestId == requestId &&
                    accepted.PublicationId == receipt.PublicationId && journal.FindDraft(entry.PublicationId, entry.TargetId) is null &&
                    board.TryGetPlatformHandle()?.Handle == handle && handle != 0,
                "One GET of the original number resolves the journal in the same window, with one receipt and no additional write or revision", checks);
            if (legacyReceipts) currentSessionsAfterRestore = await RestoreCurrent(recovered, pending: false);
            await Snapshot(board, output, "rollback-04-recovered-current.png");
            return new
            {
                requestId, receipt.PublicationId, recoveryReads = recovered.Edit.Lookups.Length,
                recoveryWrites = recovered.Edit.Attempts.Length - committed.Edit.Attempts.Length + recovered.EntryPosts,
                receipts = recovered.Edit.Receipts.Length, legacy.LegacySessions, legacy.LegacyFeeds,
                legacy.LegacySessionsWithoutEditCapability,
                currentSessionsAfterRestore, recoveryBackend = recovered.Backend,
                window = WindowSize(board)
            };

            bool PendingEditor() => model.ShowSchoolEditRecovery && model.HasPendingSchoolEdit &&
                model.SchoolEditRequestNumber == requestId && model.BoardDateText == originalDate &&
                Named<TextBox>(board, "LiveAssignmentEditor") is { IsReadOnly: true } editor && editor.Text == fixture.Edit.Updated &&
                !model.CanPublishLive && !model.CanRetrySchoolEdit && VisibleButton(board, "SchoolEditDiscardDraft") is null &&
                VisibleButton(board, "SchoolEditRetry") is null;

            bool PendingDraftOnDisk()
            {
                var journal = new SchoolPublicationEditWorkspace(profile, entry.Scope);
                return journal.FindResult(entry.PublicationId, entry.TargetId) is { State: SchoolPublicationEditState.Pending, Receipt: null } pending &&
                    pending.Operation.RequestId == entry.RequestId && pending.Operation.RequestId.ToString("N") == requestId &&
                    pending.Operation.Content == fixture.Edit.Updated &&
                    journal.FindDraft(entry.PublicationId, entry.TargetId)?.Draft == originalDraft;
            }

            async Task RefreshBoard()
            {
                await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
                model.RefreshNoticesCommand.Execute(null);
                await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
            }
        }

        async Task<object> Recover(MainWindow board, BoardViewModel model)
        {
            async Task ChangeDate(string id, System.Windows.Input.ICommand command)
            {
                if (VisibleButton(board, id) is { } direct)
                {
                    await Invoke(direct);
                    return;
                }
                var tools = Named<Button>(board, "DockTools");
                var flyout = (DockFlyout)tools.Flyout!;
                await Invoke(tools);
                await WaitForNotice(() => flyout.IsOpen && !flyout.IsEntranceAnimating);
                var date = ((Avalonia.Controls.Control)flyout.Content!).GetVisualDescendants()
                    .OfType<Button>().Single(b => b.Command == command && b.IsEffectivelyVisible);
                await Invoke(date);
                await WaitForNotice(() => !flyout.IsOpen);
            }

            var original = JsonSerializer.Deserialize<HomeworkEditProcessState>(File.ReadAllText(seedPath))!;
            Require(original.SeedPid != Environment.ProcessId, "A distinct process reopened the original profile", checks);
            await WaitForNotice(() => model.HasPendingSchoolEdit && model.HasNoticeStatus);
            await ChangeDate("BoardNextDate", model.NextBoardDateCommand);
            Require(model.BoardDateText != original.OriginalDate && model.BoardDateText != original.OtherDate &&
                    model.BoardDateText != original.DraftDate && model.AllCards.Count == 0 && model.HasPendingSchoolEdit,
                "Pending edits and the unsent draft can be found from a date without any of their cards", checks);
            var dock = Named<Button>(board, "OpenBoardRecovery");
            var picker = FlyoutBase.GetAttachedFlyout(dock) as DockFlyout ?? throw new InvalidOperationException("Missing pending-edit picker.");
            Require(dock.Focus(NavigationMethod.Tab), "The pending-edit dock accepts keyboard focus", checks);
            await Invoke(dock);
            await WaitForNotice(() => PendingEntry(dock, original.RequestId) is { IsEffectivelyVisible: true } &&
                PendingEntry(dock, original.OtherRequestId) is { IsEffectivelyVisible: true } &&
                DraftEntry(dock) is { IsEffectivelyVisible: true });
            Require(!model.ShowLiveComposer && PickerRows(dock).Count() == 3,
                "The dock exposes one unsent draft and exactly one row for each original pending request", checks);
            var firstRow = PickerRows(dock).First();
            Require(firstRow.IsFocused, "Opening the pending-edit picker moves keyboard focus to the first row", checks);
            firstRow.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await WaitForNotice(() => !picker.IsOpen && dock.IsFocused);
            var escaped = (await Control("stats")).Edit;
            Require(!model.ShowLiveComposer && model.HasPendingSchoolEdit &&
                    escaped.Lookups.Length == original.Reads && escaped.Attempts.Length == original.Writes,
                "Escape returns focus to the dock without opening an editor, looking up a receipt or changing either record", checks);

            await Invoke(dock);
            await WaitForNotice(() => picker.IsOpen && DraftEntry(dock) is { IsEffectivelyVisible: true });
            var unsentEntry = model.SchoolEditEntries.Single(entry => !entry.IsPending &&
                entry.PublicationId == fixture.Edit.DraftPublicationId && entry.TargetId == fixture.RoomId);
            var pendingEntries = model.SchoolEditEntries.Where(entry => entry.IsPending).ToArray();
            await Snapshot(board, output, "06-edit-pending-picker.png");
            await Invoke(DraftEntry(dock)!);
            await WaitForNotice(() => model.IsSchoolCardEditing && !model.SchoolEditLoading && HasDraftFields(model));
            var offlineDraft = await Control("stats");
            Require(model.BoardDateText == original.DraftDate && model.CanEditLiveDraft && !model.CanPublishLive &&
                    !model.ShowSchoolEditRecovery && !model.CanVerifySchoolEdit && model.SchoolEditRequestNumber == "" &&
                    offlineDraft.EntryPosts == 0 && offlineDraft.Edit.Attempts.Length == original.Writes &&
                    offlineDraft.Edit.Lookups.Length == original.Reads && DraftOriginalIsUnchanged(offlineDraft.Edit),
                "Offline reopen restores the unsent text, optional task, supplies and carry date without a number or any write", checks);
            await Snapshot(board, output, "07-edit-unsent-offline.png");
            var discard = Named<Button>(board, "SchoolEditDiscardDraft");
            Require(discard.Focus(NavigationMethod.Tab), "The draft discard opener accepts keyboard focus", checks);
            await Invoke(discard);
            await WaitForNotice(() => VisibleButton(board, "SchoolEditKeepDraft") is { IsFocused: true });
            var keep = Named<Button>(board, "SchoolEditKeepDraft");
            Require(VisibleButton(board, "SchoolEditConfirmDiscard") is { IsEffectivelyEnabled: true } && HasDraftFields(model),
                "The discard confirmation focuses the keep action and preserves the offline draft", checks);
            keep.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            await WaitForNotice(() => VisibleButton(board, "SchoolEditKeepDraft") is null && discard.IsFocused);
            var canceled = await Control("stats");
            Require(model.ShowLiveComposer && HasDraftFields(model) && model.HasPendingSchoolEdit &&
                    SameEditKvActivity(offlineDraft, canceled),
                "Escape keeps the editor and draft, returns focus to its discard opener and makes no KV change", checks);
            string offlineBody = fixture.Edit.DraftBody + "\n离线补充：写出计算过程。";
            Named<TextBox>(board, "LiveAssignmentEditor").Text = offlineBody;
            await WaitForNotice(() => HasDraftFields(model, offlineBody) && !model.CanPublishLive);
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            await Invoke(dock);
            await WaitForNotice(() => picker.IsOpen && PendingEntry(dock, original.RequestId) is { IsEffectivelyVisible: true });
            await Invoke(PendingEntry(dock, original.RequestId)!);
            await WaitForNotice(() => model.ShowSchoolEditRecovery && model.SchoolEditRequestNumber == original.RequestId);
            var offline = (await Control("stats")).Edit;
            Require(model.BoardDateText == original.OriginalDate && model.EditorText == fixture.Edit.Updated && !model.CanEditLiveDraft &&
                    offline.Attempts.Length == original.Writes && offline.Lookups.Length == original.Reads,
                "Offline recovery returns to the original date and shows the frozen draft and number without an automatic lookup or edit", checks);
            await Snapshot(board, output, "02-edit-reopened-offline.png");

            await Control("online");
            await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
            model.RefreshNoticesCommand.Execute(null);
            await WaitForNotice(() => model.CanVerifySchoolEdit && !model.HasNoticeStatus);
            await Invoke(Named<Button>(board, "SchoolEditLookup"));
            await WaitForNotice(() => !model.ShowLiveComposer && model.AllCards.Any(card =>
                card.SubjectId == original.ResultId && card.Body == fixture.Edit.Updated), timeoutSeconds: 18);
            var first = (await Control("stats")).Edit;
            Require(model.HasPendingSchoolEdit && first.Lookups.Skip(original.Reads).SequenceEqual([original.RequestId]) &&
                    first.Attempts.Length == original.Writes && first.Receipts.Length == 2 &&
                    first.Receipts.Any(row => row.ClientRequestId == original.RequestId && row.PublicationId == original.ResultId) &&
                    SameSplit(first, original.ResultId) && HasOtherReceipt(first, original.OtherRequestId),
                "One read of the selected request resolves only the Physics fork, leaving Math pending with no extra writes", checks);
            await Snapshot(board, output, "03-edit-original-receipt.png");

            await Invoke(Named<Button>(board, "OpenBoardRecovery"));
            await WaitForNotice(() => picker.IsOpen && PendingEntry(dock, original.OtherRequestId) is { IsEffectivelyVisible: true } &&
                DraftEntry(dock) is { IsEffectivelyVisible: true });
            await Invoke(PendingEntry(dock, original.OtherRequestId)!);
            await WaitForNotice(() => model.ShowSchoolEditRecovery && model.SchoolEditRequestNumber == original.OtherRequestId);
            var beforeOther = (await Control("stats")).Edit;
            Require(model.BoardDateText == original.OtherDate && model.EditorText == fixture.Edit.OtherUpdated && !model.CanEditLiveDraft &&
                    beforeOther.Lookups.SequenceEqual(first.Lookups) && beforeOther.Attempts.Length == original.Writes,
                "The remaining receipt stays distinct from the unsent draft and reopens its own date without querying until asked", checks);
            await Invoke(Named<Button>(board, "SchoolEditLookup"));
            await WaitForNotice(() => !model.HasPendingSchoolEdit && !model.ShowLiveComposer && model.AllCards.Any(card =>
                card.SubjectId == fixture.Edit.OtherPublicationId && card.Body == fixture.Edit.OtherUpdated), timeoutSeconds: 18);
            var recovered = (await Control("stats")).Edit;
            int recoveryReads = recovered.Lookups.Length - original.Reads;
            int recoveryWrites = recovered.Attempts.Length - original.Writes;
            Require(recoveryReads == 2 && recoveryWrites == 0 &&
                    recovered.Lookups.Skip(original.Reads).SequenceEqual([original.RequestId, original.OtherRequestId]) &&
                    recovered.Receipts.Length == 2 && SameSplit(recovered, original.ResultId) && HasOtherReceipt(recovered, original.OtherRequestId),
                "Each selected original number is queried once and the database retains exactly the two original edits", checks);

            await ChangeDate("BoardToday", model.TodayBoardDateCommand);
            await WaitForNotice(() => FindEditButton(board, fixture.Edit.ConflictPublicationId) is { IsEffectivelyEnabled: true });
            await Invoke(FindEditButton(board, fixture.Edit.ConflictPublicationId)!);
            await WaitForNotice(() => model.IsSchoolCardEditing && model.CanEditLiveDraft);
            const string conflictDraft = "老师在班笺录入的冲突草稿。";
            Named<TextBox>(board, "LiveAssignmentEditor").Text = conflictDraft;
            await WaitForNotice(() => model.CanPublishLive);
            await Control("advance-edit-conflict");
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => model.ShowSchoolEditReview && !model.SchoolEditLoading &&
                model.SchoolEditReviewFields.Any(field => field.Key == "body" && field.SchoolText == fixture.Edit.TeacherBody),
                timeoutSeconds: 18);
            var conflict = await Control("stats");
            Require(model.EditorText == conflictDraft && conflict.Edit.Attempts.Length == recovered.Attempts.Length + 1 &&
                    conflict.Edit.Attempts.Last().PublicationId == fixture.Edit.ConflictPublicationId &&
                    conflict.Edit.Attempts.Last().BaseRevision == fixture.Edit.BaseRevision && conflict.EntryPosts == 0 &&
                    conflict.Edit.Receipts.Length == recovered.Receipts.Length && conflict.Edit.Publications.Single(row =>
                        row.Id == fixture.Edit.ConflictPublicationId) is { Revision: 2 } webVersion &&
                    webVersion.Content == fixture.Edit.TeacherBody && HasWebFields(webVersion),
                "A concurrent web edit rejects the stale revision, preserves the local draft and does not create a receipt or another version", checks);
            var comparator = Named<Control>(board, "SchoolEditLatestVersion");
            var keepBody = Named<RadioButton>(board, "SchoolEditKeepDraft-body");
            var useSchoolBody = Named<RadioButton>(board, "SchoolEditUseSchool-body");
            var choices = comparator.GetVisualDescendants().OfType<RadioButton>().Where(button => button.IsEffectivelyVisible)
                .Select(AutomationProperties.GetAutomationId).Order(StringComparer.Ordinal).ToArray();
            var apply = Named<Button>(board, "SchoolEditReload");
            Require(model.EditorText == conflictDraft && !model.CanPublishLive && !apply.IsEffectivelyEnabled &&
                    !Named<Button>(board, "LivePublish").IsEffectivelyEnabled && keepBody.IsChecked != true && useSchoolBody.IsChecked != true &&
                    choices.SequenceEqual(["SchoolEditKeepDraft-body", "SchoolEditUseSchool-body"]),
                "Only the body needs an explicit choice, with apply and save both unavailable before selection", checks);
            await Snapshot(board, output, "04-edit-version-conflict.png");
            await Invoke(useSchoolBody);
            Require(useSchoolBody.IsChecked == true && keepBody.IsChecked != true && apply.IsEffectivelyEnabled && model.EditorText == conflictDraft,
                "The school version can be selected without replacing the draft before apply", checks);
            await Invoke(keepBody);
            Require(keepBody.IsChecked == true && useSchoolBody.IsChecked != true && apply.IsEffectivelyEnabled &&
                    !Named<Button>(board, "LivePublish").IsEffectivelyEnabled,
                "Choosing the local body enables apply and still keeps save unavailable", checks);
            await Invoke(apply);
            await WaitForNotice(() => model.CanPublishLive && !model.ShowSchoolEditReview);
            var reviewed = (await Control("stats")).Edit;
            Require(model.EditorText == conflictDraft && model.OptionalText == fixture.Edit.TeacherOptional &&
                    model.BringText == fixture.Edit.TeacherBring && model.BringDateText == fixture.Edit.TeacherBringDate &&
                    reviewed.Attempts.Length == conflict.Edit.Attempts.Length && reviewed.Receipts.Length == conflict.Edit.Receipts.Length &&
                    reviewed.Publications.Single(row => row.Id == fixture.Edit.ConflictPublicationId) is { Revision: 2 } reviewedVersion &&
                    reviewedVersion.Content == fixture.Edit.TeacherBody && HasWebFields(reviewedVersion),
                "Applying the body choice merges remote-only optional work and materials into the local draft without a PATCH", checks);

            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => !model.ShowLiveComposer && model.AllCards.Any(card =>
                card.SubjectId == fixture.Edit.ConflictPublicationId && card.Body == conflictDraft), timeoutSeconds: 18);
            var saved = await Control("stats");
            var successfulAttempt = saved.Edit.Attempts.Last();
            Require(saved.EntryPosts == 0 && saved.Edit.Attempts.Length == reviewed.Attempts.Length + 1 &&
                    saved.Edit.Lookups.SequenceEqual(recovered.Lookups) &&
                    successfulAttempt.PublicationId == fixture.Edit.ConflictPublicationId && successfulAttempt.BaseRevision == 2 &&
                    Guid.TryParseExact(successfulAttempt.RequestId, "N", out _) && successfulAttempt.RequestId != original.RequestId &&
                    successfulAttempt.RequestId != conflict.Edit.Attempts.Last().RequestId &&
                    saved.Edit.Receipts.Length == recovered.Receipts.Length + 1 && saved.Edit.Receipts.Any(row =>
                        row.ClientRequestId == successfulAttempt.RequestId && row.OriginalPublicationId == fixture.Edit.ConflictPublicationId &&
                        row.PublicationId == fixture.Edit.ConflictPublicationId && row.BaseRevision == 2 && row.AcceptedRevision == 3) &&
                    saved.Edit.Publications.Single(row => row.Id == fixture.Edit.ConflictPublicationId) is
                        { Revision: 3, Versions.Revisions: 3 } savedVersion && savedVersion.Content == conflictDraft && HasWebFields(savedVersion),
                "Saving uses a fresh request number, persists the local body and exact remote-only fields in PostgreSQL, and refreshes the original card", checks);
            await Snapshot(board, output, "05-edit-rebased-saved.png");

            await Invoke(Named<Button>(board, "OpenBoardRecovery"));
            await WaitForNotice(() => model.IsSchoolCardEditing && !model.SchoolEditLoading && model.CanPublishLive && HasDraftFields(model, offlineBody));
            var onlineDraft = await Control("stats");
            Require(model.BoardDateText == original.DraftDate && model.SchoolEditRequestNumber == "" && !picker.IsOpen &&
                    onlineDraft.EntryPosts == 0 && onlineDraft.Edit.Attempts.Length == saved.Edit.Attempts.Length &&
                    onlineDraft.Edit.Lookups.SequenceEqual(saved.Edit.Lookups) && DraftOriginalIsUnchanged(onlineDraft.Edit),
                "The only remaining draft keeps the offline edit, opens directly and becomes savable after the original assignment is checked online", checks);
            await Invoke(Named<Button>(board, "SchoolEditDiscardDraft"));
            await WaitForNotice(() => VisibleButton(board, "SchoolEditKeepDraft") is { IsFocused: true });
            Require(VisibleButton(board, "LivePublish") is not { IsEffectivelyEnabled: true },
                "A writable online draft cannot be published while discard confirmation is open", checks);
            await Invoke(Named<Button>(board, "SchoolEditKeepDraft"));
            await WaitForNotice(() => VisibleButton(board, "SchoolEditKeepDraft") is null &&
                VisibleButton(board, "SchoolEditDiscardDraft") is { IsFocused: true });
            Require(model.ShowLiveComposer && model.CanPublishLive && HasDraftFields(model, offlineBody),
                "Keeping an online draft restores the editor and its unchanged contents", checks);
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            await Control("withdraw-edit-draft-original");
            await Invoke(Named<Button>(board, "OpenBoardRecovery"));
            await WaitForNotice(() => model.IsSchoolCardEditing && !model.SchoolEditLoading && model.SchoolEditDraftUnavailable && HasDraftFields(model, offlineBody));
            var withdrawn = await Control("stats");
            Require(model.BoardDateText == original.DraftDate && !model.CanPublishLive && !model.CanEditLiveDraft &&
                    !model.ShowSchoolEditRecovery && model.SchoolEditRequestNumber == "" &&
                    new[] { "LiveAssignmentEditor", "LiveOptional", "LiveBring", "LiveBringDate" }.All(id =>
                        Named<TextBox>(board, id) is { IsEffectivelyEnabled: true, IsReadOnly: true }) &&
                    withdrawn.EntryPosts == 0 && withdrawn.Edit.Attempts.Length == saved.Edit.Attempts.Length &&
                    withdrawn.Edit.Lookups.SequenceEqual(saved.Edit.Lookups) &&
                    withdrawn.Edit.Publications.Single(row => row.Id == fixture.Edit.DraftPublicationId) is
                        { Status: "WITHDRAWN" } withdrawnOriginal && withdrawnOriginal.Content == fixture.Edit.DraftOriginal,
                "After an actual withdrawal the original unsent draft remains selectable and read-only, with no save or receipt", checks);
            await Snapshot(board, output, "08-edit-unsent-withdrawn.png");
            await Invoke(Named<Button>(board, "SchoolEditDiscardDraft"));
            await WaitForNotice(() => VisibleButton(board, "SchoolEditConfirmDiscard") is { IsEffectivelyEnabled: true });
            Require(new SchoolPublicationEditWorkspace(profile, unsentEntry.Scope).FindDraft(unsentEntry.PublicationId, unsentEntry.TargetId)?.Draft.Body == offlineBody,
                "Opening confirmation on a withdrawn assignment does not delete its durable draft", checks);
            await Snapshot(board, output, "09-edit-discard-confirmation.png");
            string journal = Directory.EnumerateFiles(Path.Combine(profile, "school-homework-edits"),
                unsentEntry.Scope.Date.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + ".json",
                SearchOption.AllDirectories).Single();
            using (File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await Invoke(Named<Button>(board, "SchoolEditConfirmDiscard"));
                Require(model.ShowLiveComposer && model.SchoolEditDiscardConfirmationOpen && HasDraftFields(model, offlineBody) &&
                        Named<TextBlock>(board, "SchoolEditDiscardError").IsEffectivelyVisible &&
                        new SchoolPublicationEditWorkspace(profile, unsentEntry.Scope).FindDraft(unsentEntry.PublicationId, unsentEntry.TargetId)?.Draft.Body == offlineBody,
                    "A locked journal reports the failure in place and keeps the draft available both in memory and on disk", checks);
            }
            await Invoke(Named<Button>(board, "SchoolEditConfirmDiscard"));
            await WaitForNotice(() => !model.ShowLiveComposer && !model.HasSchoolEditEntries && !dock.IsEffectivelyVisible);

            var reloadedDrafts = new SchoolPublicationEditWorkspace(profile, unsentEntry.Scope);
            Require(reloadedDrafts.FindDraft(unsentEntry.PublicationId, unsentEntry.TargetId) is null &&
                    SchoolPublicationEditWorkspace.FindRecoverableWorkspaces(profile, unsentEntry.Scope).Count == 0 &&
                    pendingEntries is [_, _] && pendingEntries.All(entry =>
                        new SchoolPublicationEditWorkspace(profile, entry.Scope).FindResult(entry.PublicationId, entry.TargetId) is
                            { State: SchoolPublicationEditState.Saved } result && result.Operation.RequestId == entry.RequestId && result.Receipt is not null),
                "Discard removes the exact local draft on disk and retains both earlier original receipts", checks);
            var discarded = await Control("stats");
            Require(SameEditKvActivity(withdrawn, discarded) &&
                    discarded.Edit.Publications.Single(row => row.Id == fixture.Edit.DraftPublicationId) is { Status: "WITHDRAWN" } discardedOriginal &&
                    discardedOriginal.Revision == withdrawn.Edit.Publications.Single(row => row.Id == fixture.Edit.DraftPublicationId).Revision &&
                    discardedOriginal.Content == fixture.Edit.DraftOriginal,
                "Discarding the withdrawn draft performs no KV write, receipt lookup or publication change", checks);
            return new { requestId = original.RequestId, resultId = original.ResultId, otherRequestId = original.OtherRequestId,
                recoveryReads, recoveryWrites, receipts = recovered.Receipts.Length,
                otherTargetIntact = SameSplit(saved.Edit, original.ResultId), unsentRecovered = true, withdrawnDraftReadable = true,
                unsentDiscarded = true,
                window = WindowSize(board) };
        }

        bool HasDraftFields(BoardViewModel model, string? body = null) => model.EditorText == (body ?? fixture.Edit.DraftBody) &&
            model.OptionalText == fixture.Edit.DraftOptional && model.BringText == fixture.Edit.DraftBring &&
            model.BringDateText == fixture.Edit.DraftBringDate && model.LiveSaveDestination.Contains("高二 4 班", StringComparison.Ordinal);

        bool DraftOriginalIsUnchanged(HomeworkEditStats stats) =>
            stats.Publications.Single(row => row.Id == fixture.Edit.DraftPublicationId) is
                { Status: "PUBLISHED", Revision: 1, Versions.Revisions: 1, Targets: [var target] } publication &&
            target.WorkspaceId == fixture.RoomId && publication.Content == fixture.Edit.DraftOriginal &&
            stats.Receipts.All(row => row.OriginalPublicationId != fixture.Edit.DraftPublicationId);

        bool HasOtherReceipt(HomeworkEditStats stats, string requestId) =>
            stats.Receipts.SingleOrDefault(row => row.ClientRequestId == requestId) is
                { BaseRevision: 1, AcceptedRevision: 2 } receipt && receipt.OriginalPublicationId == fixture.Edit.OtherPublicationId &&
            receipt.PublicationId == fixture.Edit.OtherPublicationId && receipt.TargetWorkspaceId == fixture.RoomId &&
            stats.Publications.Single(row => row.Id == receipt.PublicationId) is
                { Revision: 2, Versions.Revisions: 2, Targets: [var target] } publication &&
            target.WorkspaceId == fixture.RoomId && publication.Content == fixture.Edit.OtherUpdated;

        bool HasWebFields(EditPublication publication) =>
            publication.ContentJson.GetProperty("optionalContent").GetString() == fixture.Edit.TeacherOptional &&
            publication.ContentJson.GetProperty("preparation").GetProperty("text").GetString() == fixture.Edit.TeacherBring &&
            publication.ContentJson.GetProperty("preparation").GetProperty("date").GetString() == fixture.Edit.TeacherBringDate &&
            publication.ContentJson.GetProperty("submission").GetString() == "交到讲台。";

        async Task Connect(MainWindow board, BoardViewModel model)
        {
            await Invoke(Named<Button>(board, "DockNotices"));
            await Invoke(Named<Button>(board, "OpenNoticeConnection"));
            Named<TextBox>(board, "NoticeServer").Text = fixture.Origin;
            Named<TextBox>(board, "NoticeSchoolCode").Text = fixture.SchoolCode;
            Named<TextBox>(board, "NoticeLoginCode").Text = fixture.LoginCode;
            Named<TextBox>(board, "NoticePin").Text = fixture.Pin;
            await Invoke(Named<Button>(board, "ConnectNotices"));
            await WaitForNotice(() => model.AllCards.Any(card => card.SubjectId == fixture.Edit.PublicationId));
            if (model.NoticeCenterOpen) await Invoke(Named<Button>(board, "CloseNotices"));
        }

        async Task<HomeworkEditControlResult> Control(string operation)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "__fixture/" + operation);
            request.Headers.Add("X-Fixture-Key", fixture.Control);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<HomeworkEditControlResult>())!;
        }

        bool SameSplit(HomeworkEditStats stats, string forkId) =>
            stats.Publications.Single(row => row.Id == fixture.Edit.PublicationId) is
                { Revision: 2, Versions.Revisions: 2, Content: var originalBody, Targets: [var originalTarget] } &&
            originalBody == fixture.Edit.Original && originalTarget.WorkspaceId == fixture.Edit.OtherCourseId &&
            stats.Publications.Single(row => row.Id == forkId) is
                { Revision: 2, Versions.Revisions: 2, Content: var updatedBody, Targets: [var forkTarget] } fork &&
            updatedBody == fixture.Edit.Updated && forkTarget.WorkspaceId == fixture.CourseId &&
            fork.ContentJson.GetProperty("submission").GetString() == "交给物理老师。";

        static Button? FindEditButton(MainWindow board, string publicationId) => board.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(button => button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == "HomeworkEditAction" &&
                button.CommandParameter is BoardCard card && card.SubjectId == publicationId);

        static Button? VisibleButton(MainWindow board, string automationId) => board.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(button => button.IsEffectivelyVisible && AutomationProperties.GetAutomationId(button) == automationId);

        static bool SameEditKvActivity(HomeworkEditControlResult before, HomeworkEditControlResult after) =>
            before.EntryPosts == after.EntryPosts && before.Edit.Lookups.SequenceEqual(after.Edit.Lookups) &&
            before.Edit.Receipts.SequenceEqual(after.Edit.Receipts) && before.Edit.Attempts.Length == after.Edit.Attempts.Length &&
            before.Edit.Attempts.Zip(after.Edit.Attempts).All(pair => pair.First.RequestId == pair.Second.RequestId &&
                pair.First.PublicationId == pair.Second.PublicationId && pair.First.BaseRevision == pair.Second.BaseRevision &&
                pair.First.TargetIds.SequenceEqual(pair.Second.TargetIds));

        Button? DraftEntry(Button dock) => PickerRows(dock).SingleOrDefault(button =>
            AutomationProperties.GetAutomationId(button) == $"SchoolEditDraftEntry-{fixture.Edit.DraftPublicationId}-{fixture.RoomId}");

        static Button? PendingEntry(Button dock, string requestId) => PickerRows(dock).SingleOrDefault(button =>
            AutomationProperties.GetAutomationId(button) == "SchoolEditPendingEntry-" + requestId);

        static IEnumerable<Button> PickerRows(Button dock) => FlyoutBase.GetAttachedFlyout(dock) is Flyout { Content: Control content }
            ? content.GetVisualDescendants().OfType<Button>().Where(button => AutomationProperties.GetAutomationId(button) is { } id &&
                (id.StartsWith("SchoolEditDraftEntry-", StringComparison.Ordinal) || id.StartsWith("SchoolEditPendingEntry-", StringComparison.Ordinal)))
            : [];
    }
}
