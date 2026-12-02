using Banjian.Core;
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
        await ReadOptionalMetadataAsync();
        await RejectMismatchedDateAsync();
        await ClassifyBindingFailureAsync();
        await ExpireNoticeWhileReceivingAsync();
        await KeepValidNoticeWithClockSkewAsync();
        await ExpireNoticeBetweenPagesAsync();
        await ReadTerminalRejectionAsync();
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
        string path = "/api/v2/classroom-screens/feed") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Get || request.RequestUri?.AbsolutePath != path)
                throw new InvalidOperationException("Unexpected request in the read-only board fixture.");
            return Task.FromResult(respond());
        }
    }
}
