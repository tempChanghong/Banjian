using System.Globalization;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Banjian;
using Banjian.Core;
using Banjian.Views;

internal static partial class DesktopChecks
{
    private sealed record ExpandedReceiptFixture(string Origin, string Cert, string SchoolCode, string LoginCode, string Pin,
        string Control, string RoomId, string CourseId, DateOnly Today,
        string[]? ExpectedWorkspaceIds, string[]? ExpectedAssignmentTitles, string? ExpectedUrgentTitle);

    private sealed record ReceiptProcessState(Guid RequestId, int SeedPid, int Posts, int Reads, string Origin, string CourseId, string Draft);

    [SupportedOSPlatform("windows")]
    private static int CheckReceiptProcess(string output, string fixturePath, bool seed)
    {
        output = Path.GetFullPath(output);
        fixturePath = Path.GetFullPath(fixturePath);
        Directory.CreateDirectory(output);
        var fixture = JsonSerializer.Deserialize<ExpandedReceiptFixture>(File.ReadAllText(fixturePath),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var origin = new Uri(fixture.Origin);
        if (!origin.IsLoopback || origin.Scheme != Uri.UriSchemeHttps ||
            fixture.ExpectedWorkspaceIds is not { Length: >= 21 } workspaceIds ||
            fixture.ExpectedAssignmentTitles is not { Length: > 2 } assignmentTitles ||
            fixture.ExpectedUrgentTitle is not { Length: > 0 } urgentTitle)
            throw new InvalidOperationException("Use the isolated HTTPS fixture started with --entry --expanded-board.");

        using var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(
            Path.GetFullPath(fixture.Cert, Path.GetDirectoryName(fixturePath)!)));
        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ServerCertificateCustomValidationCallback = (request, peer, _, _) => request.RequestUri?.IsLoopback == true &&
                peer is not null && peer.RawDataMemory.Span.SequenceEqual(certificate.RawDataMemory.Span)
        };
        using var http = new HttpClient(handler) { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(10) };
        var client = new SchoolNoticeClient(http);
        string profile = Path.Combine(output, "isolated-profile");
        string seedFile = Path.Combine(output, "seed.json");
        if (seed && (File.Exists(seedFile) || Directory.Exists(profile)))
            throw new InvalidOperationException("Start the seed process with a new evidence directory.");
        using var stop = new CancellationTokenSource();
        var checks = new List<string>();
        string? error = null;
        MainWindow? window = null;
        object? outcome = null;
        AppBuilder.Configure(() => new App { Profile = profile }).UseBoardDesktop().SetupWithoutStarting();
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                (window, var model) = await Open(profile, seed ? 1280 : 840, seed ? 720 : 600, BoardPresentation.Spread, client);
                if (seed)
                    outcome = await Seed(window, model);
                else
                    outcome = await Recover(window, model);
            }
            catch (Exception failure)
            {
                error = failure.ToString();
                Console.Error.WriteLine(error);
            }
            finally
            {
                window?.Close();
                File.WriteAllText(Path.Combine(output, seed ? "seed-result.json" : "result.json"), JsonSerializer.Serialize(new
                {
                    status = error is null ? "PASSED" : "FAILED", os = Environment.OSVersion.VersionString,
                    processId = Environment.ProcessId, checks, outcome, error
                }, new JsonSerializerOptions { WriteIndented = true }));
                stop.Cancel();
            }
        });
        Dispatcher.UIThread.MainLoop(stop.Token);
        return error is null ? 0 : 1;

        async Task<object> Seed(MainWindow board, BoardViewModel model)
        {
            var baseline = await Control("stats");
            await Invoke(Named<Button>(board, "DockNotices"));
            await Invoke(Named<Button>(board, "OpenNoticeConnection"));
            Named<TextBox>(board, "NoticeServer").Text = fixture.Origin;
            Named<TextBox>(board, "NoticeSchoolCode").Text = fixture.SchoolCode;
            Named<TextBox>(board, "NoticeLoginCode").Text = fixture.LoginCode;
            Named<TextBox>(board, "NoticePin").Text = fixture.Pin;
            await Invoke(Named<Button>(board, "ConnectNotices"));
            await WaitForNotice(() => model.ShowEntryAction);

            var session = new SchoolNoticeProfile(profile).Load()?.Session ??
                throw new InvalidOperationException("The real fixture login did not persist the classroom's isolated binding.");
            using var feedRequest = new HttpRequestMessage(HttpMethod.Get,
                "api/v2/classroom-screens/feed?limit=1&boardDate=" + fixture.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            feedRequest.Headers.Add("X-Classworks-Screen-Token", session.Token);
            using var response = await http.SendAsync(feedRequest);
            response.EnsureSuccessStatusCode();
            var feed = await response.Content.ReadFromJsonAsync<JsonElement>();
            var workspaceScope = feed.GetProperty("data").GetProperty("workspaceIds").EnumerateArray()
                .Select(value => value.GetString()!).ToHashSet(StringComparer.Ordinal);
            Require(workspaceScope.SetEquals(workspaceIds) &&
                    model.LiveChoices.Select(row => row.LiveChoice!.TargetId).ToHashSet(StringComparer.Ordinal).SetEquals(workspaceIds),
                "Authenticated read board and composer include all authorized workspaces", checks);
            await WaitForNotice(() => model.AllCards.Count == assignmentTitles.Length && model.Notices.Any(item => item.Title == urgentTitle));
            Require(model.AllCards.Select(card => card.Title).ToHashSet(StringComparer.Ordinal).SetEquals(assignmentTitles) &&
                    model.Notices.FirstOrDefault() is { Priority: "URGENT", Title: var topTitle } && topTitle == urgentTitle &&
                    model.Notices.All(item => item.Title != "隔壁班专属通知"),
                "The live board contains the administrative class, every seeded course assignment and the last group's urgent notice", checks);
            await Invoke(Named<Button>(board, "CloseNotices"));
            await Snapshot(board, output, "01-expanded-real-board.png");
            if (feed.GetProperty("data").TryGetProperty("banjianNoticeDelivery", out var delivery) && delivery.GetBoolean())
            {
                var notice = model.Notices.First();
                Require(board.RenderedSchoolNotices().Contains(notice),
                    "The urgent notice has actual visible text in the laid-out board", checks);
                var sent = new NoticeDelivery(notice.Id, notice.Revision, true);
                var accepted = await client.ReportNoticeDeliveryAsync(origin, session, [sent], default);
                Require(accepted is [var receipt] && receipt == sent,
                    "The native HTTPS delivery endpoint records display of the current notice revision", checks);
            }

            await Invoke(Named<Button>(board, "OpenEntry"));
            await Invoke(SubjectButton(board, "物理"));
            await Invoke(Target(board, "走班 · 物理走班 A 组"));
            string draft = "隔离联验作业 " + Guid.NewGuid().ToString("N");
            Named<TextBox>(board, "LiveAssignmentEditor").Text = draft;
            await Control("lose-physics-response");
            await Invoke(Named<Button>(board, "LivePublish"));
            await WaitForNotice(() => !model.HasLiveJob && model.LiveRecovery?.LiveOperation?.State == SchoolEntryState.Pending);
            Guid id = model.LiveRecovery!.LiveOperation!.RequestId;
            var stats = await Control("stats");
            int posts = Count(stats, "entryPosts");
            int reads = Count(stats, "receiptReads");
            Require(posts == Count(baseline, "entryPosts") + 1 && reads == Count(baseline, "receiptReads") &&
                    SavedOnlyAtOriginalTarget(stats, id, draft),
                "A single POST commits exactly one original row before its response is lost", checks);

            var removed = await Control("remove-original-target");
            Require(!removed.GetProperty("originalTargetLinked").GetBoolean() && SavedOnlyAtOriginalTarget(removed, id, draft),
                "Removing the course link changes authorization without deleting the original publication", checks);
            await Control("offline");
            File.WriteAllText(seedFile, JsonSerializer.Serialize(new ReceiptProcessState(
                id, Environment.ProcessId, posts, reads, fixture.Origin, fixture.CourseId, draft)));
            await Snapshot(board, output, "02-first-process-lost-response.png");
            return new { requestId = id, posts, reads, workspaces = workspaceScope.Count, assignments = assignmentTitles.Length };
        }

        async Task<object> Recover(MainWindow board, BoardViewModel model)
        {
            var prepared = JsonSerializer.Deserialize<ReceiptProcessState>(File.ReadAllText(seedFile))!;
            Require(prepared.SeedPid != Environment.ProcessId && prepared.Origin == fixture.Origin && prepared.CourseId == fixture.CourseId,
                "A distinct process reopened the original isolated profile and fixture", checks);
            await WaitForNotice(() => model.ShowEntryAction && model.RefreshNoticesCommand.CanExecute(null) && model.HasNoticeStatus);
            await Invoke(Named<Button>(board, "OpenEntry"));
            var offline = await Control("stats");
            Require(model.LiveRecovery?.LiveOperation is { State: SchoolEntryState.Pending } pending &&
                    pending.RequestId == prepared.RequestId && pending.Draft.Body == prepared.Draft &&
                    Count(offline, "entryPosts") == prepared.Posts && Count(offline, "receiptReads") == prepared.Reads,
                "Offline reopen restores the original pending ID and text with no HTTP receipt or submission attempt", checks);
            await Snapshot(board, output, "03-fresh-process-offline-pending.png");

            await Control("online");
            await WaitForNotice(() => model.RefreshNoticesCommand.CanExecute(null));
            model.RefreshNoticesCommand.Execute(null);
            await WaitForNotice(() => model.LiveChoices.Count > 0 &&
                model.LiveChoices.All(row => row.LiveChoice!.TargetId != fixture.CourseId));
            Require(model.LiveRecovery?.LiveOperation?.RequestId == prepared.RequestId &&
                    !model.LiveRecovery.MayRetry && !model.CanPublishLive,
                "The live composer sees that the original course no longer belongs to the classroom, while the original ID stays pending", checks);
            await Invoke(Named<Button>(board, "LiveVerifyReceipt"));
            await WaitForNotice(() => !model.HasLiveRecovery && !model.HasLiveJob &&
                (model.LiveSaveNotice.Contains("原编号已查回", StringComparison.Ordinal) ||
                 model.Feedback.Contains("原编号已查回", StringComparison.Ordinal)));
            var stats = await Control("stats");
            int readDelta = Count(stats, "receiptReads") - prepared.Reads;
            int postDelta = Count(stats, "entryPosts") - prepared.Posts;
            Require(readDelta == 1 && postDelta == 0 && SavedOnlyAtOriginalTarget(stats, prepared.RequestId, prepared.Draft) &&
                    !stats.GetProperty("originalTargetLinked").GetBoolean(),
                "Historical lookup converges through one GET, zero new POSTs, and one original PostgreSQL publication", checks);
            await Snapshot(board, output, "04-fresh-process-original-receipt.png");
            return new { priorPid = prepared.SeedPid, recoveryPid = Environment.ProcessId, requestId = prepared.RequestId,
                postDelta, readDelta, committedRows = UniqueRows(stats, prepared.RequestId).Length, oldTargetLinked = false };
        }

        async Task<JsonElement> Control(string operation)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/__fixture/" + operation);
            request.Headers.Add("X-Fixture-Key", fixture.Control);
            using var response = await http.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        bool SavedOnlyAtOriginalTarget(JsonElement stats, Guid id, string draft) =>
            UniqueRows(stats, id) is [var row] && row.GetProperty("content").GetString() == draft &&
            row.GetProperty("targets").EnumerateArray().ToArray() is [var target] &&
            target.GetProperty("workspaceId").GetString() == fixture.CourseId;

        static JsonElement[] UniqueRows(JsonElement stats, Guid id) => stats.GetProperty("writes").EnumerateArray()
            .Where(row => row.GetProperty("creationRequestId").GetString() == id.ToString("N")).ToArray();

        static int Count(JsonElement stats, string key) => stats.GetProperty(key).GetInt32();
    }
}
