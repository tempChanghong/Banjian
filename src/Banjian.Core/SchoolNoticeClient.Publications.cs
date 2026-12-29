using System.Globalization;
using System.Text.Json;

namespace Banjian.Core;

public sealed record SchoolPublicationIdentity(string PublicationId, string SubjectId, DateOnly BoardDate,
    string SchoolId, string BindingId, IReadOnlyList<string> WorkspaceIds, int Revision)
{
    public required Uri Origin { get; init; }

    // Feed refreshes materialize new arrays even when the same targets remain visible.
    public bool Equals(SchoolPublicationIdentity? other) => other is not null &&
        Origin == other.Origin && PublicationId == other.PublicationId && SubjectId == other.SubjectId &&
        BoardDate == other.BoardDate && SchoolId == other.SchoolId && BindingId == other.BindingId &&
        Revision == other.Revision && WorkspaceIds.SequenceEqual(other.WorkspaceIds, StringComparer.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(HashCode.Combine(Origin, PublicationId, SubjectId, BoardDate, SchoolId, BindingId, Revision));
        foreach (string workspace in WorkspaceIds) hash.Add(workspace, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

public sealed record SchoolPublicationVersion(int Revision, string Title, string Content, string Optional,
    string Bring, DateOnly? BringDate, string Submission, DateTimeOffset? DueAt,
    DateTimeOffset ChangedAt, string Actor, string Action, bool IsCertified)
{
    public bool TeacherManaged { get; internal init; }
    public bool IsPurged { get; init; }
    // Board summaries omit edit metadata. They can seed drafts, never a PATCH.
    public bool IsBoardCopy { get; init; }
    public static SchoolPublicationVersion BoardCopy(SchoolPublicationIdentity original, string title, string body,
        string optional, string bring, DateOnly? bringDate, string submission, DateTimeOffset? dueAt) =>
        new(original.Revision, title, body, optional, bring, bringDate, submission, dueAt,
            default, "", "BOARD_COPY", false) { EditIdentity = original, IsBoardCopy = true };
    public SchoolPublicationIdentity? EditIdentity { get; internal init; }
    internal JsonElement? OriginalEditMetadata { get; init; }
}

public sealed record SchoolPublicationHistoryPage(SchoolPublicationVersion[] Items, int? NextBeforeRevision);

public sealed partial class SchoolNoticeClient
{
    private const int HistoryPageSize = 20;

    public async Task<SchoolPublicationVersion> ReadPublicationCurrentAsync(Uri origin, SchoolScreenSession session,
        SchoolPublicationIdentity identity, CancellationToken cancellation) =>
        await ReadPublicationInScopeAsync(origin, session, identity, cancellation).ConfigureAwait(false)
            ?? throw new InvalidDataException("当前作业已变更，请刷新板面后再试。");

    // Only a well-formed version of the same publication can establish a scope change.
    public async Task<SchoolPublicationVersion?> ReadPublicationInScopeAsync(Uri origin, SchoolScreenSession session,
        SchoolPublicationIdentity identity, CancellationToken cancellation)
    {
        ValidatePublicationRequest(origin, session, identity);
        using JsonDocument document = await Send(origin, HttpMethod.Get, $"publications/{identity.PublicationId}",
            session.Token, null, cancellation).ConfigureAwait(false);
        var item = document.RootElement.GetProperty("data");
        int revision = ReadPositiveInteger(item, "revision");
        if (RequiredString(item, "id") != identity.PublicationId || revision < identity.Revision ||
            RequiredString(item, "type") != "ASSIGNMENT" || RequiredString(item, "status") != "PUBLISHED" ||
            !TryReadDate(RequiredString(item, "boardDate"), out var date))
            throw new InvalidDataException("当前作业已变更，请刷新板面后再试。");
        var targets = ReadPublicationArray(item, "targets").EnumerateArray()
            .Select(target => RequiredString(target, "workspaceId")).ToHashSet(StringComparer.Ordinal);
        // The feed lists only targets visible to this screen. A shared publication can have other classes.
        if (date != identity.BoardDate || RequiredString(item, "subjectId") != identity.SubjectId ||
            !identity.WorkspaceIds.All(targets.Contains)) return null;

        string actor = OptionalString(item, "latestActorType") == "CLASSROOM_SCREEN"
            ? ReadActor(item, "latestScreenBinding", "班级大屏") : "";
        return ReadPublicationVersion(item, item, revision, "updatedAt", actor, "CURRENT") with
        {
            TeacherManaged = OptionalString(item, "authorAccountId") is not null ||
                OptionalString(item, "latestActorType") == "ACCOUNT",
            EditIdentity = identity with { Revision = revision, WorkspaceIds = Array.AsReadOnly(identity.WorkspaceIds.ToArray()) },
            OriginalEditMetadata = item.TryGetProperty("contentJson", out var metadata) ? metadata.Clone() : null,
        };
    }

    public async Task<SchoolPublicationHistoryPage> ReadPublicationHistoryAsync(Uri origin, SchoolScreenSession session,
        SchoolPublicationIdentity identity, int? beforeRevision, CancellationToken cancellation)
    {
        ValidatePublicationRequest(origin, session, identity);
        if (beforeRevision is <= 0) throw new ArgumentOutOfRangeException(nameof(beforeRevision));
        string cursor = beforeRevision is { } before ? $"&beforeRevision={before.ToString(CultureInfo.InvariantCulture)}" : "";
        using JsonDocument document = await Send(origin, HttpMethod.Get,
            $"publications/{identity.PublicationId}/revisions?limit={HistoryPageSize}{cursor}",
            session.Token, null, cancellation).ConfigureAwait(false);
        var data = document.RootElement.GetProperty("data");
        var items = new List<SchoolPublicationVersion>();
        var rows = ReadPublicationArray(data, "items");
        if (rows.GetArrayLength() > HistoryPageSize)
            throw new InvalidDataException("作业历史分页格式不正确。");

        int? previous = beforeRevision;
        foreach (var row in rows.EnumerateArray())
        {
            int revision = ReadPositiveInteger(row, "revision");
            if (RequiredString(row, "publicationId") != identity.PublicationId || revision >= previous)
                throw new InvalidDataException("作业历史与原作业或分页位置不符。");
            previous = revision;
            var snapshot = ObjectProperty(row, "snapshot");
            if (!HasPublicationScope(snapshot, identity) ||
                !snapshot.TryGetProperty("targetWorkspaceIds", out var targets) || targets.ValueKind != JsonValueKind.Array ||
                !targets.EnumerateArray().Any(target => target.ValueKind == JsonValueKind.String &&
                    identity.WorkspaceIds.Contains(target.GetString()!, StringComparer.Ordinal))) continue;

            string actor = OptionalString(row, "actorType") == "CLASSROOM_SCREEN"
                ? ReadActor(row, "screenBinding", "班级大屏") : ReadActor(row, "editor", "");
            items.Add(ReadPublicationVersion(snapshot, row, revision, "createdAt", actor, RequiredString(row, "action")));
        }

        int? next = data.TryGetProperty("nextBeforeRevision", out var nextValue) && nextValue.ValueKind == JsonValueKind.Null
            ? null : ReadPositiveInteger(data, "nextBeforeRevision");
        // The service advances over scanned rows, even when none can be shown to this screen.
        if (next >= beforeRevision || (rows.GetArrayLength() > 0 && next > previous))
            throw new InvalidDataException("作业历史分页没有前进。");
        return new(items.ToArray(), next);
    }

    public static bool IsPublicationRouteId(string? id) => id is { Length: > 0 and <= 191 } &&
        id.All(value => char.IsAsciiLetterOrDigit(value) || value is '-' or '_');

    private static void ValidatePublicationRequest(Uri origin, SchoolScreenSession session, SchoolPublicationIdentity identity)
    {
        if (identity.Origin != origin || identity.BindingId != session.BindingId || identity.SchoolId != session.SchoolId ||
            !IsPublicationRouteId(identity.PublicationId) || string.IsNullOrWhiteSpace(identity.SubjectId) ||
            identity.Revision < 1 || identity.WorkspaceIds.Count == 0 || identity.WorkspaceIds.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("原作业与当前学校或大屏不符。");
    }

    private static bool HasPublicationScope(JsonElement item, SchoolPublicationIdentity identity) =>
        OptionalString(item, "type") == "ASSIGNMENT" && OptionalString(item, "status") == "PUBLISHED" &&
        OptionalString(item, "subjectId") == identity.SubjectId &&
        TryReadDate(OptionalString(item, "boardDate"), out var date) && date == identity.BoardDate;

    private static SchoolPublicationVersion ReadPublicationVersion(JsonElement snapshot, JsonElement info, int revision,
        string timestamp, string actor, string action)
    {
        bool isCertified = info.TryGetProperty("isCertified", out var certified) && certified.ValueKind == JsonValueKind.True;
        var changedAt = ReadPublicationTime(info, timestamp) ?? throw new InvalidDataException("作业版本缺少修改时间。");
        bool isPurged = snapshot.TryGetProperty("purged", out var purged) && purged.ValueKind == JsonValueKind.True;
        if (isPurged && action != "CURRENT")
            return new(revision, "", "", "", "", null, "", null, changedAt, actor, action, isCertified) { IsPurged = true };

        var metadata = ObjectProperty(snapshot, "contentJson");
        var preparation = ObjectProperty(metadata, "preparation");
        string text = OptionalString(snapshot, "content") ?? throw new InvalidDataException("作业版本缺少正文。");
        if (OptionalString(metadata, "kind") == "NO_HOMEWORK" && string.IsNullOrWhiteSpace(text)) text = "今日无作业";
        return new(revision, OptionalString(snapshot, "title") ?? "", text,
            OptionalString(metadata, "optionalContent") ?? "", OptionalString(preparation, "text") ?? "",
            TryReadDate(OptionalString(preparation, "date"), out var date) ? date : null,
            OptionalString(metadata, "submission") ?? "", ReadPublicationTime(snapshot, "dueAt"), changedAt, actor, action, isCertified);
    }

    private static string ReadActor(JsonElement row, string actor, string fallback) =>
        OptionalString(ObjectProperty(row, actor), "name") is { Length: > 0 } name ? name : fallback;

    private static int ReadPositiveInteger(JsonElement source, string name) =>
        source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out int number) && number > 0 ? number : throw new InvalidDataException("作业版本或分页编号无效。");

    private static JsonElement ReadPublicationArray(JsonElement source, string name) =>
        source.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value : throw new InvalidDataException("作业版本目标或分页不完整。");

    private static DateTimeOffset? ReadPublicationTime(JsonElement source, string name)
    {
        if (!source.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        return value.ValueKind == JsonValueKind.String && value.TryGetDateTimeOffset(out var timestamp)
            ? timestamp : throw new InvalidDataException("作业版本时间格式不正确。");
    }
}
