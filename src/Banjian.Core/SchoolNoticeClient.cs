using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Banjian.Core;

public sealed record SchoolScreenSession(string Token, string BindingId, string SchoolId, string ClassName);

public sealed record SchoolNotice(string Id, int Revision, string Title, string Content, string Priority,
    string Source, string Scope, DateTimeOffset PublishAt, DateTimeOffset? ExpiresAt)
{
    public bool IsUrgent => Priority == "URGENT";
    public bool IsImportant => Priority == "IMPORTANT";

    public string PriorityLabel => Priority switch
    {
        "URGENT" => "紧急", "IMPORTANT" => "重要", "MINOR" => "次要", _ => "普通"
    };

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? "学校通知" : Title;
    public string Metadata => string.Join(" · ", new[] { PriorityLabel, Scope, Source }
        .Where(value => !string.IsNullOrWhiteSpace(value)));
}

public sealed record SchoolAssignment(string Id, string SubjectId, string Subject, string Title, string Content,
    string CourseGroups, DateTimeOffset? DueAt, string Optional, string Bring, DateOnly? BringDate, string Submission,
    DateTimeOffset PublishAt)
{
    public SchoolPublicationIdentity? Publication { get; init; }
    public string Correction { get; init; } = "";
    public bool NoHomework { get; init; }
    public bool ConflictingHomework { get; init; }
}

public sealed record SchoolPreparation(string PublicationId, DateOnly BoardDate, DateOnly Date,
    string Subject, string CourseGroups, string Items)
{
    // Only compare known single destinations within the current screen's scope.
    public int? Revision { get; init; }
    public string? SubjectId { get; init; }
    public string? SingleWorkspaceId { get; init; }
}

public sealed record SchoolBoardSnapshot(DateOnly Date, SchoolAssignment[] Assignments, SchoolNotice[] Notices,
    DateTimeOffset GeneratedAt, DateTimeOffset? NextTransitionAt)
{
    public bool SupportsNoticeDelivery { get; init; }
    public IReadOnlyList<SchoolPreparation> Preparations { get; init; } = [];
    public bool IncludesPreparations { get; init; }
    public IReadOnlySet<string> WorkspaceIds { get; init; } = new HashSet<string>();
    public IReadOnlyDictionary<string, string[]> AssignmentTargets { get; init; } = new Dictionary<string, string[]>();
    public IReadOnlySet<string> WithdrawnIds { get; init; } = new HashSet<string>();

    public bool MatchesTarget(SchoolAssignment assignment, SchoolEntryChoice choice) =>
        assignment.SubjectId == choice.SubjectId && AssignmentTargets.TryGetValue(assignment.Id, out var targets) &&
        targets.Contains(choice.TargetId, StringComparer.Ordinal);
    public DateTimeOffset ObservedAt { get; init; } = GeneratedAt;
}

public sealed class SchoolNoticeException(HttpStatusCode status, string code, TimeSpan? retryAfter = null) : Exception(code)
{
    public HttpStatusCode Status { get; } = status;
    public string Code { get; } = code;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public bool IsBindingRevoked { get; internal init; }
    internal JsonElement? TrashConflict { get; init; }
    public bool IsKvFailure { get; internal init; }
    public bool IsBrowserScreenRetired => IsKvFailure && Status == HttpStatusCode.Gone && Code == "BROWSER_SCREEN_RETIRED";
}

/// <summary>Native classroom screen client. Browser access to these endpoints has retired.</summary>
public sealed partial class SchoolNoticeClient(HttpClient http, TimeProvider? timeProvider = null)
{
    private const string ScreenRoot = "api/v2/classroom-screens/";
    private const int PageSize = 100;
    private const int MaxPages = 20;
    private static readonly TimeSpan MaxClockDifference = TimeSpan.FromMinutes(1);
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public static bool TryOrigin(string? input, out Uri origin)
    {
        if (Uri.TryCreate(input?.Trim(), UriKind.Absolute, out Uri? candidate) &&
            candidate.Scheme == Uri.UriSchemeHttps && candidate.UserInfo.Length == 0 &&
            candidate.AbsolutePath == "/" && candidate.Query.Length == 0 && candidate.Fragment.Length == 0)
        {
            origin = candidate;
            return true;
        }
        origin = null!;
        return false;
    }

    public async Task<SchoolScreenSession> LoginAsync(Uri origin, string schoolCode, string loginCode, string pin,
        string deviceFingerprint, CancellationToken cancellation)
    {
        using JsonDocument data = await Send(origin, HttpMethod.Post, "login", null,
            JsonContent.Create(new { schoolCode, loginCode, pin, deviceFingerprint }), cancellation).ConfigureAwait(false);
        JsonElement result = data.RootElement.GetProperty("data");
        JsonElement binding = result.GetProperty("binding");
        string token = RequiredString(result, "token");
        if (token.Length > 512 || token.Any(char.IsWhiteSpace)) throw new InvalidDataException("大屏凭据格式不正确。");
        return new(token, RequiredString(binding, "id"), RequiredString(binding, "schoolId"),
            RequiredString(binding.GetProperty("administrativeClass"), "name"));
    }

    private sealed class PageChangedException : Exception;

    private static async Task<T> ReadConsistentPagesAsync<T>(Func<Task<T>> read, CancellationToken cancellation)
    {
        try { return await read().ConfigureAwait(false); }
        catch (PageChangedException) { cancellation.ThrowIfCancellationRequested(); }
        try { return await read().ConfigureAwait(false); }
        catch (PageChangedException) { throw new InvalidDataException("学校数据连续变化，请稍后刷新。"); }
    }

    private static string? CheckPageVersion(JsonElement result, int page, string? previous, bool required)
    {
        string? version = null;
        if (required || result.TryGetProperty("pageVersion", out _))
        {
            version = RequiredString(result, "pageVersion");
            if (version.Length != 64 || !version.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("分页版本格式不正确。");
        }
        if (page > 0 && previous != version) throw new PageChangedException();
        return version;
    }

    public Task<SchoolBoardSnapshot> ReadAsync(Uri origin, SchoolScreenSession session, DateOnly date,
        CancellationToken cancellation) =>
        ReadConsistentPagesAsync(() => ReadBoardPagesAsync(origin, session, date, cancellation), cancellation);

    private async Task<SchoolBoardSnapshot> ReadBoardPagesAsync(Uri origin, SchoolScreenSession session, DateOnly date,
        CancellationToken cancellation)
    {
        var notices = new List<SchoolNotice>();
        var assignments = new List<SchoolAssignment>();
        var visibleTargets = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var withdrawn = new HashSet<string>(StringComparer.Ordinal);
        var preparations = new List<(SchoolPreparation Item, DateTimeOffset Published)>();
        bool? includesPreparations = null;
        int? expectedCount = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string>? scope = null;
        DateTimeOffset generatedAt = default;
        DateTimeOffset? observedAt = null;
        long observedTimestamp = 0;
        DateTimeOffset? transition = null;
        string cursor = "";
        string? version = null;
        bool supportsDelivery = true;
        for (int page = 0; page < MaxPages; page++)
        {
            using JsonDocument document = await Send(origin, HttpMethod.Get,
                $"feed?boardDate={date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}&includePreparations=true&limit={PageSize}&afterId={Uri.EscapeDataString(cursor)}", session.Token, null, cancellation).ConfigureAwait(false);
            JsonElement result = document.RootElement.GetProperty("data");
            if (ReadDate(RequiredString(result, "boardDate")) != date)
                throw new InvalidDataException("服务端返回了其他日期的作业板。");
            var pageScope = result.GetProperty("workspaceIds").EnumerateArray()
                .Select(item => item.GetString() ?? throw new InvalidDataException("通知范围格式不正确。"))
                .ToHashSet(StringComparer.Ordinal);
            if (pageScope.Count == 0 || pageScope.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException("缺少通知范围。");
            if (scope is not null && !scope.SetEquals(pageScope))
                throw new SchoolNoticeException(HttpStatusCode.Conflict, "BOARD_SCOPE_CHANGED");
            scope = pageScope;
            version = CheckPageVersion(result, page, version, required: false);
            supportsDelivery &= result.TryGetProperty("banjianNoticeDelivery", out var delivery) &&
                delivery.ValueKind == JsonValueKind.True;
            bool hasFlag = result.TryGetProperty("includesPreparations", out var flag);
            if (hasFlag && flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("需带清单的读取范围格式不正确。");
            bool extended = hasFlag && flag.GetBoolean();
            if (includesPreparations.HasValue && extended != includesPreparations.Value)
                throw new InvalidDataException("需带清单的读取范围发生变化。");
            includesPreparations = extended;
            if (result.TryGetProperty("total", out var total))
            {
                if (total.ValueKind != JsonValueKind.Number || !total.TryGetInt32(out int count) || count < 0 || expectedCount is { } previousCount && count != previousCount)
                    throw new InvalidDataException("作业板分页数量发生变化。");
                expectedCount = count;
            }
            generatedAt = result.GetProperty("generatedAt").GetDateTimeOffset();
            long timestamp = _time.GetTimestamp();
            var receivedAt = _time.GetUtcNow();
            var apparentAge = receivedAt - generatedAt;
            // A nearby local clock accounts for transfer time. A large discrepancy might be clock skew.
            var estimate = apparentAge > TimeSpan.Zero && apparentAge <= MaxClockDifference ? receivedAt : generatedAt;
            if (observedAt is { } previous)
            {
                var previousNow = previous + _time.GetElapsedTime(observedTimestamp, timestamp);
                if (previousNow > estimate) estimate = previousNow;
            }
            observedAt = estimate;
            observedTimestamp = timestamp;
            DateTimeOffset? next = OptionalTime(result, "nextTransitionAt");
            if (next.HasValue && (!transition.HasValue || next.Value < transition.Value)) transition = next;
            string? lastId = null;
            int rows = 0;
            foreach (JsonElement item in result.GetProperty("items").EnumerateArray())
            {
                string id = RequiredString(item, "id");
                if (++rows > PageSize || !seen.Add(id)) throw new InvalidDataException("作业板分页重复或超限。");
                lastId = id;
                string status = RequiredString(item, "status");
                if (status == "WITHDRAWN") withdrawn.Add(id);
                if (status != "PUBLISHED") continue;
                string type = RequiredString(item, "type");
                if (type == "NOTICE" && ReadNotice(item, id, scope) is { } notice)
                    notices.Add(notice);
                else if (type == "ASSIGNMENT")
                {
                    var sourceDate = ReadDate(RequiredString(item, "boardDate"));
                    if (sourceDate != date && !extended) continue;
                    if (ReadAssignment(item, id, scope, origin, session, sourceDate, out var targets) is not { } assignment) continue;
                    if (sourceDate == date)
                    {
                        assignments.Add(assignment);
                        visibleTargets.Add(id, targets);
                    }
                    if (assignment.BringDate is { } day && day >= date && !string.IsNullOrWhiteSpace(assignment.Bring))
                        preparations.Add((new(id, sourceDate, day, assignment.Subject, assignment.CourseGroups,
                            assignment.Bring) { Revision = assignment.Publication?.Revision, SubjectId = assignment.SubjectId,
                            SingleWorkspaceId = targets.Length == 1 ? targets[0] : null }, assignment.PublishAt));
                }
            }
            string? nextCursor = result.GetProperty("nextAfterId").GetString();
            if (nextCursor is null)
            {
                if (expectedCount is { } expected && seen.Count != expected)
                    throw new InvalidDataException("作业板分页尚未完整返回。");
                var current = assignments.Where(item => item.PublishAt <= generatedAt).ToArray();
                // Mark both sides of a disagreement. A board may show them on separate pages.
                var conflicts = current.SelectMany(item => visibleTargets[item.Id]
                        .Select(target => (item.SubjectId, target, item.NoHomework)))
                    .GroupBy(row => (row.SubjectId, row.target))
                    .Where(group => group.Any(row => row.NoHomework) && group.Any(row => !row.NoHomework))
                    .Select(group => group.Key).ToHashSet();
                return new(date,
                    current.Select(item => visibleTargets[item.Id].Any(target => conflicts.Contains((item.SubjectId, target)))
                            ? item with { ConflictingHomework = true } : item)
                        .OrderBy(item => item.CourseGroups.Length > 0)
                        .ThenBy(item => item.DueAt ?? DateTimeOffset.MaxValue)
                        .ThenBy(item => item.PublishAt).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray(),
                    notices.Where(item => item.PublishAt <= generatedAt &&
                        (item.ExpiresAt is null || item.ExpiresAt > estimate))
                    .OrderByDescending(item => PriorityWeight(item.Priority))
                    .ThenByDescending(item => item.PublishAt).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray(),
                    generatedAt, transition)
                {
                    ObservedAt = estimate,
                    SupportsNoticeDelivery = supportsDelivery,
                    IncludesPreparations = extended,
                    WorkspaceIds = pageScope,
                    AssignmentTargets = visibleTargets,
                    WithdrawnIds = withdrawn,
                    Preparations = preparations.Where(p => p.Published <= generatedAt).Select(p => p.Item)
                        .OrderBy(p => p.Date).ThenBy(p => p.BoardDate).ThenBy(p => p.PublicationId, StringComparer.Ordinal).ToArray()
                };
            }
            if (rows != PageSize || nextCursor != lastId || !cursors.Add(nextCursor))
                throw new InvalidDataException("作业板分页位置不正确。");
            cursor = nextCursor;
        }
        throw new InvalidDataException("作业板超过本次读取上限。");
    }

    private async Task<JsonDocument> Send(Uri origin, HttpMethod method, string path, string? token, HttpContent? body,
        CancellationToken cancellation, string root = ScreenRoot, JsonValueKind dataKind = JsonValueKind.Object,
        bool terminalRejection = false, int? expectedRevision = null)
    {
        if (!TryOrigin(origin.AbsoluteUri, out _)) throw new ArgumentException("服务器地址须为 HTTPS 站点根地址。");
        using var request = new HttpRequestMessage(method, new Uri(origin, root + path)) { Content = body };
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(new ProductHeaderValue("Banjian")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        if (token is not null) request.Headers.Add("X-Classworks-Screen-Token", token);
        if (terminalRejection) request.Headers.Add("X-Classworks-Publication-Terminality", "1");
        if (expectedRevision is { } revision)
            request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{revision.ToString(CultureInfo.InvariantCulture)}\""));
        using HttpResponseMessage response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string code = "NOTICE_HTTP_FAILED";
            bool kvFailure = false;
            JsonElement? conflict = null;
            try
            {
                using JsonDocument error = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellation),
                    cancellationToken: cancellation).ConfigureAwait(false);
                if (error.RootElement.ValueKind == JsonValueKind.Object &&
                    error.RootElement.TryGetProperty("code", out var remoteCode) && remoteCode.ValueKind == JsonValueKind.String)
                {
                    code = remoteCode.GetString() ?? code;
                    kvFailure = string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase) &&
                        error.RootElement.TryGetProperty("success", out var successFlag) && successFlag.ValueKind == JsonValueKind.False;
                    if (kvFailure && code == "HOMEWORK_TRASH_CONFLICT" &&
                        error.RootElement.TryGetProperty("details", out var details)) conflict = details.Clone();
                }
            }
            catch (JsonException) { }
            RetryConditionHeaderValue? retryAfter = response.Headers.RetryAfter;
            TimeSpan? retryDelay = retryAfter?.Delta ?? (retryAfter?.Date - _time.GetUtcNow());
            if (retryDelay < TimeSpan.Zero) retryDelay = TimeSpan.Zero;
            throw new SchoolNoticeException(response.StatusCode, code, retryDelay)
            {
                TrashConflict = conflict,
                IsKvFailure = kvFailure,
                IsBindingRevoked = kvFailure && token is not null && root == ScreenRoot &&
                    (response.StatusCode, code) is (HttpStatusCode.Unauthorized, "SCREEN_TOKEN_INVALID") or
                        (HttpStatusCode.Conflict, "SCREEN_BINDING_INACTIVE")
            };
        }
        JsonDocument document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellation),
            cancellationToken: cancellation).ConfigureAwait(false);
        if (document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True &&
            document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == dataKind)
            return document;
        document.Dispose();
        throw new InvalidDataException("服务端未返回有效的通知数据。");
    }

    private static SchoolAssignment? ReadAssignment(JsonElement item, string id, HashSet<string> scope,
        Uri origin, SchoolScreenSession session, DateOnly boardDate, out string[] workspaces)
    {
        workspaces = [];
        JsonElement[] linkedTargets = item.GetProperty("targets").EnumerateArray()
            .Where(target => scope.Contains(RequiredString(target, "workspaceId")))
            .ToArray();
        if (linkedTargets.Length == 0) return null;
        var matching = linkedTargets.Select(target => target.GetProperty("workspace"));
        string groups = string.Join("、", matching.Where(workspace => OptionalString(workspace, "type") == "COURSE_GROUP")
            .Select(workspace => RequiredString(workspace, "name")).Distinct(StringComparer.Ordinal));
        JsonElement subject = item.GetProperty("subject");
        string subjectId = RequiredString(subject, "id");
        JsonElement metadata = ObjectProperty(item, "contentJson");
        JsonElement preparation = ObjectProperty(metadata, "preparation");
        string text = OptionalString(item, "content") ?? "";
        if (OptionalString(metadata, "kind") == "NO_HOMEWORK" && string.IsNullOrWhiteSpace(text)) text = "今日无作业";
        string? bringDate = OptionalString(preparation, "date");
        workspaces = linkedTargets.Select(target => RequiredString(target, "workspaceId"))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var assignment = new SchoolAssignment(id, subjectId, RequiredString(subject, "name"), OptionalString(item, "title") ?? "",
            text, groups, OptionalTime(item, "dueAt"), OptionalString(metadata, "optionalContent") ?? "",
            OptionalString(preparation, "text") ?? "", TryReadDate(bringDate, out var date) ? date : null,
            OptionalString(metadata, "submission") ?? "", item.GetProperty("publishAt").GetDateTimeOffset())
        {
            Correction = OptionalString(metadata, "correctionReason") ?? "",
            NoHomework = OptionalString(metadata, "kind") == "NO_HOMEWORK" &&
                metadata.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number &&
                version.TryGetInt32(out int number) && number == 1 && OptionalString(item, "title") == "今日无作业" &&
                text == "本日该科目无作业。" && OptionalTime(item, "dueAt") is null
        };
        if (item.TryGetProperty("revision", out var revisionValue) && revisionValue.ValueKind == JsonValueKind.Number &&
            revisionValue.TryGetInt32(out int revision) && revision > 0 && IsPublicationRouteId(id))
        {
            assignment = assignment with
            {
                Publication = new(id, subjectId, boardDate, session.SchoolId, session.BindingId,
                    Array.AsReadOnly(workspaces), revision) { Origin = origin }
            };
        }
        return assignment;
    }

    private static JsonElement ObjectProperty(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Object ? value : default;

    private static DateOnly ReadDate(string value)
    {
        if (TryReadDate(value, out var date)) return date;
        throw new InvalidDataException("作业板日期格式不正确。");
    }

    private static bool TryReadDate(string? value, out DateOnly date)
    {
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return true;
        if (!DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var instant) ||
            instant.UtcDateTime.TimeOfDay != TimeSpan.Zero) return false;
        date = DateOnly.FromDateTime(instant.UtcDateTime);
        return true;
    }

    private static SchoolNotice? ReadNotice(JsonElement item, string id, HashSet<string> scope)
    {
        var matching = new List<string>();
        foreach (JsonElement target in item.GetProperty("targets").EnumerateArray())
        {
            if (!scope.Contains(RequiredString(target, "workspaceId"))) continue;
            matching.Add(RequiredString(target.GetProperty("workspace"), "name"));
        }
        if (matching.Count == 0) return null;
        string author = item.TryGetProperty("author", out JsonElement by) && by.ValueKind == JsonValueKind.Object
            ? OptionalString(by, "name") ?? "" : "";
        return new(id, item.GetProperty("revision").GetInt32(), OptionalString(item, "title") ?? "",
            item.GetProperty("content").GetString() ?? throw new InvalidDataException("缺少通知正文。"),
            RequiredString(item, "priority"), author, string.Join("、", matching.Distinct(StringComparer.Ordinal)),
            item.GetProperty("publishAt").GetDateTimeOffset(), OptionalTime(item, "expiresAt"));
    }

    private static string RequiredString(JsonElement item, string name) => OptionalString(item, name) is { Length: > 0 } value
        ? value : throw new InvalidDataException("缺少通知必要字段。");

    private static string? OptionalString(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? OptionalTime(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.GetDateTimeOffset() : null;

    private static int PriorityWeight(string priority) => priority switch { "URGENT" => 3, "IMPORTANT" => 2, "NORMAL" => 1, _ => 0 };
}
