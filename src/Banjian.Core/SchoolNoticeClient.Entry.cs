using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Banjian.Core;

public sealed record SchoolEntryScope(string Origin, string SchoolId, string TermId, string BindingId, string ClassId, DateOnly Date);
public sealed record SchoolEntryChoice(string SubjectId, string Subject, string TargetId, string Target, bool IsCourseGroup);
public sealed record SchoolEntryContext(string SchoolId, string TermId, string BindingId, string ClassId, long CredentialVersion,
    SchoolEntryChoice[] Choices)
{
    public string? ClassName { get; init; }
    public bool SupportsPublication { get; init; } = true;
    // Older read-only servers omit the capability. An explicit false is a verified denial.
    public bool LegacyReadOnly { get; init; }
    public bool SupportsTerminalRejection { get; init; }
    public bool SupportsPublicationTrash { get; init; }
    public bool SupportsTrashPages { get; init; }
    public string[]? TrashWorkspaceIds { get; init; }
    public bool CanManageTrash(string targetId) => SupportsPublicationTrash &&
        (TrashWorkspaceIds?.Contains(targetId, StringComparer.Ordinal) ?? !SupportsTrashPages) &&
        Choices.Any(choice => choice.TargetId == targetId);
    public bool SupportsPublicationEditReceiptLookup { get; init; }
    public HomeworkQuickDeadline[] QuickDeadlines { get; init; } = HomeworkQuickDeadlines.Defaults;
    internal Uri? EditReceiptOrigin { get; init; }
    // The catalogue can omit a subject. Keep the actual session scope separate from editable choices.
    internal IReadOnlySet<string>? SessionWorkspaces { get; init; }
    public bool MatchesBoardScope(IReadOnlySet<string> visible) =>
        visible.Contains(ClassId) && SessionWorkspaces is not null && visible.SetEquals(SessionWorkspaces);

    public SchoolEntryScope Scope(Uri origin, DateOnly date) =>
        new(origin.AbsoluteUri, SchoolId, TermId, BindingId, ClassId, date);
}

public sealed record SchoolEntryDraft(string SubjectId, string TargetId, string Body, string Optional, string Bring,
    string BringDate, string DueAt = "")
{
    public bool HasInput => !string.IsNullOrWhiteSpace(Body + Optional + Bring + BringDate) || !string.IsNullOrWhiteSpace(DueAt);
    public bool IsValid => !string.IsNullOrWhiteSpace(Body) && Optional.Trim().Length <= 6000 && Bring.Trim().Length <= 500 &&
        IsBringDateValid && IsDueAtValid;
    public bool IsBringDateValid => string.IsNullOrWhiteSpace(Bring)
            ? string.IsNullOrWhiteSpace(BringDate)
            : DateOnly.TryParseExact(BringDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                && date.Year >= 2000;
    public bool IsDueAtValid => string.IsNullOrWhiteSpace(DueAt) || HomeworkQuickDeadlines.TryParseDueAt(DueAt, out _);
}

public sealed record SchoolEntryReceipt(string ClientRequestId, string? PublicationId, string BindingId, string SchoolId,
    string TermId, string AdministrativeClassId, string BoardDate, string SubjectId, string TargetWorkspaceId, int AcceptedRevision)
{
    public string? RejectionCode { get; init; }
    public bool IsRejected => RejectionCode == "DUPLICATE_ASSIGNMENT_SUSPECTED" &&
        PublicationId is null && AcceptedRevision == 0;

    public bool Matches(SchoolEntryScope scope, SchoolEntryOperation operation) =>
        ClientRequestId == operation.RequestId.ToString("N") &&
        (IsRejected || RejectionCode is null && AcceptedRevision > 0 && !string.IsNullOrWhiteSpace(PublicationId)) &&
        SchoolId == scope.SchoolId && TermId == scope.TermId &&
        BindingId == scope.BindingId && AdministrativeClassId == scope.ClassId &&
        BoardDate == scope.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) &&
        SubjectId == operation.Draft.SubjectId && TargetWorkspaceId == operation.Draft.TargetId;
}

public sealed partial class SchoolNoticeClient
{
    public Task<SchoolEntryContext> ReadEntryContextAsync(Uri origin, SchoolScreenSession session, CancellationToken cancellation) =>
        ReadContextAsync(origin, session, cancellation, receiptOnly: false);

    // Never install this partial context as the live catalogue. It grants no editable destinations.
    public Task<SchoolEntryContext> ReadReceiptContextAsync(Uri origin, SchoolScreenSession session, CancellationToken cancellation) =>
        ReadContextAsync(origin, session, cancellation, receiptOnly: true);

    private async Task<SchoolEntryContext> ReadContextAsync(Uri origin, SchoolScreenSession session, CancellationToken cancellation, bool receiptOnly)
    {
        using JsonDocument document = await Send(origin, HttpMethod.Get, "session", session.Token, null, cancellation).ConfigureAwait(false);
        JsonElement data = document.RootElement.GetProperty("data");
        JsonElement binding = data.GetProperty("binding");
        string schoolId = RequiredString(binding, "schoolId"), bindingId = RequiredString(binding, "id");
        string classId = RequiredString(binding, "administrativeClassId");
        var room = binding.GetProperty("administrativeClass");
        string termId = RequiredString(room, "termId");
        var className = OptionalString(room, "name");
        if (string.IsNullOrWhiteSpace(className)) className = null;
        long credentialVersion = binding.GetProperty("credentialVersion").GetInt64();
        if (schoolId != session.SchoolId || bindingId != session.BindingId || credentialVersion < 1)
            throw new InvalidDataException("大屏录入范围与当前会话不符。");

        bool canPublish = data.TryGetProperty("publicationReceiptLookup", out var capability) && capability.GetBoolean();
        bool canEditWithReceipt = data.TryGetProperty("publicationEditReceiptLookup", out var editCapability) &&
            editCapability.ValueKind == JsonValueKind.True;
        if (receiptOnly)
            return new(schoolId, termId, bindingId, classId, credentialVersion, [])
            {
                SupportsPublication = false,
                SupportsPublicationEditReceiptLookup = canEditWithReceipt,
                EditReceiptOrigin = canEditWithReceipt ? origin : null
            };
        var sessionWorkspaces = data.TryGetProperty("workspaces", out var workspaces) && workspaces.ValueKind == JsonValueKind.Array
            ? workspaces.EnumerateArray().Select(row => RequiredString(row, "id")).ToHashSet(StringComparer.Ordinal) : null;
        if (!canPublish)
            return new(schoolId, termId, bindingId, classId, credentialVersion, [])
            {
                ClassName = className,
                SessionWorkspaces = sessionWorkspaces,
                SupportsPublication = false,
                LegacyReadOnly = capability.ValueKind == JsonValueKind.Undefined,
                SupportsPublicationEditReceiptLookup = canEditWithReceipt,
                QuickDeadlines = HomeworkQuickDeadlines.Defaults,
                EditReceiptOrigin = canEditWithReceipt ? origin : null,
            };

        JsonElement? quickDeadlines = data.TryGetProperty("homeworkSettings", out var homeworkSettings) &&
            homeworkSettings.ValueKind == JsonValueKind.Object &&
            homeworkSettings.TryGetProperty("quickDeadlines", out var rawQuickDeadlines)
                ? rawQuickDeadlines : null;

        using JsonDocument catalog = await Send(origin, HttpMethod.Get,
            "subjects?schoolId=" + Uri.EscapeDataString(schoolId), null, null, cancellation, "api/v2/catalog/", JsonValueKind.Array)
            .ConfigureAwait(false);
        var subjects = catalog.RootElement.GetProperty("data").EnumerateArray().ToDictionary(item => RequiredString(item, "id"),
            item => RequiredString(item, "name"), StringComparer.Ordinal);
        var choices = new List<SchoolEntryChoice>();
        foreach (var row in data.GetProperty("workspaces").EnumerateArray())
        {
            if (RequiredString(row, "termId") != termId) throw new InvalidDataException("录入目标不在当前学期。");
            string targetId = RequiredString(row, "id"), target = RequiredString(row, "name");
            switch (RequiredString(row, "type"))
            {
                case "ADMIN_CLASS" when targetId == classId:
                    foreach (var rule in row.GetProperty("subjectRules").EnumerateArray())
                    {
                        if (RequiredString(rule, "deliveryMode") != "ADMIN_CLASS") continue;
                        string subjectId = RequiredString(rule, "subjectId");
                        if (subjects.TryGetValue(subjectId, out var subject))
                            choices.Add(new(subjectId, subject, targetId, target, false));
                    }
                    break;
                case "COURSE_GROUP":
                    string groupSubject = RequiredString(row, "subjectId");
                    if (subjects.TryGetValue(groupSubject, out string? name))
                        choices.Add(new(groupSubject, name, targetId, target, true));
                    break;
            }
        }
        bool supportsTrash = canEditWithReceipt && data.TryGetProperty("publicationTrash", out var trash) &&
            trash.ValueKind == JsonValueKind.True;
        bool paged = supportsTrash && data.TryGetProperty("publicationTrashPages", out var pages) &&
            pages.ValueKind == JsonValueKind.True;
        string[]? trashIds = null;
        if (supportsTrash && (paged || data.TryGetProperty("trashWorkspaceIds", out _)))
        {
            // An invalid optional extension must not disable homework entry or enable the legacy write path.
            trashIds = data.TryGetProperty("trashWorkspaceIds", out var ids) && ids.ValueKind == JsonValueKind.Array
                ? ids.EnumerateArray().Select(id => id.ValueKind == JsonValueKind.String ? id.GetString()! : "").ToArray()
                : [];
            if (trashIds.Length == 0 || trashIds.Distinct(StringComparer.Ordinal).Count() != trashIds.Length ||
                trashIds.Any(id => sessionWorkspaces?.Contains(id) != true)) supportsTrash = false;
        }
        return new(schoolId, termId, bindingId, classId, credentialVersion, choices.Distinct().ToArray())
        {
            ClassName = className,
            SessionWorkspaces = sessionWorkspaces,
            SupportsPublicationTrash = supportsTrash,
            SupportsTrashPages = supportsTrash && paged,
            TrashWorkspaceIds = trashIds,
            SupportsTerminalRejection = data.TryGetProperty("publicationTerminalRejection", out var terminal) &&
                terminal.ValueKind == JsonValueKind.True,
            SupportsPublicationEditReceiptLookup = canEditWithReceipt,
            QuickDeadlines = HomeworkQuickDeadlines.Sanitize(quickDeadlines),
            EditReceiptOrigin = canEditWithReceipt ? origin : null,
        };
    }

    public async Task<string?> SubmitEntryAsync(Uri origin, SchoolScreenSession session, SchoolEntryScope scope,
        SchoolEntryOperation operation, CancellationToken cancellation, bool terminalRejection = false)
    {
        SchoolEntryDraft draft = operation.Draft;
        var metadata = new Dictionary<string, object>();
        if (draft.Optional.Length > 0) metadata.Add("optionalContent", draft.Optional);
        if (draft.Bring.Length > 0) metadata.Add("preparation", new { text = draft.Bring, date = draft.BringDate });
        string? dueAt = HomeworkQuickDeadlines.TryParseDueAt(operation.Draft.DueAt, out var parsedDueAt)
            ? HomeworkQuickDeadlines.FormatUtcIso(parsedDueAt) : null;
        using JsonDocument result = await Send(origin, HttpMethod.Post, "publications", session.Token,
            JsonContent.Create(new
            {
                clientRequestId = operation.RequestId.ToString("N"),
                subjectId = draft.SubjectId,
                targetWorkspaceIds = new[] { draft.TargetId },
                boardDate = scope.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                content = draft.Body,
                contentJson = metadata,
                dueAt
            }), cancellation, terminalRejection: terminalRejection).ConfigureAwait(false);
        JsonElement publication = result.RootElement.GetProperty("data");
        if (RequiredString(publication, "creationRequestId") != operation.RequestId.ToString("N") ||
            RequiredString(publication, "creationScreenBindingId") != scope.BindingId)
            throw new InvalidDataException("提交回复与原编号不一致。");
        // Older servers echo the request but omit the publication ID.
        return publication.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(id.GetString()) ? id.GetString() : null;
    }

    public async Task<SchoolEntryReceipt?> FindEntryAsync(Uri origin, SchoolScreenSession session, Guid requestId,
        CancellationToken cancellation)
    {
        try
        {
            using JsonDocument result = await Send(origin, HttpMethod.Get, $"publication-requests/{requestId:N}",
                session.Token, null, cancellation).ConfigureAwait(false);
            return result.RootElement.GetProperty("data").Deserialize<SchoolEntryReceipt>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? throw new InvalidDataException("原编号回执格式不正确。");
        }
        catch (SchoolNoticeException error) when (error.IsKvFailure && error.Status == HttpStatusCode.NotFound &&
            error.Code == "SCREEN_PUBLICATION_RECEIPT_NOT_FOUND")
        {
            return null;
        }
    }
}
