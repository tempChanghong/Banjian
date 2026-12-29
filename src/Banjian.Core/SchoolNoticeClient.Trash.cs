using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Banjian.Core;

public sealed record TrashItem(string TrashId, string PublicationId, string WorkspaceId, string SubjectId,
    DateOnly BoardDate, int DeletedRevision, DateTimeOffset DeletedAt, DateTimeOffset ExpiresAt, string Content);

// This is also the durable, content-free lookup key. Never replay a write from disk.
public sealed record TrashOperation(Guid RequestId, SchoolEntryScope Scope, string WorkspaceId, string SubjectId,
    string PublicationId, int Revision, string? TrashId)
{
    public bool Restore => TrashId is not null;
}

public sealed record TrashReceipt(string TrashId, string PublicationId, int DeletedRevision, int AcceptedRevision,
    DateTimeOffset ExpiresAt);

public sealed record TrashReview(string Token, IReadOnlyList<string> Current);

public sealed partial class SchoolNoticeClient
{
    public async Task<TrashItem[]> ReadTrashAsync(Uri origin, SchoolScreenSession session, SchoolEntryContext context,
        string workspaceId, CancellationToken cancellation)
    {
        CheckTrashScope(origin, session, context, context.Scope(origin, default));
        if (!context.CanManageTrash(workspaceId))
            throw new InvalidDataException("班组已变化。");
        using var response = await Send(origin, HttpMethod.Get, "publications/trash?workspaceId=" + Uri.EscapeDataString(workspaceId),
            session.Token, null, cancellation, dataKind: JsonValueKind.Array).ConfigureAwait(false);
        return response.RootElement.GetProperty("data").EnumerateArray().Select(row =>
        {
            var item = ParseTrashItem(row);
            if (item.WorkspaceId != workspaceId) throw new InvalidDataException("回收记录班组不符。");
            return item;
        }).ToArray();
    }

    public Task<TrashItem[]> ReadScreenTrashAsync(Uri origin, SchoolScreenSession session, SchoolEntryContext context,
        CancellationToken cancellation)
    {
        CheckTrashScope(origin, session, context, context.Scope(origin, default));
        if (!context.SupportsPublicationTrash || !context.SupportsTrashPages || context.TrashWorkspaceIds is not { Length: > 0 } ids)
            throw new InvalidDataException("学校暂不支持合并读取回收站。");
        var allowed = ids.ToHashSet(StringComparer.Ordinal);
        return ReadConsistentPagesAsync(async () =>
        {
            var items = new List<TrashItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string cursor = "";
            string? version = null;
            for (int page = 0; page < MaxPages; page++)
            {
                using var response = await Send(origin, HttpMethod.Get,
                    $"publications/trash-page?limit={PageSize}&afterId={Uri.EscapeDataString(cursor)}",
                    session.Token, null, cancellation).ConfigureAwait(false);
                var data = response.RootElement.GetProperty("data");
                var scope = ReadPublicationArray(data, "workspaceIds");
                if (scope.GetArrayLength() != allowed.Count || !allowed.SetEquals(scope.EnumerateArray().Select(id => id.GetString()!)))
                    throw new InvalidDataException("回收站班级范围已变化。");
                version = CheckPageVersion(data, page, version, required: true);
                var rows = ReadPublicationArray(data, "items");
                if (rows.GetArrayLength() > PageSize) throw new InvalidDataException("回收站分页超限。");
                foreach (var row in rows.EnumerateArray())
                {
                    var item = ParseTrashItem(row);
                    if (!allowed.Contains(item.WorkspaceId) || !seen.Add(item.TrashId))
                        throw new InvalidDataException("回收记录重复或范围不符。");
                    items.Add(item);
                }
                var next = data.GetProperty("nextAfterId").GetString();
                if (next is null) return items.ToArray();
                if (rows.GetArrayLength() != PageSize || next != items[^1].TrashId)
                    throw new InvalidDataException("回收站分页位置不正确。");
                cursor = next;
            }
            throw new InvalidDataException("回收站超过本次读取上限。");
        }, cancellation);
    }

    private static TrashItem ParseTrashItem(JsonElement row)
    {
        var trashId = RequiredString(row, "trashId");
        var publicationId = RequiredString(row, "publicationId");
        var subjectId = RequiredString(row, "subjectId");
        if (!IsPublicationRouteId(trashId) || !IsPublicationRouteId(publicationId) ||
            !TryReadDate(RequiredString(row, "boardDate"), out var date))
            throw new InvalidDataException("回收记录范围不符。");
        return new TrashItem(trashId, publicationId, RequiredString(row, "workspaceId"), subjectId, date, ReadPositiveInteger(row, "deletedRevision"),
            row.GetProperty("deletedAt").GetDateTimeOffset(), row.GetProperty("expiresAt").GetDateTimeOffset(),
            OptionalString(row, "content") ?? OptionalString(row, "title") ?? "");
    }

    public async Task<TrashReceipt> SendTrashAsync(Uri origin, SchoolScreenSession session, SchoolEntryContext context,
        TrashOperation operation, string? reviewToken, CancellationToken cancellation)
    {
        CheckTrashScope(origin, session, context, operation.Scope);
        if (!context.CanManageTrash(operation.WorkspaceId) || operation.RequestId == Guid.Empty || operation.Revision < 1 ||
            !IsPublicationRouteId(operation.PublicationId) || operation.Restore && !IsPublicationRouteId(operation.TrashId))
            throw new InvalidDataException("未能验证作业删除权限。");
        RequireEditableTarget(context, operation.SubjectId, operation.WorkspaceId);
        var body = new Dictionary<string, string>
        {
            ["workspaceId"] = operation.WorkspaceId, ["clientRequestId"] = operation.RequestId.ToString("N")
        };
        if (!operation.Restore)
        {
            body["subjectId"] = operation.SubjectId;
            body["boardDate"] = operation.Scope.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        else if (reviewToken is not null) body["reviewToken"] = reviewToken;
        string path = operation.Restore ? $"publications/trash/{operation.TrashId}/restore" : $"publications/{operation.PublicationId}/trash";
        using var result = await Send(origin, HttpMethod.Post, path, session.Token, JsonContent.Create(body), cancellation,
            expectedRevision: operation.Revision).ConfigureAwait(false);
        return MatchTrashReceipt(result, operation);
    }

    public async Task<TrashReceipt> FindTrashReceiptAsync(Uri origin, SchoolScreenSession session, SchoolEntryContext context,
        TrashOperation operation, CancellationToken cancellation)
    {
        CheckTrashScope(origin, session, context, operation.Scope);
        using var result = await Send(origin, HttpMethod.Get, $"publications/trash-requests/{operation.RequestId:N}",
            session.Token, null, cancellation).ConfigureAwait(false);
        return MatchTrashReceipt(result, operation);
    }

    private static void CheckTrashScope(Uri origin, SchoolScreenSession session, SchoolEntryContext context, SchoolEntryScope scope)
    {
        if (context.Scope(origin, scope.Date) != scope || context.EditReceiptOrigin != origin ||
            scope.BindingId != session.BindingId || scope.SchoolId != session.SchoolId)
            throw new InvalidDataException("学校或班组已变化。");
    }

    private static TrashReceipt MatchTrashReceipt(JsonDocument document, TrashOperation op)
    {
        var row = document.RootElement.GetProperty("data");
        var receipt = new TrashReceipt(RequiredString(row, "trashId"), RequiredString(row, "publicationId"),
            ReadPositiveInteger(row, "deletedRevision"), ReadPositiveInteger(row, "acceptedRevision"),
            row.GetProperty("expiresAt").GetDateTimeOffset());
        if (RequiredString(row, "clientRequestId") != op.RequestId.ToString("N") ||
            RequiredString(row, "action") != (op.Restore ? "RESTORE" : "TRASH") ||
            RequiredString(row, "workspaceId") != op.WorkspaceId || RequiredString(row, "subjectId") != op.SubjectId ||
            RequiredString(row, "boardDate") != op.Scope.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ||
            !IsPublicationRouteId(receipt.TrashId) || !IsPublicationRouteId(receipt.PublicationId) ||
            (op.Restore ? receipt.TrashId != op.TrashId || receipt.DeletedRevision != op.Revision ||
                (receipt.PublicationId == op.PublicationId ? receipt.AcceptedRevision != op.Revision + 1L : receipt.AcceptedRevision != 1)
                : receipt.PublicationId != op.PublicationId || receipt.DeletedRevision != op.Revision + 1L ||
                    receipt.AcceptedRevision != receipt.DeletedRevision))
            throw new InvalidDataException("学校回执与原操作不符。");
        return receipt;
    }

    // Don't offer confirmation based on a different, newer version than the one covered by the token.
    public async Task<TrashReview> ReadTrashReviewAsync(Uri origin, SchoolScreenSession session, TrashOperation op,
        SchoolNoticeException error, CancellationToken cancellation)
    {
        if (!op.Restore || error.Status != HttpStatusCode.Conflict || error.Code != "HOMEWORK_TRASH_CONFLICT" ||
            error.TrashConflict is not { } details) throw new InvalidDataException("缺少冲突信息。");
        string token = RequiredString(details, "reviewToken");
        List<string> current = [];
        foreach (var peer in ReadPublicationArray(details, "current").EnumerateArray())
        {
            var id = new SchoolPublicationIdentity(RequiredString(peer, "id"), op.SubjectId, op.Scope.Date,
                op.Scope.SchoolId, op.Scope.BindingId, [op.WorkspaceId], ReadPositiveInteger(peer, "revision")) { Origin = origin };
            var version = await ReadPublicationCurrentAsync(origin, session, id, cancellation).ConfigureAwait(false);
            if (version.Revision != id.Revision) throw new InvalidDataException("学校作业再次变化。");
            current.Add(version.Content);
        }
        return new(token, current);
    }
}
