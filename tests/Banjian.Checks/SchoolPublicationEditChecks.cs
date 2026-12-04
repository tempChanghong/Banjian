using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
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

    public static async Task RunAsync()
    {
        int writes = 0, lookups = 0;
        bool lostReply = true, noHomework = false;
        var currentDate = BoardDate;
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
            if (path == AssignmentPath && request.Method == HttpMethod.Patch)
            {
                writes++;
                Check(request.Headers.IfMatch.Single().Tag == "\"6\"", "edit PATCH carries the verified current revision in If-Match");
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellation));
                var payload = body.RootElement;
                bool titleMatches = frozen!.ClearNoHomeworkTitle
                    ? payload.GetProperty("title").GetString() == "" : !payload.TryGetProperty("title", out _);
                Check(payload.GetProperty("clientRequestId").GetString() == frozen!.RequestId.ToString("N") &&
                    payload.GetProperty("targetWorkspaceIds").EnumerateArray().Select(value => value.GetString()).SequenceEqual([Workspace]) &&
                    payload.GetProperty("subjectId").GetString() == "physics" && payload.GetProperty("boardDate").GetString() == "2030-11-30" &&
                    payload.GetProperty("content").GetString() == "核对新版图表。" && titleMatches &&
                    JsonElement.DeepEquals(payload.GetProperty("contentJson"), frozen.ContentJson),
                    "edit PATCH keeps the original number, date and exact target while leaving untouched metadata intact");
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
        var identity = new SchoolPublicationIdentity(OriginalId, "physics", BoardDate, Session.SchoolId, Session.BindingId,
            [Workspace, "physics-b"], 5) { Origin = Origin };
        var current = await client.ReadPublicationCurrentAsync(Origin, Session, identity, CancellationToken.None);
        var draft = new SchoolEntryDraft("physics", Workspace, "核对新版图表。", "", "实验本", "2030-12-01");
        var edit = SchoolNoticeClient.PreparePublicationEdit(context, current, draft, Guid.NewGuid());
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
            roundTrip.ContentJson.GetRawText() == edit.ContentJson.GetRawText(), "round-trip storage preserves the original edit and payload");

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

    private static Dictionary<string, object> Receipt(SchoolPublicationEditOperation operation, string publicationId = ForkId, int acceptedRevision = 2) =>
        new()
        {
            ["clientRequestId"] = operation.RequestId.ToString("N"), ["originalPublicationId"] = OriginalId,
            ["publicationId"] = publicationId, ["baseRevision"] = 6, ["acceptedRevision"] = acceptedRevision,
            ["bindingId"] = Session.BindingId, ["schoolId"] = Session.SchoolId, ["termId"] = "term-2030", ["administrativeClassId"] = "class-4",
            ["boardDate"] = "2030-11-30", ["subjectId"] = "physics", ["targetWorkspaceId"] = Workspace,
        };

    private static HttpResponseMessage SessionReply(object editCapability) => Envelope(new
    {
        publicationReceiptLookup = true, publicationEditReceiptLookup = editCapability,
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
