using Banjian.Core;
using Banjian;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

internal static class SchoolReadChecks
{
    private static readonly Uri Origin = new("https://127.0.0.1/");
    private static readonly SchoolScreenSession Session = new("synthetic-session", "front", "school", "高二 4 班");
    private static readonly DateOnly BoardDate = new(2030, 11, 30);
    private static readonly DateTimeOffset ServerTime = new(2030, 11, 30, 8, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync()
    {
        CheckPreparationList();
        await ReadOptionalMetadataAsync();
        await ReadBoardAndPreparationsAsync();
        await RejectMismatchedDateAsync();
        await ClassifyBindingFailureAsync();
        await ExpireNoticeWhileReceivingAsync();
        await KeepValidNoticeWithClockSkewAsync();
        await ExpireNoticeBetweenPagesAsync();
        await CheckBoardVersionsAsync();
        await ReadTerminalRejectionAsync();
        await ReadPublicationHistoryAsync();
        await ReadRetryAfterAsync();
        await SchoolPublicationEditChecks.RunAsync();
    }

    private static void CheckPreparationList()
    {
        var snapshot = new SchoolBoardSnapshot(BoardDate, [], [], ServerTime, null) { IncludesPreparations = true };
        PreparationList Show(params SchoolPreparation[] records) =>
            PreparationList.Create(snapshot with { Preparations = records });
        var first = new SchoolPreparation("one", BoardDate, BoardDate, "数学", "", "下雨不用带直尺") { SingleWorkspaceId = "room" };
        var next = first with { PublicationId = "two", Subject = "物理" };
        var grouped = next with { CourseGroups = "实验 B 班" };
        var single = Show(grouped);
        Require(single.Context == "11月30日  物理（实验 B 班）" && single.Original == first.Items &&
                single.Detail.PreparationRows is [{ Course: "物理", Groups: "实验 B 班", Items: "下雨不用带直尺" }],
            "A single reminder preserves its group and the teacher's conditional text");
        var same = Show(first, next);
        Require(same.Original == first.Items && same.Label == "需带提醒 2 条" &&
                same.Detail.PreparationRows is [{ Day: "11月30日", Course: "数学" }, { Day: "", Course: "物理" }],
            "Same-scope identical reminders share a summary but keep both records under one date");
        foreach (var different in new[] { grouped, next with { Items = "直尺" }, next with { SingleWorkspaceId = "other" },
                     next with { SingleWorkspaceId = null }, next with { BoardDate = BoardDate.AddDays(-1) } })
        {
            var list = Show(first, different);
            Require(list.Original == "" && list.CountText == "有 2 条需带提醒" && list.DateRange == "11月30日",
                "Different content, course groups, dates of origin or screen targets never inherit the first reminder");
        }
        var across = Show(first, next with { Date = new(2031, 1, 2), BoardDate = BoardDate.AddDays(-1) });
        Require(across.DateRange == "2030年11月30日起" && across.Original == "" &&
                across.Detail.PreparationRows is [_, { Day: "2031年1月2日", Source: "来自2030年11月29日的作业" }],
            "Across years the list separates carrying days from source dates");
        var local = PreparationList.Create(snapshot with { IncludesPreparations = false });
        Require(local.Label == "本板需带提醒 0 条" && local.Detail.Body.Contains("本板暂无") &&
                Show().Detail.Body.Contains("暂无已发布") && Show().CountText == "",
            "Empty board-only and extended lists explain their scope without an empty summary");
    }

    private static async Task ReadBoardAndPreparationsAsync()
    {
        const string bring = """{"preparation":{"text":"直尺","date":"2030-12-01"}}""";
        string first = Assignment("first", bring).Replace("\"targets\": [", """
            "targets": [{"workspaceId":"group","workspace":{"type":"COURSE_GROUP","name":"实验 A 班"}},
                        {"workspaceId":"foreign","workspace":{"type":"COURSE_GROUP","name":"其他班"}},
            """);
        string Earlier(string id, string metadata) => Assignment(id, metadata)
            .Replace("\"boardDate\": \"2030-11-30\"", "\"boardDate\": \"2030-11-29\"");
        var items = new[] {
            first, Assignment("second", "{}"), Earlier("prior", bring),
            Earlier("past", bring.Replace("2030-12-01", "2030-11-29")),
            Earlier("later", bring).Replace("07:59:00", "08:01:00"),
            Earlier("different", bring).Replace("\"class\"", "\"other\"")
        };
        string legacy = BoardResponse(items).Replace("[\"class\"]", "[\"class\",\"group\"]");
        string response = legacy;
        using var http = new HttpClient(new ScriptedHandler(() => Json(HttpStatusCode.OK, response)));
        var client = new SchoolNoticeClient(http);
        Task<SchoolBoardSnapshot> Read() => client.ReadAsync(Origin, Session, BoardDate, CancellationToken.None);
        var board = await Read();
        Require(!board.IncludesPreparations && board.Preparations is [{ PublicationId: "first" }],
            "older servers only advertise dated preparations on the selected board");
        response = legacy.Replace("\"items\":", "\"includesPreparations\":true,\"total\":6,\"items\":");
        board = await Read();
        Require(board.Assignments.Length == 2 && board.Assignments.All(a => a.SubjectId == "math") &&
            board.Assignments.Single(a => a.Id == "first").CourseGroups == "实验 A 班" &&
            board.Assignments.Single(a => a.Id == "second").CourseGroups == "",
            "one publication across two targets is distinct from another publication of the same subject");
        var target = new SchoolEntryChoice("math", "数学", "group", "实验 A 班", true);
        var waiting = new LocalDisplay(target, new("math", "group", "复习本章", "", "", ""), 1,
            Guid.NewGuid(), Accepted: true) { PublicationId = "first" };
        Require(waiting.IsResolvedBy(board) && !(waiting with { PublicationId = "second" }).IsResolvedBy(board) &&
            !(waiting with { PublicationId = null }).IsResolvedBy(board) &&
            !(waiting with { Choice = target with { SubjectId = "physics" } }).IsResolvedBy(board),
            "matching requires the publication, subject and target, even without revision metadata");
        string complete = response;
        response = BoardResponse([Assignment("first", "{}").Replace("PUBLISHED", "WITHDRAWN")])
            .Replace("[\"class\"]", "[\"class\",\"group\"]");
        var withdrawn = await Read();
        Require(withdrawn.Assignments.Length == 0 && withdrawn.WithdrawnIds.Contains("first") &&
            waiting.IsResolvedBy(withdrawn) && waiting.IsResolvedBy(board with { WorkspaceIds = new HashSet<string> { "class" } }),
            "explicit withdrawal or a removed class takes precedence over waiting");
        Require(board.Preparations is [{ PublicationId: "prior", SingleWorkspaceId: "class" },
                { PublicationId: "first", CourseGroups: "实验 A 班", SingleWorkspaceId: null }],
            "cross-day list excludes expired, unpublished and out-of-scope materials without adding homework");
        string marker = Assignment("marker", """{"kind":"NO_HOMEWORK","version":1}""")
            .Replace("课堂作业", "今日无作业").Replace("复习本章", "本日该科目无作业。");
        string work = Assignment("task", """{"correctionReason":"第七题改为第八题"}""");
        response = BoardResponse([marker, work.Replace("\"class\"", "\"group\""),
            Assignment("later", "{}").Replace("07:59:00", "08:01:00")])
            .Replace("[\"class\"]", "[\"class\",\"group\"]");
        board = await Read();
        Require(board.Assignments.Length == 2 &&
            board.Assignments.Single(a => a.Id == "marker").NoHomework && board.Assignments.All(a => !a.ConflictingHomework) &&
            board.Assignments.Single(a => a.Id == "task").Correction == "第七题改为第八题",
            "different targets and future work do not conflict with no-homework, and corrections survive");
        response = BoardResponse([marker, work]);
        board = await Read();
        Require(board.Assignments.Length == 2 && board.Assignments.All(a => a.ConflictingHomework),
            "both records carry the warning when a matching assignment and no-homework marker are separated");
        response = BoardResponse([marker.Replace("\"version\":1", "\"version\":2")]);
        Require(!(await Read()).Assignments.Single().NoHomework,
            "matching prose alone cannot create a no-homework marker");
        foreach (var partial in new[] {
            complete.Replace("\"total\":6", "\"total\":7"),
            complete.Replace("\"includesPreparations\":true", "\"includesPreparations\":\"true\"")
        })
        {
            response = partial;
            try { await Read(); }
            catch (InvalidDataException) { continue; }
            throw new InvalidOperationException("a truncated or malformed board must not be applied");
        }
    }

    private static async Task ReadRetryAfterAsync()
    {
        using var http = new HttpClient(new ScriptedHandler(() =>
        {
            HttpResponseMessage response = Json(HttpStatusCode.TooManyRequests, """{"success":false,"code":"RATE_LIMITED"}""");
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
            return response;
        }));
        try
        {
            await new SchoolNoticeClient(http).ReadAsync(Origin, Session, BoardDate, CancellationToken.None);
        }
        catch (SchoolNoticeException error)
        {
            Require(error.Status == HttpStatusCode.TooManyRequests && error.RetryAfter == TimeSpan.FromSeconds(60),
                "a delta-seconds Retry-After is captured once as a cooldown duration");
            return;
        }
        throw new InvalidOperationException("a 429 response must surface its Retry-After cooldown");
    }

    private static async Task ReadTerminalRejectionAsync()
    {
        var original = new SchoolEntryOperation(Guid.NewGuid(),
            new("math", "class", "完成第 8 题", "", "", ""),
            new("math", "数学", "class", "高二 4 班", false), SchoolEntryState.Pending);
        var scope = new SchoolEntryScope(Origin.AbsoluteUri, "school", "term", "front", "class", BoardDate);
        var data = new Dictionary<string, object>
        {
            ["bindingId"] = "front", ["schoolId"] = "school", ["termId"] = "term",
            ["administrativeClassId"] = "class", ["boardDate"] = "2030-11-30", ["subjectId"] = "math",
            ["targetWorkspaceId"] = "class", ["rejectionCode"] = "DUPLICATE_ASSIGNMENT_SUSPECTED",
            ["clientRequestId"] = original.RequestId.ToString("N")
        };
        using var http = new HttpClient(new ScriptedHandler(() =>
            Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { success = true, data })),
            $"/api/v2/classroom-screens/publication-requests/{original.RequestId:N}"));
        var client = new SchoolNoticeClient(http);
        var terminal = await client.FindEntryAsync(Origin, Session, original.RequestId, CancellationToken.None);
        Require(terminal is { IsRejected: true } && terminal.Matches(scope, original) &&
            !terminal.Matches(scope with { Date = BoardDate.AddDays(1) }, original),
            "terminal refusal settles only the original school, binding, date and target");

        data.Add("publicationId", "unrelated");
        data.Add("acceptedRevision", 1);
        var contradictory = await client.FindEntryAsync(Origin, Session, original.RequestId, CancellationToken.None);
        Require(contradictory is { IsRejected: false } && !contradictory.Matches(scope, original),
            "a contradictory saved and refused receipt cannot settle the pending operation");
    }

    private static async Task ReadOptionalMetadataAsync()
    {
        string malformed = Assignment("legacy-assignment", """
            {"kind": 42, "optionalContent": true, "preparation": {"text": "带直尺", "date": "无效日期"}, "submission": "交到讲台"}
            """);
        string valid = Assignment("regular-assignment", """
            {"kind": "HOMEWORK", "optionalContent": "选做第九题", "preparation": {"text": "带练习册", "date": "2030-12-01"}, "submission": "交给课代表"}
            """);
        string notice = Notice("urgent-notice", ServerTime.AddMinutes(-1), expiresAt: null);
        using var http = new HttpClient(new ScriptedHandler(() => Json(HttpStatusCode.OK, BoardResponse([malformed, valid, notice]))));
        var client = new SchoolNoticeClient(http);
        SchoolBoardSnapshot result = await client.ReadAsync(Origin, Session, BoardDate, CancellationToken.None);
        SchoolAssignment legacy = result.Assignments.Single(item => item.Id == "legacy-assignment");
        SchoolAssignment regular = result.Assignments.Single(item => item.Id == "regular-assignment");
        Require(result.Notices.Single().Id == "urgent-notice" && result.Assignments.Length == 2 &&
            legacy.Content == "复习本章" && legacy.Optional == "" && legacy.Bring == "带直尺" &&
            legacy.BringDate is null && legacy.Submission == "交到讲台" &&
            regular.Optional == "选做第九题" && regular.Bring == "带练习册" &&
            regular.BringDate == new DateOnly(2030, 12, 1) && regular.Submission == "交给课代表",
            "malformed optional metadata preserves the homework, neighboring assignment and urgent notice");
        Require(legacy.Publication is null && regular.Publication is null,
            "a legacy feed keeps its assignments usable without guessing a publication revision");
    }

    private static async Task ReadPublicationHistoryAsync()
    {
        string assignment = Assignment("published-work", "{}").Replace("\"type\": \"ASSIGNMENT\",",
            "\"type\": \"ASSIGNMENT\", \"revision\": 6,", StringComparison.Ordinal)
            .Replace("\"targets\": [{", "\"targets\": [{ \"workspaceId\": \"outside\" }, {", StringComparison.Ordinal);
        using var feedHttp = new HttpClient(new ScriptedHandler(() => Json(HttpStatusCode.OK, BoardResponse([assignment]))));
        var feedClient = new SchoolNoticeClient(feedHttp);
        SchoolBoardSnapshot board = await feedClient.ReadAsync(Origin, Session, BoardDate, CancellationToken.None);
        var identity = board.Assignments.Single().Publication ?? throw new InvalidOperationException("No scoped history identity.");
        Require(identity.Origin == Origin && identity.Revision == 6 && identity.BoardDate == BoardDate &&
            identity.BindingId == Session.BindingId && identity.SchoolId == Session.SchoolId && identity.WorkspaceIds.SequenceEqual(["class"]),
            "a history identity captures only currently visible feed targets, date, origin and screen");
        SchoolBoardSnapshot nextBoard = await feedClient.ReadAsync(Origin, Session, BoardDate, CancellationToken.None);
        Require(board.Assignments.Single() == nextBoard.Assignments.Single(),
            "an unchanged publication stays value-equal across real feed refresh parsing");

        const string currentPath = "/api/v2/classroom-screens/publications/published-work";
        var currentData = new
        {
            id = identity.PublicationId, type = "ASSIGNMENT", status = "PUBLISHED", revision = 7,
            boardDate = "2030-11-30T00:00:00.000Z", subjectId = "math", title = "作业", content = "当前正文",
            updatedAt = ServerTime, dueAt = ServerTime.AddHours(1), latestActorType = "CLASSROOM_SCREEN",
            latestScreenBinding = new { name = "本班大屏" }, targets = new[] { new { workspaceId = "outside" }, new { workspaceId = "class" } },
            contentJson = new { optionalContent = "选做", preparation = new { text = "直尺", date = "2030-12-01" }, submission = "课堂交" },
        };
        using var currentHttp = new HttpClient(new ScriptedHandler(() => Envelope(currentData), currentPath));
        var currentClient = new SchoolNoticeClient(currentHttp);
        var current = await currentClient.ReadPublicationCurrentAsync(Origin, Session, identity, CancellationToken.None);
        Require(current is { Revision: 7, Content: "当前正文", Optional: "选做", Bring: "直尺", Submission: "课堂交", Actor: "本班大屏" } &&
            current.BringDate == new DateOnly(2030, 12, 1), "current publication is authenticated and preserves board content and carry metadata");
        await ExpectInvalid(() => currentClient.ReadPublicationCurrentAsync(Origin, Session with { BindingId = "rear" }, identity, CancellationToken.None),
            "a different screen cannot open the captured publication identity");
        await ExpectInvalid(() => currentClient.ReadPublicationCurrentAsync(new Uri("https://localhost/"), Session, identity, CancellationToken.None),
            "a different origin cannot open the captured publication identity");
        await ExpectInvalid(() => currentClient.ReadPublicationCurrentAsync(Origin, Session, identity with { BoardDate = BoardDate.AddDays(1) }, CancellationToken.None),
            "the current response cannot move the original board date");
        await ExpectInvalid(() => currentClient.ReadPublicationCurrentAsync(Origin, Session, identity with { WorkspaceIds = ["other"] }, CancellationToken.None),
            "the current response cannot move the original visible class");

        object Revision(int revision, string target, string date = "2030-11-30", bool purged = false, string id = "published-work") => new
        {
            publicationId = id, revision, action = "UPDATED", actorType = "ACCOUNT", editor = new { name = "老师" }, createdAt = ServerTime,
            snapshot = new { type = "ASSIGNMENT", status = "PUBLISHED", subjectId = "math", boardDate = date,
                content = "历史正文", targetWorkspaceIds = new [] { target }, purged }
        };
        using var historyHttp = new HttpClient(new ScriptedHandler(() => Envelope(new
        {
            items = new[] { Revision(6, "class"), Revision(5, "outside"), Revision(4, "class", date: "2030-11-29"), Revision(3, "class", purged: true) },
            nextBeforeRevision = 2
        }), currentPath + "/revisions", "?limit=20&beforeRevision=7"));
        var history = await new SchoolNoticeClient(historyHttp).ReadPublicationHistoryAsync(Origin, Session, identity, 7, CancellationToken.None);
        Require(history.NextBeforeRevision == 2 && history.Items is [
                { Revision: 6, Content: "历史正文", Actor: "老师", IsPurged: false },
                { Revision: 3, Content.Length: 0, IsPurged: true }],
            "history excludes other date or targets, retains an authorized purged marker and keeps the scan cursor");

        using var emptyHttp = new HttpClient(new ScriptedHandler(() => Envelope(new { items = Array.Empty<object>(), nextBeforeRevision = 1 }),
            currentPath + "/revisions", "?limit=20&beforeRevision=2"));
        var empty = await new SchoolNoticeClient(emptyHttp).ReadPublicationHistoryAsync(Origin, Session, identity, 2, CancellationToken.None);
        Require(empty.Items.Length == 0 && empty.NextBeforeRevision == 1, "an authorization-filtered empty history page can still advance");

        using var badHttp = new HttpClient(new ScriptedHandler(() => Envelope(new { items = new[] { Revision(6, "class", id: "unrelated") }, nextBeforeRevision = 4 }),
            currentPath + "/revisions", "?limit=20&beforeRevision=7"));
        await ExpectInvalid(() => new SchoolNoticeClient(badHttp).ReadPublicationHistoryAsync(Origin, Session, identity, 7, CancellationToken.None),
            "history rejects a response belonging to another publication");
        using var staleCursorHttp = new HttpClient(new ScriptedHandler(() => Envelope(new { items = Array.Empty<object>(), nextBeforeRevision = 7 }),
            currentPath + "/revisions", "?limit=20&beforeRevision=7"));
        await ExpectInvalid(() => new SchoolNoticeClient(staleCursorHttp).ReadPublicationHistoryAsync(Origin, Session, identity, 7, CancellationToken.None),
            "history rejects a cursor that does not advance");

        static HttpResponseMessage Envelope(object data) => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { success = true, data }));
        static async Task ExpectInvalid(Func<Task> read, string check)
        {
            try { await read(); }
            catch (InvalidDataException) { Require(true, check); return; }
            Require(false, check);
        }
    }

    private static async Task RejectMismatchedDateAsync()
    {
        using var http = new HttpClient(new ScriptedHandler(() => Json(HttpStatusCode.OK, BoardResponse([], BoardDate.AddDays(-1)))));
        var client = new SchoolNoticeClient(http);
        try
        {
            await client.ReadAsync(Origin, Session, BoardDate, CancellationToken.None);
        }
        catch (InvalidDataException)
        {
            Console.WriteLine("PASS a mismatched board date still rejects the entire snapshot");
            return;
        }

        throw new InvalidOperationException("a mismatched board date must reject the entire snapshot");
    }

    private static async Task ClassifyBindingFailureAsync()
    {
        foreach (HttpStatusCode status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
        {
            await RequireBindingFailureAsync(() => new(status)
            {
                Content = new StringContent("<html><title>Gateway</title></html>", Encoding.UTF8, "text/html")
            }, revoked: false, "a temporary HTML " + (int)status + " never revokes the saved binding");
        }

        await RequireBindingFailureAsync(() => Json(HttpStatusCode.Unauthorized, """{"code":"SCREEN_TOKEN_INVALID"}"""),
            revoked: false, "an unrecognized gateway JSON shape never proves binding revocation");
        await RequireBindingFailureAsync(() => Json(HttpStatusCode.Forbidden, """{"success":false,"code":"SCREEN_TOKEN_INVALID"}"""),
            revoked: false, "a mismatched HTTP status cannot prove binding revocation");
        await RequireBindingFailureAsync(() => Json(HttpStatusCode.Unauthorized, """{"success":false,"code":"SCREEN_TOKEN_INVALID"}"""),
            revoked: true, "a canonical 401 invalid-token reply proves binding revocation");
        await RequireBindingFailureAsync(() => Json(HttpStatusCode.Conflict, """{"success":false,"code":"SCREEN_BINDING_INACTIVE"}"""),
            revoked: true, "a canonical 409 inactive-binding reply marks the binding revoked");
    }

    private static async Task RequireBindingFailureAsync(Func<HttpResponseMessage> response, bool revoked, string description)
    {
        using var http = new HttpClient(new ScriptedHandler(response));
        var client = new SchoolNoticeClient(http);
        try
        {
            await client.ReadAsync(Origin, Session, BoardDate, CancellationToken.None);
        }
        catch (SchoolNoticeException error)
        {
            Require(error.IsBindingRevoked == revoked, description);
            return;
        }

        throw new InvalidOperationException(description + ": failed response was accepted.");
    }

    private static async Task ExpireNoticeWhileReceivingAsync()
    {
        var clock = new ManualTimeProvider(ServerTime);
        string[] entries =
        [
            Notice("expires-in-transit", ServerTime.AddMinutes(-1), ServerTime.AddSeconds(10)),
            Notice("expires-at-receipt", ServerTime.AddMinutes(-1), ServerTime.AddSeconds(15)),
            Notice("still-current", ServerTime.AddMinutes(-1), ServerTime.AddSeconds(40)),
            Notice("no-expiry", ServerTime.AddMinutes(-1), expiresAt: null)
        ];
        using var http = new HttpClient(new ScriptedHandler(() =>
        {
            clock.Advance(TimeSpan.FromSeconds(15));
            return Json(HttpStatusCode.OK, BoardResponse(entries));
        }));
        var client = new SchoolNoticeClient(http, clock);
        SchoolBoardSnapshot result = await client.ReadAsync(Origin, Session, BoardDate, CancellationToken.None);
        Require(result.ObservedAt == ServerTime.AddSeconds(15) &&
            result.Notices.Select(notice => notice.Id).Order().SequenceEqual(["no-expiry", "still-current"]),
            "notices expired while the response is in transit are left off the board, including the exact expiry boundary");
    }

    private static async Task KeepValidNoticeWithClockSkewAsync()
    {
        var clock = new ManualTimeProvider(ServerTime.AddMinutes(5));
        string notice = Notice("still-current", ServerTime.AddMinutes(-1), ServerTime.AddSeconds(40));
        using var http = new HttpClient(new ScriptedHandler(() => Json(HttpStatusCode.OK, BoardResponse([notice]))));
        var client = new SchoolNoticeClient(http, clock);
        SchoolBoardSnapshot result = await client.ReadAsync(Origin, Session, BoardDate, CancellationToken.None);
        Require(result.Notices.Single().Id == "still-current",
            "an initially fast local clock does not hide a notice that the school clock still considers valid");

    }

    private static async Task ExpireNoticeBetweenPagesAsync()
    {
        var clock = new ManualTimeProvider(ServerTime.AddMinutes(5));
        string[] firstPage = Enumerable.Range(1, 99)
            .Select(index => Notice("notice-" + index, ServerTime.AddMinutes(-1), expiresAt: null))
            .Append(Notice("first-page-expiry", ServerTime.AddMinutes(-1), ServerTime.AddSeconds(40))).ToArray();
        int requests = 0;
        using var http = new HttpClient(new ScriptedHandler(() =>
        {
            if (++requests == 1)
                return Json(HttpStatusCode.OK, BoardResponse(firstPage, nextAfterId: "first-page-expiry"));

            clock.Advance(TimeSpan.FromSeconds(45));
            return Json(HttpStatusCode.OK, BoardResponse([Notice("second-page-current", ServerTime.AddMinutes(-1), expiresAt: null)]));
        }));
        var client = new SchoolNoticeClient(http, clock);
        SchoolBoardSnapshot result = await client.ReadAsync(Origin, Session, BoardDate, CancellationToken.None);
        Require(requests == 2 && result.Notices.Length == 100 && result.Notices.Any(notice => notice.Id == "second-page-current") &&
            result.Notices.All(notice => notice.Id != "first-page-expiry"),
            "an older later page cannot keep an expired first-page notice when the local clock is skewed");
    }

    private static async Task CheckBoardVersionsAsync()
    {
        foreach (var scenario in new[] { "stable-retry", "unstable", "lost-version", "too-many" })
        {
            int calls = 0;
            using var http = new HttpClient(new ScriptedHandler(() =>
            {
                int n = ++calls;
                bool full = n % 2 == 1 || scenario == "too-many";
                string[] rows = Enumerable.Range(1, full ? 100 : 1).Select(i => Assignment($"p{n}-{i}", "{}")).ToArray();
                var body = BoardResponse(rows, nextAfterId: full ? $"p{n}-100" : null);
                char version = scenario == "too-many" || n == 1 || scenario == "unstable" && full ? 'a' : 'b';
                if (scenario != "lost-version" || full)
                    body = body.Replace("\"nextTransitionAt\": null", $"\"pageVersion\":\"{new string(version, 64)}\"");
                return Json(HttpStatusCode.OK, body);
            }));
            try
            {
                var board = await new SchoolNoticeClient(http).ReadAsync(Origin, Session, BoardDate, default);
                Require(scenario == "stable-retry" && calls == 4 && board.Assignments.Length == 101 &&
                    board.Assignments.All(a => a.Id.StartsWith("p3-") || a.Id == "p4-1"),
                    "changed board version discards all earlier pages and restarts once");
            }
            catch (InvalidDataException) when (scenario != "stable-retry")
            {
                Require(calls == (scenario == "too-many" ? 20 : 4), $"reject incomplete board with bounded requests: {scenario}");
            }
        }
    }

    private static string BoardResponse(string[] entries, DateOnly? date = null, string? nextAfterId = null) => $$"""
        {
          "success": true,
          "data": {
            "boardDate": "{{(date ?? BoardDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}}",
            "workspaceIds": ["class"],
            "generatedAt": "{{ServerTime.ToString("O", CultureInfo.InvariantCulture)}}",
            "nextTransitionAt": null,
            "nextAfterId": {{System.Text.Json.JsonSerializer.Serialize(nextAfterId)}},
            "items": [{{string.Join(",", entries)}}]
          }
        }
        """;

    private static string Assignment(string id, string metadata) => $$"""
        {
          "id": "{{id}}", "type": "ASSIGNMENT", "status": "PUBLISHED", "boardDate": "2030-11-30",
          "title": "课堂作业", "content": "复习本章", "publishAt": "2030-11-30T07:59:00Z",
          "subject": { "id": "math", "name": "数学" },
          "targets": [{ "workspaceId": "class", "workspace": { "name": "高二 4 班", "type": "ADMIN_CLASS" } }],
          "contentJson": {{metadata}}
        }
        """;

    private static string Notice(string id, DateTimeOffset publishAt, DateTimeOffset? expiresAt) => $$"""
        {
          "id": "{{id}}", "type": "NOTICE", "status": "PUBLISHED", "revision": 1,
          "title": "合成紧急通知", "content": "按时上课", "priority": "URGENT",
          "publishAt": "{{publishAt.ToString("O", CultureInfo.InvariantCulture)}}",
          "expiresAt": {{(expiresAt is { } expires ? $"\"{expires.ToString("O", CultureInfo.InvariantCulture)}\"" : "null")}},
          "targets": [{ "workspaceId": "class", "workspace": { "name": "高二 4 班" } }]
        }
        """;

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => utcNow;
        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan elapsed)
        {
            utcNow += elapsed;
            _timestamp += elapsed.Ticks;
        }
    }

    private sealed class ScriptedHandler(Func<HttpResponseMessage> respond,
        string path = "/api/v2/classroom-screens/feed", string? query = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Headers.UserAgent.ToString() != "Banjian" || request.Headers.Contains("Origin") ||
                request.Headers.Any(h => h.Key.StartsWith("Sec-Fetch-", StringComparison.OrdinalIgnoreCase)) ||
                request.Method != HttpMethod.Get || request.RequestUri?.AbsolutePath != path ||
                (query is not null && request.RequestUri.Query != query) ||
                !request.Headers.TryGetValues("X-Classworks-Screen-Token", out var tokens) || !tokens.SequenceEqual([Session.Token]))
                throw new InvalidOperationException("Unexpected request in the read-only board fixture.");
            return Task.FromResult(respond());
        }
    }
}
