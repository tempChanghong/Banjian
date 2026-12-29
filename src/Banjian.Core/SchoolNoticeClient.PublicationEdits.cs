using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Banjian.Core;

public sealed record SchoolPublicationEditOperation(Guid RequestId, SchoolEntryScope Scope,
    SchoolPublicationIdentity Original, string TargetWorkspaceId, string Content, JsonElement ContentJson)
{
    public bool ClearNoHomeworkTitle { get; init; }
    public string? DueAt { get; init; }
    // Old pending journals predate this flag and must keep sending their original payload.
    public bool IncludeDueAt { get; init; }
}

public sealed record SchoolPublicationEditReceipt(string ClientRequestId, string OriginalPublicationId,
    string PublicationId, int BaseRevision, int AcceptedRevision, string BindingId, string SchoolId, string TermId,
    string AdministrativeClassId, string BoardDate, string SubjectId, string TargetWorkspaceId)
{
    public bool Matches(SchoolPublicationEditOperation operation)
    {
        var scope = operation.Scope;
        var original = operation.Original;
        return operation.RequestId != Guid.Empty && ClientRequestId == operation.RequestId.ToString("N") &&
            OriginalPublicationId == original.PublicationId && BaseRevision > 0 && BaseRevision == original.Revision &&
            SchoolNoticeClient.IsPublicationRouteId(PublicationId) &&
            (PublicationId == OriginalPublicationId ? AcceptedRevision == (long)BaseRevision + 1 : AcceptedRevision == 2) &&
            BindingId == scope.BindingId && SchoolId == scope.SchoolId && TermId == scope.TermId &&
            AdministrativeClassId == scope.ClassId && BoardDate == scope.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) &&
            SubjectId == original.SubjectId && TargetWorkspaceId == operation.TargetWorkspaceId;
    }
}

public sealed partial class SchoolNoticeClient
{
    public static SchoolPublicationEditOperation PreparePublicationEdit(SchoolEntryContext context,
        SchoolPublicationVersion current, SchoolEntryDraft draft, Guid requestId)
    {
        var original = current.EditIdentity;
        if (original is null || current.IsBoardCopy || current.IsPurged || current.Revision != original.Revision)
            throw new InvalidDataException("修改前需读取该作业的当前版本。");
        RequirePublicationEditCapability(context, original.Origin);
        if (requestId == Guid.Empty || original.BindingId != context.BindingId || original.SchoolId != context.SchoolId ||
            draft.SubjectId != original.SubjectId || !original.WorkspaceIds.Contains(draft.TargetId, StringComparer.Ordinal) ||
            draft.Body is null || draft.Optional is null || draft.Bring is null || draft.BringDate is null || !draft.IsValid)
            throw new InvalidDataException("修改内容与原作业或班组不符。");
        RequireEditableTarget(context, original.SubjectId, draft.TargetId);

        // Keep the original metadata except for the fields edited here and markers that only apply to the previous version.
        var metadata = current.OriginalEditMetadata switch
        {
            null or { ValueKind: JsonValueKind.Null } => new JsonObject(),
            { ValueKind: JsonValueKind.Object } raw => JsonNode.Parse(raw.GetRawText())!.AsObject(),
            _ => throw new InvalidDataException("原作业的附加字段格式不正确。")
        };
        metadata.Remove("correctionReason");
        const string noHomeworkTitle = "今日无作业";
        bool clearMarkerTitle = false;
        if (metadata["kind"] is JsonValue kind && kind.TryGetValue<string>(out var type) && type == "NO_HOMEWORK")
        {
            bool stillNoHomework = metadata["version"] is JsonValue version && version.TryGetValue<int>(out int v) && v == 1 &&
                current.Title == noHomeworkTitle && draft.Body.Trim() == "本日该科目无作业。" &&
                current.DueAt is null && string.IsNullOrWhiteSpace(draft.DueAt);
            if (!stillNoHomework)
            {
                metadata.Remove("kind");
                metadata.Remove("version");
                clearMarkerTitle = current.Title == noHomeworkTitle;
            }
            else if (!string.IsNullOrWhiteSpace(draft.Optional))
                throw new InvalidDataException("请先将“今日无作业”改为实际作业内容，再填写选做内容。");
        }
        if (string.IsNullOrWhiteSpace(draft.Optional)) metadata.Remove("optionalContent");
        else metadata["optionalContent"] = draft.Optional.Trim();
        if (string.IsNullOrWhiteSpace(draft.Bring)) metadata.Remove("preparation");
        else
        {
            if (metadata["preparation"] is not JsonObject preparation)
            {
                preparation = new();
                metadata["preparation"] = preparation;
            }
            preparation["text"] = draft.Bring.Trim();
            preparation["date"] = draft.BringDate.Trim();
        }

        string? dueAt = HomeworkQuickDeadlines.TryParseDueAt(draft.DueAt, out var parsedDueAt)
            ? HomeworkQuickDeadlines.FormatUtcIso(parsedDueAt) : null;
        return new(requestId, context.Scope(original.Origin, original.BoardDate), original, draft.TargetId,
            draft.Body, JsonSerializer.SerializeToElement(metadata))
        {
            ClearNoHomeworkTitle = clearMarkerTitle,
            DueAt = dueAt,
            IncludeDueAt = true,
        };
    }

    public async Task<SchoolPublicationEditReceipt> SubmitPublicationEditAsync(Uri origin, SchoolScreenSession session,
        SchoolEntryContext context, SchoolPublicationEditOperation operation, CancellationToken cancellation)
    {
        ValidatePublicationEdit(origin, session, context, operation);
        RequireEditableTarget(context, operation.Original.SubjectId, operation.TargetWorkspaceId);
        if (string.IsNullOrWhiteSpace(operation.Content) || operation.ContentJson.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("待发送的原作业修改内容不完整。");

        var fields = new Dictionary<string, object?>
        {
            ["clientRequestId"] = operation.RequestId.ToString("N"),
            ["targetWorkspaceIds"] = new[] { operation.TargetWorkspaceId },
            ["boardDate"] = operation.Scope.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["subjectId"] = operation.Original.SubjectId,
            ["content"] = operation.Content,
            ["contentJson"] = operation.ContentJson,
        };
        if (operation.ClearNoHomeworkTitle) fields["title"] = "";
        // A legacy frozen operation did not know about dueAt and must keep its original request hash.
        if (operation.IncludeDueAt) fields["dueAt"] = operation.DueAt;
        using JsonDocument response = await Send(origin, HttpMethod.Patch, $"publications/{operation.Original.PublicationId}",
            session.Token, JsonContent.Create(fields), cancellation, expectedRevision: operation.Original.Revision).ConfigureAwait(false);
        return ReadMatchedPublicationEditReceipt(response, operation);
    }

    public async Task<SchoolPublicationEditReceipt?> FindPublicationEditAsync(Uri origin, SchoolScreenSession session,
        SchoolEntryContext context, SchoolPublicationEditOperation operation, CancellationToken cancellation)
    {
        ValidatePublicationEdit(origin, session, context, operation);
        try
        {
            using JsonDocument response = await Send(origin, HttpMethod.Get, $"publication-edit-requests/{operation.RequestId:N}",
                session.Token, null, cancellation).ConfigureAwait(false);
            return ReadMatchedPublicationEditReceipt(response, operation);
        }
        catch (SchoolNoticeException error) when (error.IsKvFailure && error.Status == HttpStatusCode.NotFound &&
            error.Code == "SCREEN_PUBLICATION_EDIT_RECEIPT_NOT_FOUND")
        {
            return null;
        }
    }

    private static void RequirePublicationEditCapability(SchoolEntryContext context, Uri origin)
    {
        if (!context.SupportsPublicationEditReceiptLookup || context.EditReceiptOrigin != origin)
            throw new InvalidOperationException("请先确认当前学校服务支持作业修改回执。");
    }

    private static void RequireEditableTarget(SchoolEntryContext context, string subjectId, string targetWorkspaceId)
    {
        if (!context.Choices.Any(choice => choice.SubjectId == subjectId && choice.TargetId == targetWorkspaceId))
            throw new InvalidDataException("原班组已不可写，请核对当前作业范围。");
    }

    private static void ValidatePublicationEdit(Uri origin, SchoolScreenSession session, SchoolEntryContext context,
        SchoolPublicationEditOperation operation)
    {
        RequirePublicationEditCapability(context, origin);
        ValidatePublicationRequest(origin, session, operation.Original);
        if (operation.RequestId == Guid.Empty || context.Scope(origin, operation.Original.BoardDate) != operation.Scope ||
            operation.Scope.SchoolId != session.SchoolId || operation.Scope.BindingId != session.BindingId ||
            !operation.Original.WorkspaceIds.Contains(operation.TargetWorkspaceId, StringComparer.Ordinal))
            throw new InvalidDataException("原作业修改编号与当前学校、学期、班级或大屏不符。");
    }

    private static SchoolPublicationEditReceipt ReadMatchedPublicationEditReceipt(JsonDocument response, SchoolPublicationEditOperation operation)
    {
        var item = response.RootElement.GetProperty("data");
        var receipt = new SchoolPublicationEditReceipt(RequiredString(item, "clientRequestId"),
            RequiredString(item, "originalPublicationId"), RequiredString(item, "publicationId"),
            ReadPositiveInteger(item, "baseRevision"), ReadPositiveInteger(item, "acceptedRevision"),
            RequiredString(item, "bindingId"), RequiredString(item, "schoolId"), RequiredString(item, "termId"),
            RequiredString(item, "administrativeClassId"), RequiredString(item, "boardDate"), RequiredString(item, "subjectId"),
            RequiredString(item, "targetWorkspaceId"));
        if (!receipt.Matches(operation)) throw new InvalidDataException("修改回执与原编号、版本或作业范围不一致。");
        return receipt;
    }
}
