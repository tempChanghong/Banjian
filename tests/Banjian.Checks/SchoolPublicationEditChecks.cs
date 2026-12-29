using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Banjian.Core;

internal static class SchoolPublicationEditChecks
{
    private static readonly Uri Origin = new("https://127.0.0.1/");
    private static readonly SchoolScreenSession Session = new("synthetic-session", "front", "school", "高二 4 班");
    private static readonly DateOnly BoardDate = new(2030, 11, 30);
    private const string ScreenPath = "/api/v2/classroom-screens/";
    private const string OriginalId = "original-publication";
    private const string ForkId = "class-local-publication";
    private const string Workspace = "physics-a";
    private const string AssignmentPath = ScreenPath + "publications/" + OriginalId;
    private const string LookupPath = ScreenPath + "publication-edit-requests/";
    private static readonly object QuickDeadlinesPayload = new object[]
    {
        new { label = "今晚 21:15", time = "21:15", dayOffset = 0 },
        new { label = "下周三 7:30", time = "07:30", dateRule = "next-weekday", weekday = 3 },
    };
    private static readonly HomeworkQuickDeadline[] ExpectedQuickDeadlines =
    [
        new("今晚 21:15", "21:15", DayOffset: 0),
        new("下周三 7:30", "07:30", DateRule: "next-weekday", Weekday: 3),
    ];

    public static async Task RunAsync()
    {
        int writes = 0, lookups = 0;
        bool lostReply = true, noHomework = false;
        var currentDate = BoardDate;
        Guid entryRequestId = Guid.NewGuid(), emptyDueRequestId = Guid.NewGuid();
        var entryPayloads = new List<string>();
        Func<HttpResponseMessage> response = () => throw new InvalidOperationException("No edit expected before preparation.");
        SchoolPublicationEditOperation? frozen = null;
        using var http = new HttpClient(new Scripted(async (request, cancellation) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == ScreenPath + "session") return SessionReply(editCapability: true);
            if (path == "/api/v2/catalog/subjects") return SubjectReply();
            if (path == AssignmentPath && request.Method == HttpMethod.Get) return CurrentReply(noHomework, currentDate);

            Check(request.RequestUri.GetLeftPart(UriPartial.Authority) == Origin.GetLeftPart(UriPartial.Authority) &&
                request.Headers.GetValues("X-Classworks-Screen-Token").Single() == Session.Token,
                "edit and original number use the original HTTPS origin and classroom credential");
            if (path == ScreenPath + "publications" && request.Method == HttpMethod.Post)
            {
                string payload = await request.Content!.ReadAsStringAsync(cancellation);
                entryPayloads.Add(payload);
                using var entry = JsonDocument.Parse(payload);
                string requestId = entry.RootElement.GetProperty("clientRequestId").GetString()!;
                return Envelope(new { creationRequestId = requestId, creationScreenBindingId = Session.BindingId });
            }
            if (path == AssignmentPath && request.Method == HttpMethod.Patch)
            {
                writes++;
                Check(request.Headers.IfMatch.Single().Tag == "\"6\"", "edit PATCH carries the verified current revision in If-Match");
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellation));
                var payload = body.RootElement;
                bool titleMatches = frozen!.ClearNoHomeworkTitle
                    ? payload.GetProperty("title").GetString() == "" : !payload.TryGetProperty("title", out _);
                bool dueAtMatches = frozen!.IncludeDueAt
                    ? payload.TryGetProperty("dueAt", out var dueAtValue) &&
                        (frozen.DueAt is null ? dueAtValue.ValueKind == JsonValueKind.Null : dueAtValue.GetString() == frozen.DueAt)
                    : !payload.TryGetProperty("dueAt", out _);
                Check(payload.GetProperty("clientRequestId").GetString() == frozen!.RequestId.ToString("N") &&
                    payload.GetProperty("targetWorkspaceIds").EnumerateArray().Select(value => value.GetString()).SequenceEqual([Workspace]) &&
                    payload.GetProperty("subjectId").GetString() == "physics" && payload.GetProperty("boardDate").GetString() == "2030-11-30" &&
                    payload.GetProperty("content").GetString() == frozen.Content && titleMatches && dueAtMatches &&
                    JsonElement.DeepEquals(payload.GetProperty("contentJson"), frozen.ContentJson),
                    "edit PATCH keeps the original number, date, exact target and explicit deadline while leaving untouched metadata intact");
                if (lostReply) throw new HttpRequestException("isolated transport dropped the accepted response");
                return response();
            }
            if (request.Method == HttpMethod.Get && path == LookupPath + frozen?.RequestId.ToString("N"))
            {
                lookups++;
                Check(request.Content is null && request.Headers.IfMatch.Count == 0, "original edit receipt uses an independent read-only request");
                return response();
            }
            throw new InvalidOperationException("Unexpected edit fixture request: " + path);
        }));
        var client = new SchoolNoticeClient(http);
        var context = await client.ReadEntryContextAsync(Origin, Session, CancellationToken.None);
        await CheckTrashPages();
        Check(context.QuickDeadlines.SequenceEqual(ExpectedQuickDeadlines),
            "/session reads homeworkSettings.quickDeadlines through the shared sanitizer");

        var entryChoice = new SchoolEntryChoice("physics", "物理", Workspace, "物理 A 组", true);
        var entryOperation = new SchoolEntryOperation(entryRequestId,
            new SchoolEntryDraft("physics", Workspace, "带截止时间的作业", "", "", "", "2030-12-01T07:30:00+08:00"),
            entryChoice, SchoolEntryState.Unsent);
        var emptyDueOperation = entryOperation with
        {
            RequestId = emptyDueRequestId,
            Draft = entryOperation.Draft with { Body = "没有截止时间的作业", DueAt = "" },
        };
        var entryScope = context.Scope(Origin, BoardDate);
        await client.SubmitEntryAsync(Origin, Session, entryScope, entryOperation, CancellationToken.None);
        await client.SubmitEntryAsync(Origin, Session, entryScope, emptyDueOperation, CancellationToken.None);
        await client.SubmitEntryAsync(Origin, Session, entryScope, entryOperation, CancellationToken.None);
        using (var firstEntry = JsonDocument.Parse(entryPayloads[0]))
        using (var emptyEntry = JsonDocument.Parse(entryPayloads[1]))
        {
            string expectedDueAt = HomeworkQuickDeadlines.FormatUtcIso(
                new DateTimeOffset(2030, 12, 1, 7, 30, 0, TimeSpan.FromHours(8)));
            Check(entryPayloads.Count == 3 && entryPayloads[0] == entryPayloads[2] &&
                firstEntry.RootElement.GetProperty("clientRequestId").GetString() == entryRequestId.ToString("N") &&
                firstEntry.RootElement.GetProperty("dueAt").GetString() == expectedDueAt &&
                firstEntry.RootElement.GetProperty("boardDate").GetString() == "2030-11-30" &&
                emptyEntry.RootElement.GetProperty("dueAt").ValueKind == JsonValueKind.Null,
                "POST /publications carries a stable normalized dueAt or an explicit null on retry");
        }

        var identity = new SchoolPublicationIdentity(OriginalId, "physics", BoardDate, Session.SchoolId, Session.BindingId,
            [Workspace, "physics-b"], 5) { Origin = Origin };
        var current = await client.ReadPublicationCurrentAsync(Origin, Session, identity, CancellationToken.None);
        Check(await client.ReadPublicationInScopeAsync(Origin, Session, identity with { WorkspaceIds = [Workspace] },
            CancellationToken.None) is not null, "a shared assignment remains editable for the original visible target");
        foreach (var changed in new[] { identity with { SubjectId = "chemistry" }, identity with { BoardDate = BoardDate.AddDays(1) },
            identity with { WorkspaceIds = ["other"] } })
            Check(await client.ReadPublicationInScopeAsync(Origin, Session, changed, CancellationToken.None) is null,
                "moved assignments cannot be compared as another version in the old scope");
        var draft = new SchoolEntryDraft("physics", Workspace, "核对新版图表。", "", "实验本", "2030-12-01");
        var copy = SchoolPublicationVersion.BoardCopy(identity, "", "旧版", "", "", null, "", null);
        await Expect<InvalidDataException>(() => Task.FromResult(SchoolNoticeClient.PreparePublicationEdit(
            context, copy, draft, Guid.NewGuid())), "a cached board copy cannot authorize an edit request");
        var edit = SchoolNoticeClient.PreparePublicationEdit(context, current, draft, Guid.NewGuid());
        var readOnly = await client.ReadReceiptContextAsync(Origin, Session, CancellationToken.None);
        Check(readOnly.SupportsPublicationEditReceiptLookup && readOnly.Choices.Length == 0 && !readOnly.SupportsPublication,
            "a receipt session is independent of all editable choices");
        await Expect<InvalidDataException>(() => client.SubmitPublicationEditAsync(Origin, Session, readOnly, edit, CancellationToken.None),
            "a receipt-only session cannot authorize PATCH");
        await Expect<InvalidDataException>(() => client.SendTrashAsync(Origin, Session, readOnly,
            new(Guid.NewGuid(), edit.Scope, Workspace, "physics", OriginalId, 6, null), null, CancellationToken.None),
            "a receipt-only session cannot authorize deletion");
        currentDate = BoardDate.AddDays(1);
        var tomorrow = await client.ReadPublicationCurrentAsync(Origin, Session, identity with { BoardDate = currentDate }, CancellationToken.None);
        currentDate = BoardDate;
        SchoolPublicationEditWorkspaceChecks.Run(context, current, tomorrow, draft, edit);
        frozen = edit;
        Check(context.SupportsPublication && context.SupportsPublicationEditReceiptLookup && edit.Original.Revision == 6 &&
            edit.Scope == context.Scope(Origin, BoardDate) && edit.TargetWorkspaceId == Workspace &&
            edit.ContentJson.GetProperty("formatting").GetProperty("formula").GetBoolean() &&
            !edit.ContentJson.TryGetProperty("optionalContent", out _) &&
            !edit.ContentJson.TryGetProperty("correctionReason", out _) &&
            edit.ContentJson.GetProperty("submission").GetString() == "交任课老师。" &&
            edit.ContentJson.GetProperty("preparation").GetProperty("source").GetString() == "实验课" &&
            edit.ContentJson.GetProperty("preparation").GetProperty("text").GetString() == "实验本",
            "fresh advertised capability prepares the original board scope, removes cleared fields and preserves unedited metadata");
        var roundTrip = JsonSerializer.Deserialize<SchoolPublicationEditOperation>(JsonSerializer.Serialize(edit)) ??
            throw new InvalidOperationException("Unable to reload the original edit.");
        Check(roundTrip.RequestId == edit.RequestId && roundTrip.Original == edit.Original && roundTrip.Scope == edit.Scope &&
            roundTrip.DueAt == edit.DueAt && roundTrip.IncludeDueAt == edit.IncludeDueAt &&
            roundTrip.ContentJson.GetRawText() == edit.ContentJson.GetRawText(),
            "round-trip storage preserves the original edit, deadline and payload");

        await Expect<HttpRequestException>(() => client.SubmitPublicationEditAsync(Origin, Session, context, roundTrip, CancellationToken.None),
            "a dropped PATCH reply leaves an unknown result and the typed client never retries it automatically");
        response = () => Envelope(Receipt(edit));
        var recovered = await client.FindPublicationEditAsync(Origin, Session, context with { Choices = [] }, roundTrip, CancellationToken.None);
        Check(writes == 1 && lookups == 1 && recovered is { PublicationId: ForkId, AcceptedRevision: 2 } && recovered.Matches(edit),
            "the original number recovers the split publication without a repeat write even after target choices change");
        await Expect<InvalidDataException>(() => client.SubmitPublicationEditAsync(Origin, Session, context with { Choices = [] }, edit, CancellationToken.None),
            "a retained receipt can be queried when its workspace can no longer be modified");

        lostReply = false;
        var singleTargetEdit = SchoolNoticeClient.PreparePublicationEdit(context, current, draft, Guid.NewGuid());
        frozen = singleTargetEdit;
        response = () => Envelope(Receipt(singleTargetEdit, OriginalId, acceptedRevision: 7));
        SchoolPublicationEditReceipt receipt = await client.SubmitPublicationEditAsync(Origin, Session, context, singleTargetEdit, CancellationToken.None);
        Check(receipt.PublicationId == OriginalId && receipt.AcceptedRevision == 7 && writes == 2,
            "a same-publication receipt validates its base-plus-one accepted revision");

        noHomework = true;
        var marker = await client.ReadPublicationCurrentAsync(Origin, Session, identity, CancellationToken.None);
        var actualHomework = SchoolNoticeClient.PreparePublicationEdit(context, marker, draft, Guid.NewGuid());
        Check(actualHomework.ClearNoHomeworkTitle && !actualHomework.ContentJson.TryGetProperty("kind", out _) &&
            !actualHomework.ContentJson.TryGetProperty("version", out _),
            "entering actual homework clears the old no-homework marker and its fixed title");
        frozen = actualHomework;
        response = () => Envelope(Receipt(actualHomework, OriginalId, acceptedRevision: 7));
        await client.SubmitPublicationEditAsync(Origin, Session, context, actualHomework, CancellationToken.None);

        var noHomeworkWithDue = new SchoolEntryDraft("physics", Workspace, "本日该科目无作业。", "", "", "",
            "2030-12-01T07:30:00+08:00");
        var dueEdit = SchoolNoticeClient.PreparePublicationEdit(context, marker, noHomeworkWithDue, Guid.NewGuid());
        Check(dueEdit.ClearNoHomeworkTitle && !dueEdit.ContentJson.TryGetProperty("kind", out _) &&
            !dueEdit.ContentJson.TryGetProperty("version", out _) && dueEdit.IncludeDueAt &&
            dueEdit.DueAt == HomeworkQuickDeadlines.FormatUtcIso(
                new DateTimeOffset(2030, 12, 1, 7, 30, 0, TimeSpan.FromHours(8))),
            "adding a deadline to the no-homework marker clears the old marker and freezes the deadline");
        frozen = dueEdit;
        response = () => Envelope(Receipt(dueEdit, OriginalId, acceptedRevision: 7));
        await client.SubmitPublicationEditAsync(Origin, Session, context, dueEdit, CancellationToken.None);

        var legacyEdit = WithoutDueAtFields(edit);
        Check(!legacyEdit.IncludeDueAt && legacyEdit.DueAt is null,
            "a pending edit written before this release reloads without a deadline payload");
        frozen = legacyEdit;
        response = () => Envelope(Receipt(legacyEdit, OriginalId, acceptedRevision: 7));
        await client.SubmitPublicationEditAsync(Origin, Session, context, legacyEdit, CancellationToken.None);

        noHomework = false;
        frozen = edit;

        foreach (var (field, value) in new (string Field, object Value)[]
        {
            ("clientRequestId", Guid.NewGuid().ToString("N")), ("originalPublicationId", "other-publication"),
            ("publicationId", "../other"), ("baseRevision", 5), ("acceptedRevision", 3), ("bindingId", "rear"),
            ("schoolId", "other-school"), ("termId", "other-term"), ("administrativeClassId", "other-class"),
            ("boardDate", "2030-12-01"), ("subjectId", "math"), ("targetWorkspaceId", "physics-b")
        })
        {
            var forged = Receipt(edit);
            forged[field] = value;
            response = () => Envelope(forged);
            await Expect<InvalidDataException>(() => client.FindPublicationEditAsync(Origin, Session, context, edit, CancellationToken.None),
                $"the original edit lookup rejects a foreign {field}");
        }

        response = () => Json(HttpStatusCode.NotFound, """{"success":false,"code":"SCREEN_PUBLICATION_EDIT_RECEIPT_NOT_FOUND"}""");
        Check(await client.FindPublicationEditAsync(Origin, Session, context, edit, CancellationToken.None) is null,
            "only the canonical KV absence makes an original edit receipt unavailable");
        response = () => Json(HttpStatusCode.NotFound, """{"code":"SCREEN_PUBLICATION_EDIT_RECEIPT_NOT_FOUND"}""");
        await Expect<SchoolNoticeException>(() => client.FindPublicationEditAsync(Origin, Session, context, edit, CancellationToken.None),
            "a gateway-shaped absence remains unknown and cannot permit a retry");

        int requestsBeforeScopeFailures = writes + lookups;
        await Expect<InvalidDataException>(() => client.FindPublicationEditAsync(Origin, Session, context with { ClassId = "moved-class" }, edit, CancellationToken.None),
            "a reassigned class cannot read its previous class receipt");
        await Expect<InvalidDataException>(() => client.FindPublicationEditAsync(Origin, Session, context with { TermId = "next-term" }, edit, CancellationToken.None),
            "a new term cannot read an old term receipt through the current screen");
        await Expect<InvalidDataException>(() => client.FindPublicationEditAsync(Origin, Session with { BindingId = "rear" }, context, edit, CancellationToken.None),
            "another screen credential cannot query the frozen receipt");
        await Expect<InvalidOperationException>(() => client.FindPublicationEditAsync(new Uri("https://localhost/"), Session, context, edit, CancellationToken.None),
            "the capability from one origin cannot authorize another origin");

        var cached = JsonSerializer.Deserialize<SchoolEntryContext>(JsonSerializer.Serialize(context))!;
        await Expect<InvalidOperationException>(() => client.SubmitPublicationEditAsync(Origin, Session, cached, edit, CancellationToken.None),
            "a cached capability bit alone never authorizes a school edit");
        using var legacyHttp = new HttpClient(new Scripted((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == ScreenPath + "session" ? SessionReply(editCapability: "true") : SubjectReply())));
        var legacy = await new SchoolNoticeClient(legacyHttp).ReadEntryContextAsync(Origin, Session, CancellationToken.None);
        Check(legacy.SupportsPublication && !legacy.SupportsPublicationEditReceiptLookup && writes + lookups == requestsBeforeScopeFailures,
            "legacy creation remains available and invalid edit scopes are rejected before any transport");
    }

    private static SchoolPublicationEditOperation WithoutDueAtFields(SchoolPublicationEditOperation operation)
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var node = JsonNode.Parse(JsonSerializer.Serialize(operation, web))!.AsObject();
        node.Remove("dueAt");
        node.Remove("includeDueAt");
        return JsonSerializer.Deserialize<SchoolPublicationEditOperation>(node.ToJsonString(), web)!;
    }

    private static Dictionary<string, object> Receipt(SchoolPublicationEditOperation operation, string publicationId = ForkId, int acceptedRevision = 2) =>
        new()
        {
            ["clientRequestId"] = operation.RequestId.ToString("N"), ["originalPublicationId"] = OriginalId,
            ["publicationId"] = publicationId, ["baseRevision"] = 6, ["acceptedRevision"] = acceptedRevision,
            ["bindingId"] = Session.BindingId, ["schoolId"] = Session.SchoolId, ["termId"] = "term-2030", ["administrativeClassId"] = "class-4",
            ["boardDate"] = "2030-11-30", ["subjectId"] = "physics", ["targetWorkspaceId"] = Workspace,
        };

    private static async Task CheckTrashPages()
    {
        async Task<SchoolEntryContext> ReadScope(params string[] ids)
        {
            using var sessionHttp = new HttpClient(new Scripted((request, _) => Task.FromResult(
                request.RequestUri!.AbsolutePath == ScreenPath + "session" ? SessionReply(true, ids) : SubjectReply())));
            return await new SchoolNoticeClient(sessionHttp).ReadEntryContextAsync(Origin, Session, default);
        }
        var scoped = await ReadScope(Workspace);
        Check(scoped.SupportsTrashPages && scoped.CanManageTrash(Workspace) && !scoped.CanManageTrash("other"),
            "trash capability is limited to editable targets explicitly allowed by the session");
        foreach (var invalid in new[] { await ReadScope("other"), await ReadScope(Workspace, Workspace), await ReadScope() })
            Check(invalid.SupportsPublication && !invalid.SupportsPublicationTrash && !invalid.CanManageTrash(Workspace),
                "invalid trash scope does not activate legacy deletion or disable homework entry");
        foreach (var scenario in new[] { "retry", "duplicate", "scope", "wrong-item", "outage" })
        {
            int calls = 0;
            using var http = new HttpClient(new Scripted((request, _) =>
            {
                int n = ++calls;
                bool first = n % 2 != 0;
                string cursor = first ? "" : $"t{n - 1}-100";
                if (request.RequestUri!.PathAndQuery != ScreenPath + $"publications/trash-page?limit=100&afterId={cursor}")
                    throw new InvalidOperationException("Incorrect trash cursor or did not restart from the first page.");
                if (!first && scenario == "outage") throw new HttpRequestException("Interrupted after first page");
                var items = Enumerable.Range(1, first ? 100 : 1).Select(i => new
                {
                    trashId = !first && scenario == "duplicate" ? "t1-1" : $"t{n}-{i}",
                    workspaceId = !first && scenario == "wrong-item" ? "other" : Workspace,
                    publicationId = $"p{n}-{i}", subjectId = "physics", boardDate = "2030-11-30", deletedRevision = 1,
                    deletedAt = "2030-11-30T08:00:00Z", expiresAt = "2030-11-30T16:00:00Z", content = "实验",
                });
                return Task.FromResult(Envelope(new
                {
                    workspaceIds = new[] { !first && scenario == "scope" ? "other" : Workspace },
                    pageVersion = new string(scenario == "retry" && n > 1 ? 'b' : 'a', 64),
                    nextAfterId = first ? $"t{n}-100" : null, items,
                }));
            }));
            Task<TrashItem[]> Read() => new SchoolNoticeClient(http).ReadScreenTrashAsync(Origin, Session, scoped, default);
            if (scenario == "retry")
            {
                var rows = await Read();
                Check(calls == 4 && rows.Length == 101 && rows[0].TrashId == "t3-1" && rows[^1].TrashId == "t4-1",
                    "trash restarts from scratch when the second page changes");
            }
            else if (scenario == "outage")
                await Expect<HttpRequestException>(Read, "trash outage cannot return a partial list");
            else
                await Expect<InvalidDataException>(Read, $"reject inconsistent trash: {scenario}");
        }
    }

    private static HttpResponseMessage SessionReply(object editCapability, string[]? trashIds = null) => Envelope(new
    {
        publicationTrash = trashIds != null, publicationTrashPages = trashIds != null, trashWorkspaceIds = trashIds,
        publicationReceiptLookup = true, publicationEditReceiptLookup = editCapability,
        homeworkSettings = new { quickDeadlines = QuickDeadlinesPayload },
        binding = new { id = Session.BindingId, schoolId = Session.SchoolId, administrativeClassId = "class-4",
            credentialVersion = 10, administrativeClass = new { termId = "term-2030" } },
        workspaces = new[] { new { id = Workspace, termId = "term-2030", name = "物理 A 组", type = "COURSE_GROUP", subjectId = "physics" } },
    });

    private static HttpResponseMessage SubjectReply() => Envelope(new[] { new { id = "physics", name = "物理" } });

    private static HttpResponseMessage CurrentReply(bool noHomework, DateOnly date) => Envelope(new
    {
        id = OriginalId, type = "ASSIGNMENT", status = "PUBLISHED", revision = 6,
        boardDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        subjectId = "physics", title = noHomework ? "今日无作业" : "打印原始图表",
        content = noHomework ? "本日该科目无作业。" : "核对原版图表。", updatedAt = "2030-11-30T08:00:00Z",
        dueAt = noHomework ? null : "2030-12-01T07:30:00+08:00",
        targets = new[] { new { workspaceId = Workspace }, new { workspaceId = "physics-b" } },
        contentJson = noHomework ? (object)new { kind = "NO_HOMEWORK", version = 1 } : new
        {
            optionalContent = "原先选做", preparation = new { date = "2030-12-01", text = "直尺", source = "实验课" },
            submission = "交任课老师。", formatting = new { formula = true }, correctionReason = "上一版的更正原因",
        },
    });

    private static HttpResponseMessage Envelope(object data) => Json(HttpStatusCode.OK, JsonSerializer.Serialize(new { success = true, data }));
    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task Expect<T>(Func<Task> action, string description) where T : Exception
    {
        try { await action(); }
        catch (T) { Check(true, description); return; }
        Check(false, description);
    }

    private static void Check(bool valid, string description)
    {
        if (!valid) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }

    private sealed class Scripted(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> run) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            run(request, cancellationToken);
    }
}
