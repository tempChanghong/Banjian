using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private static int CheckEntryReceiptScope(string output)
    {
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);
        AppBuilder.Configure(() => new App { Profile = output }).UsePlatformDetect().SetupWithoutStarting();
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        string? error = null;
        MainWindow? window = null;

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await CheckRenamedDestination();
                await CheckRemovedDestination();
                await CheckRejectedAfterRebinding();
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
            await RefreshTargets(model, () => model.LiveChoices.Any(row =>
                row.LiveChoice is { Subject: "数学课", Target: "试验班（新名称）" }));
            Require(model.LiveRecovery?.MayRetry == true && model.LiveRecovery.LiveOperation?.RequestId == original.RequestId,
                "A fresh renamed target still offers the original-number retry", checks);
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
            AssertRecoveryUI(board, model, restoredRetry, "确认后按原编号和原去向发送");
            await Snapshot(board, output, "02-retry-after-target-restored.png");
            await Invoke(restoredRetry);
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
                    pending == original.RequestId && model.CanEditLiveDraft && !model.CanPublishLive,
                "Ordinary 404 preserves the pending number after its destination is removed", checks);

            Require(model.LiveRecovery is { MayRetry: false } && !model.RetryLiveCommand.CanExecute(model.LiveRecovery) &&
                    Named<Button>(board, "LiveVerifyReceipt").IsEffectivelyEnabled &&
                    !board.GetVisualDescendants().OfType<Button>().Any(button => button.IsEffectivelyVisible &&
                        AutomationProperties.GetAutomationId(button) == "LiveRetryOperation"),
                "The original lookup remains available but retry is hidden and disabled for an invalid destination", checks);
            AssertRecoveryUI(board, model, Named<Button>(board, "LiveVerifyReceipt"), "原去向已失效");
            await Snapshot(board, output, "01-missing-historical-receipt.png");
            model.RetryLiveCommand.Execute(model.LiveRecovery);
            model.RetryLiveCommand.Execute(model.LiveRecovery);
            await WaitForNotice(() => !model.HasLiveJob);
            Require(feed.Attempts.Length == 1 && ReadWorkspace(profile, original.Scope).Results.Single() is
                    { RequestId: var retained, State: SchoolEntryState.Pending } && retained == original.RequestId,
                "A removed destination cannot produce a POST, a new request number or a new publication", checks);

            feed.Receipt = EntryReceiptOutcome.WrongBinding;
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            Require(model.LiveRecovery?.LiveOperation is { RequestId: var mismatch, State: SchoolEntryState.Pending } &&
                    mismatch == original.RequestId && !model.CanPublishLive,
                "A well-formed original-number reply with a different binding cannot settle the pending request", checks);

            feed.Receipt = EntryReceiptOutcome.Accepted;
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            await WaitForNotice(() => !model.HasLiveJob && !model.HasLiveRecovery);
            var settled = ReadWorkspace(profile, original.Scope);
            Require(settled.Results.Single() is
                        { RequestId: var accepted, State: SchoolEntryState.Saved, Recovered: true } && accepted == original.RequestId &&
                    model.EntryOpen && model.CanPublishLive && model.EditorText == "核对旧作业时录入的语文草稿" &&
                    settled.Drafts.Single().SubjectId == "chinese" && feed.Attempts.Length == 1 &&
                    feed.ReceiptRequests.SequenceEqual([original.RequestId, original.RequestId, original.RequestId]),
                "A matching historical success resolves the old number without a POST and unlocks the intact second draft", checks);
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
            Require(model.CanEditLiveDraft && !model.CanPublishLive && model.EditorText == draft,
                "An unrelated same-day draft remains editable while the original number is pending", checks);
        }

        async Task Rebind(MainWindow board, BoardViewModel model, string login, string className)
        {
            await Invoke(Named<Button>(board, "LiveCloseEditor"));
            await Invoke(Named<Button>(board, "DockNotices"));
            await Invoke(Named<Button>(board, "OpenNoticeConnection"));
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

    private enum EntryReceiptOutcome { Missing, WrongBinding, Accepted, Rejected }

    private sealed record EntryReceiptPost(Guid RequestId, string Binding, string Date, string Subject, string Target, string Body);

    private sealed class EntryReceiptFeed : HttpMessageHandler
    {
        internal const string Origin = "https://127.0.0.1/";
        private readonly ConcurrentQueue<EntryReceiptPost> _attempts = new();
        private readonly ConcurrentQueue<Guid> _receiptRequests = new();
        internal EntryReceiptPost[] Attempts => _attempts.ToArray();
        internal Guid[] ReceiptRequests => _receiptRequests.ToArray();
        internal string MathName { get; set; } = "数学";
        internal string RoomName { get; set; } = "试验班";
        internal bool MathRemoved { get; set; }
        internal bool LosePostResponse { get; set; } = true;
        internal EntryReceiptOutcome Receipt { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string screen = "/api/v2/classroom-screens/";
            var uri = request.RequestUri!;
            string path = uri.AbsolutePath;
            string binding = request.Headers.TryGetValues("X-Classworks-Screen-Token", out var headers)
                ? headers.Single()["token-".Length..] : "original";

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
                if (LosePostResponse) throw new HttpRequestException("The synthetic POST response was lost.");
                return Success(new { creationRequestId = id.ToString("N"), creationScreenBindingId = binding });
            }

            if (path.StartsWith(screen + "publication-requests/", StringComparison.Ordinal))
            {
                var id = Guid.ParseExact(path[(screen + "publication-requests/").Length..], "N");
                _receiptRequests.Enqueue(id);
                var original = Attempts.SingleOrDefault(post => post.RequestId == id && post.Binding == binding);
                if (original is null || Receipt == EntryReceiptOutcome.Missing)
                    return new(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { success = false,
                        code = "SCREEN_PUBLICATION_RECEIPT_NOT_FOUND" }) };
                bool rejected = Receipt == EntryReceiptOutcome.Rejected;
                return Success(new SchoolEntryReceipt(id.ToString("N"), rejected ? null : "stored-assignment",
                    Receipt == EntryReceiptOutcome.WrongBinding ? "other" : binding, "school", "term", "room",
                    original.Date, original.Subject, original.Target, rejected ? 0 : 1)
                    { RejectionCode = rejected ? "DUPLICATE_ASSIGNMENT_SUSPECTED" : null });
            }

            object data = path switch
            {
                screen + "session" => new
                {
                    publicationReceiptLookup = true,
                    publicationTerminalRejection = true,
                    binding = new { schoolId = "school", id = binding, administrativeClassId = "room",
                        administrativeClass = new { termId = "term" }, credentialVersion = 1 },
                    workspaces = new[] { new { termId = "term", id = "room", name = RoomName, type = "ADMIN_CLASS",
                        subjectRules = (MathRemoved ? new[] { "chinese" } : ["math", "chinese"]).Select(subjectId =>
                            new { deliveryMode = "ADMIN_CLASS", subjectId }) } }
                },
                "/api/v2/catalog/subjects" => new[] { new { id = "math", name = MathName }, new { id = "chinese", name = "语文" } },
                screen + "feed" => new
                {
                    boardDate = System.Web.HttpUtility.ParseQueryString(uri.Query)["boardDate"],
                    generatedAt = DateTimeOffset.UtcNow, workspaceIds = new[] { "room" },
                    nextAfterId = (string?)null, items = Array.Empty<object>()
                },
                _ => throw new InvalidOperationException($"Unexpected request in the original receipt fixture: {path}")
            };
            return Success(data);
        }

        private static HttpResponseMessage Success(object data) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(new { success = true, data }) };
    }
}
