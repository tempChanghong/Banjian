using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Banjian.Core;

public enum SchoolPublicationEditState { Pending, NotFound, Saved, Rejected }

public sealed record SchoolPublicationEditDraft(SchoolPublicationVersion Baseline, SchoolEntryDraft Draft,
    string SubjectLabel = "", string TargetLabel = "");

public sealed record SchoolPublicationEditResult(SchoolPublicationEditOperation Operation, SchoolPublicationEditState State,
    SchoolPublicationEditReceipt? Receipt = null, string Error = "", bool Recovered = false,
    string SubjectLabel = "", string TargetLabel = "")
{
    public bool RequestConflict { get; init; }
}

public sealed record UnreadableSchoolPublicationEditWorkspace(DateOnly Date, string Path, string Message, bool IsTransient);

public sealed record SchoolPublicationEditDiscovery(IReadOnlyList<SchoolPublicationEditWorkspace> Workspaces,
    IReadOnlyList<UnreadableSchoolPublicationEditWorkspace> Unreadable);

public sealed class SchoolPublicationEditWorkspace
{
    // Keep the raw baseline metadata in the edit journal without serializing it on public history views.
    private sealed record StagedEdit(SchoolPublicationIdentity Original, SchoolPublicationVersion Version,
        JsonElement? Metadata, SchoolEntryDraft Draft, string SubjectLabel, string TargetLabel)
    {
        public SchoolEntryDraft? Displayed { get; init; }
        public long DisplayCredential { get; init; }
        public SchoolPublicationEditDraft ToDraft() => new(
            Version with { EditIdentity = Original, OriginalEditMetadata = Metadata }, Draft, SubjectLabel, TargetLabel);
    }

    private sealed record StateFile(SchoolEntryScope Scope, StagedEdit[] Drafts, SchoolPublicationEditResult[] Results);

    private readonly LocalJsonFile<StateFile> _file;
    private StateFile _state;
    private bool _dirty;

    public SchoolEntryScope Scope => _state.Scope;
    public IReadOnlyList<SchoolPublicationEditDraft> Drafts => _state.Drafts.Select(edit => edit.ToDraft()).ToArray();
    public IReadOnlyList<SchoolPublicationEditDraft> UnsentDrafts => EnumerateUnsentDrafts().Select(edit => edit.ToDraft()).ToArray();
    public IReadOnlyList<SchoolPublicationEditResult> Results => Array.AsReadOnly(_state.Results);
    public bool HasUnresolved => _state.Results.Any(Unresolved);

    public SchoolPublicationEditWorkspace(string profile, SchoolEntryScope scope)
    {
        if (!ValidScope(scope)) throw new InvalidDataException("作业修改范围不完整。");
        _file = new(Path.Combine(ScopeDirectory(profile, scope), scope.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json"));
        _state = _file.Read(() => new(scope, [], []));
        ValidateFile(scope);
        // A new process always checks an unresolved original number before offering another send.
        _state = _state with
        {
            Drafts = _state.Drafts.Select(draft => draft with { Original = FreezeIdentity(draft.Original) }).ToArray(),
            Results = _state.Results.Select(result => result with
            {
                Operation = FreezeOperation(result.Operation),
                State = result.State == SchoolPublicationEditState.NotFound ? SchoolPublicationEditState.Pending : result.State
            }).ToArray()
        };
    }

    public static SchoolPublicationEditWorkspace? FindPendingWorkspace(string profile, SchoolEntryScope scope) =>
        DiscoverPendingWorkspaces(profile, scope).Workspaces.FirstOrDefault();

    public static IReadOnlyList<SchoolPublicationEditWorkspace> FindPendingWorkspaces(string profile, SchoolEntryScope scope) =>
        DiscoverPendingWorkspaces(profile, scope).Workspaces;

    public static IReadOnlyList<SchoolPublicationEditWorkspace> FindRecoverableWorkspaces(string profile, SchoolEntryScope scope) =>
        DiscoverRecoverableWorkspaces(profile, scope).Workspaces;

    public static SchoolPublicationEditDiscovery DiscoverPendingWorkspaces(string profile, SchoolEntryScope scope) =>
        DiscoverWorkspaces(profile, scope, workspace => workspace.HasUnresolved);

    public static SchoolPublicationEditDiscovery DiscoverRecoverableWorkspaces(string profile, SchoolEntryScope scope) =>
        DiscoverWorkspaces(profile, scope, workspace => workspace.HasUnresolved || workspace.UnsentDrafts.Count > 0);

    private static SchoolPublicationEditDiscovery DiscoverWorkspaces(string profile, SchoolEntryScope scope,
        Func<SchoolPublicationEditWorkspace, bool> include)
    {
        var workspaces = new List<SchoolPublicationEditWorkspace>();
        var unreadable = new List<UnreadableSchoolPublicationEditWorkspace>();
        foreach (var (date, path) in EnumerateWorkspaceFiles(profile, scope))
        {
            try
            {
                var workspace = new SchoolPublicationEditWorkspace(profile, scope with { Date = date });
                if (include(workspace)) workspaces.Add(workspace);
            }
            catch (Exception error) when (IsUnreadable(error))
            {
                // A damaged or temporarily locked date never hides the other healthy dates and is never rewritten.
                unreadable.Add(new(date, path, error.Message, error is IOException or UnauthorizedAccessException));
            }
        }
        return new(workspaces.ToArray(), unreadable.ToArray());
    }

    private static bool IsUnreadable(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException;

    private static IEnumerable<(DateOnly Date, string Path)> EnumerateWorkspaceFiles(string profile, SchoolEntryScope scope)
    {
        if (!ValidScope(scope)) throw new InvalidDataException("作业修改范围不完整。");
        string directory = ScopeDirectory(profile, scope);
        string[] paths;
        try { paths = Directory.GetFiles(directory, "*.json"); }
        catch (DirectoryNotFoundException) { paths = []; }
        foreach (string path in paths.OrderDescending(StringComparer.Ordinal))
        {
            if (!DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date)) continue;
            yield return (date, path);
        }
    }

    private IEnumerable<StagedEdit> EnumerateUnsentDrafts()
    {
        var pending = _state.Results.Where(Unresolved).Select(result => TargetOf(result.Operation)).ToHashSet();
        return _state.Drafts.Where(edit => !pending.Contains(TargetOf(edit)) &&
            (edit.Displayed is not null || HasDraftChanges(edit.Version, edit.Draft)));
    }

    public static bool HasDraftChanges(SchoolPublicationVersion baseline, SchoolEntryDraft draft)
    {
        return draft.Body != baseline.Content ||
            draft.Optional.Trim() != (baseline.Optional?.Trim() ?? "") ||
            draft.Bring.Trim() != (baseline.Bring?.Trim() ?? "") ||
            !string.IsNullOrWhiteSpace(draft.Bring) && draft.BringDate.Trim() !=
                (baseline.BringDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "") ||
            !HomeworkQuickDeadlines.AreEqual(baseline.DueAt, draft.DueAt);
    }

    private static string ScopeDirectory(string profile, SchoolEntryScope scope)
    {
        string key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope with { Date = default })));
        return Path.Combine(profile, "school-homework-edits", key);
    }

    public SchoolPublicationEditDraft? FindDraft(string publicationId, string targetId) =>
        StoredDraft((publicationId, targetId))?.ToDraft();

    public SchoolEntryDraft? DisplayedEdit(string publicationId, string targetId, int revision, long credential) =>
        StoredDraft((publicationId, targetId)) is { } edit && edit.Version.Revision == revision &&
        edit.DisplayCredential == credential ? edit.Displayed : null;

    public void DisplayEdit(string publicationId, string targetId, long credential)
    {
        var edit = StoredDraft((publicationId, targetId));
        if (credential <= 0 || edit is null || !edit.Draft.IsValid || !EnumerateUnsentDrafts().Contains(edit))
            throw new InvalidDataException("当前修改暂时不能在本机展示。");
        var updated = edit with { Displayed = HasDraftChanges(edit.Version, edit.Draft) ? edit.Draft : null,
            DisplayCredential = credential };
        Save(_state with { Drafts = _state.Drafts.Select(row => ReferenceEquals(row, edit) ? updated : row).ToArray() });
    }

    public SchoolPublicationEditResult? FindResult(string publicationId, string targetId) =>
        _state.Results.SingleOrDefault(result => TargetOf(result.Operation) == (publicationId, targetId));

    public bool DiscardUnsentDraft(string publicationId, string targetId)
    {
        var target = (publicationId, targetId);
        if (!EnumerateUnsentDrafts().Any(edit => TargetOf(edit) == target)) return false;

        Save(_state with { Drafts = _state.Drafts.Where(edit => TargetOf(edit) != target).ToArray() });
        return true;
    }

    public void Stage(SchoolPublicationVersion baseline, SchoolEntryDraft draft, string subjectLabel = "", string targetLabel = "",
        bool persistImmediately = false)
    {
        if (baseline.EditIdentity is not { } original || baseline.Revision != original.Revision || baseline.IsPurged ||
            !ValidDraft(draft) || draft.SubjectId != original.SubjectId || !ValidOriginal(original, draft.TargetId, Scope) ||
            subjectLabel is null || targetLabel is null ||
            !ValidMetadata(baseline.OriginalEditMetadata))
            throw new InvalidDataException("作业修改草稿与当前日期、版本或班组不符。");
        var target = (original.PublicationId, draft.TargetId);
        if (_state.Results.Any(result => TargetOf(result.Operation) == target && Unresolved(result)))
            throw new InvalidDataException("请先核对该作业已有的原修改编号。");

        var stripped = baseline with { EditIdentity = null, OriginalEditMetadata = null };
        var updated = new StagedEdit(FreezeIdentity(original), stripped, baseline.OriginalEditMetadata?.Clone(), draft, subjectLabel, targetLabel);
        if (StoredDraft(target) is { } previous && previous.Original == original)
            updated = updated with { Displayed = previous.Displayed, DisplayCredential = previous.DisplayCredential };
        var next = _state with { Drafts = [.. _state.Drafts.Where(edit => TargetOf(edit) != target), updated] };
        if (persistImmediately) Save(next);
        else
        {
            _state = next;
            _dirty = true;
        }
    }

    public SchoolPublicationEditResult Queue(SchoolPublicationEditOperation operation)
    {
        if (!ValidOperation(operation, Scope)) throw new InvalidDataException("待发送的原作业修改不完整。");
        var target = TargetOf(operation);
        var draft = StoredDraft(target);
        if (draft is null || !draft.Draft.IsValid || draft.Original != operation.Original ||
            !PayloadMatchesDraft(operation, draft.Draft) || _state.Results.Any(result =>
                result.Operation.RequestId == operation.RequestId || TargetOf(result.Operation) == target && Unresolved(result)))
            throw new InvalidDataException("当前作业修改无法发送，原草稿已保留。");

        var pending = new SchoolPublicationEditResult(FreezeOperation(operation),
            SchoolPublicationEditState.Pending, SubjectLabel: draft.SubjectLabel, TargetLabel: draft.TargetLabel);
        Save(_state with { Results = [.. _state.Results.Where(result => TargetOf(result.Operation) != target), pending] });
        return pending;
    }

    public void MarkRequestConflict(Guid requestId) =>
        Update(RequireUnresolved(requestId) with { State = SchoolPublicationEditState.Pending, RequestConflict = true });

    public SchoolPublicationEditResult MarkNotFound(Guid requestId)
    {
        var current = RequireUnresolved(requestId);
        if (current.RequestConflict) throw new InvalidDataException("冲突编号不能重发。");
        return Update(current with { State = SchoolPublicationEditState.NotFound });
    }

    public void BeginReceiptCheck(Guid requestId)
    {
        var current = RequireUnresolved(requestId);
        // A missing receipt only authorizes retry until the next check or restart.
        if (current.State == SchoolPublicationEditState.NotFound)
            _state = WithResult(current with { State = SchoolPublicationEditState.Pending });
    }

    public SchoolPublicationEditResult BeginRetry(Guid requestId)
    {
        var current = RequireUnresolved(requestId);
        if (current.RequestConflict || current.State != SchoolPublicationEditState.NotFound)
            throw new InvalidDataException("再次发送前须先查无原编号回执。");
        return Update(current with { State = SchoolPublicationEditState.Pending });
    }

    public SchoolPublicationEditResult Accept(Guid requestId, SchoolPublicationEditReceipt receipt, bool recovered = false)
    {
        var current = RequireUnresolved(requestId);
        if (current.RequestConflict || !receipt.Matches(current.Operation)) throw new InvalidDataException("修改回执与原编号或作业范围不符。");
        return Update(current with { State = SchoolPublicationEditState.Saved, Receipt = receipt, Recovered = recovered });
    }

    public SchoolPublicationEditResult Reject(Guid requestId, string error)
    {
        if (string.IsNullOrWhiteSpace(error)) throw new InvalidDataException("请保留该次修改未保存的原因。");
        return Update(RequireUnresolved(requestId) with { State = SchoolPublicationEditState.Rejected, Error = error });
    }

    public void Flush()
    {
        if (_dirty) Save(_state);
    }

    private SchoolPublicationEditResult RequireUnresolved(Guid requestId) =>
        _state.Results.SingleOrDefault(result => result.Operation.RequestId == requestId && Unresolved(result)) ??
        throw new InvalidDataException("本机没有这笔待核对的作业修改。");

    private StagedEdit? StoredDraft((string PublicationId, string TargetId) target) =>
        _state.Drafts.SingleOrDefault(edit => TargetOf(edit) == target);

    private SchoolPublicationEditResult Update(SchoolPublicationEditResult updated)
    {
        Save(WithResult(updated));
        return updated;
    }

    private StateFile WithResult(SchoolPublicationEditResult updated) => _state with
    {
        Results = _state.Results.Select(result => result.Operation.RequestId == updated.Operation.RequestId ? updated : result).ToArray(),
        Drafts = updated.State == SchoolPublicationEditState.Saved
            ? _state.Drafts.Where(edit => TargetOf(edit) != TargetOf(updated.Operation)).ToArray()
            : _state.Drafts
    };

    private void Save(StateFile next)
    {
        _file.Write(next);
        _state = next;
        _dirty = false;
    }

    private void ValidateFile(SchoolEntryScope scope)
    {
        if (_state.Scope != scope || _state.Drafts is null || _state.Results is null ||
            _state.Drafts.Any(edit => !ValidStoredDraft(edit, scope)) ||
            _state.Results.Any(result => !ValidResult(result, scope)) ||
            _state.Drafts.DistinctBy(TargetOf).Count() != _state.Drafts.Length ||
            _state.Results.DistinctBy(result => TargetOf(result.Operation)).Count() != _state.Results.Length ||
            _state.Results.DistinctBy(result => result.Operation.RequestId).Count() != _state.Results.Length ||
            _state.Results.Where(Unresolved).Any(result => StoredDraft(TargetOf(result.Operation)) is not { } draft ||
                result.Operation.Original != draft.Original || !PayloadMatchesDraft(result.Operation, draft.Draft)))
            throw new InvalidDataException("本机作业修改或原编号记录不完整。");
    }

    private static bool ValidStoredDraft(StagedEdit? edit, SchoolEntryScope scope) =>
        edit is { Version: { IsPurged: false }, SubjectLabel: not null, TargetLabel: not null } &&
        ValidDraft(edit.Draft) && ValidMetadata(edit.Metadata) && ValidOriginal(edit.Original, edit.Draft.TargetId, scope) &&
        (edit.Displayed is null || edit.DisplayCredential > 0 && ValidDraft(edit.Displayed) && edit.Displayed.IsValid &&
            edit.Displayed.TargetId == edit.Draft.TargetId && edit.Displayed.SubjectId == edit.Draft.SubjectId) &&
        edit.Version.Revision == edit.Original.Revision && edit.Original.SubjectId == edit.Draft.SubjectId;

    private static bool ValidResult(SchoolPublicationEditResult? result, SchoolEntryScope scope) =>
        result is { Error: not null, SubjectLabel: not null, TargetLabel: not null } && ValidOperation(result.Operation, scope) &&
        (result.State switch
        {
            SchoolPublicationEditState.Saved => result.Receipt?.Matches(result.Operation) == true && result.Error.Length == 0,
            SchoolPublicationEditState.Rejected => result.Receipt is null && !result.Recovered && result.Error.Length > 0,
            SchoolPublicationEditState.Pending or SchoolPublicationEditState.NotFound =>
                result.Receipt is null && !result.Recovered && result.Error.Length == 0,
            _ => false
        });

    private static bool ValidScope(SchoolEntryScope scope) => SchoolNoticeClient.TryOrigin(scope.Origin, out var origin) &&
        origin.AbsoluteUri == scope.Origin && new[] { scope.SchoolId, scope.TermId, scope.ClassId, scope.BindingId }
            .All(value => !string.IsNullOrWhiteSpace(value)) && scope.Date != default;

    private static bool ValidOriginal(SchoolPublicationIdentity? original, string targetId, SchoolEntryScope scope) =>
        original is { Origin.IsAbsoluteUri: true, Revision: > 0, PublicationId: not null, WorkspaceIds: not null } &&
        original.Origin.AbsoluteUri == scope.Origin && original.SchoolId == scope.SchoolId && original.BindingId == scope.BindingId &&
        original.BoardDate == scope.Date && SchoolNoticeClient.IsPublicationRouteId(original.PublicationId) &&
        !string.IsNullOrWhiteSpace(original.SubjectId) && !string.IsNullOrWhiteSpace(targetId) &&
        original.WorkspaceIds.Contains(targetId, StringComparer.Ordinal) && !original.WorkspaceIds.Any(string.IsNullOrWhiteSpace);

    private static bool ValidOperation(SchoolPublicationEditOperation? operation, SchoolEntryScope scope) =>
        operation is not null && operation.Scope == scope && operation.RequestId != Guid.Empty &&
        ValidOriginal(operation.Original, operation.TargetWorkspaceId, scope) && !string.IsNullOrWhiteSpace(operation.Content) &&
        operation.ContentJson.ValueKind == JsonValueKind.Object &&
        (!operation.IncludeDueAt || string.IsNullOrWhiteSpace(operation.DueAt) ||
            HomeworkQuickDeadlines.TryParseDueAt(operation.DueAt, out _));

    private static bool ValidDraft(SchoolEntryDraft? draft) => draft is not null && !string.IsNullOrWhiteSpace(draft.SubjectId) &&
        !string.IsNullOrWhiteSpace(draft.TargetId) && draft.Body is not null && draft.Optional is not null &&
        draft.Bring is not null && draft.BringDate is not null &&
        // Legacy local files predate DueAt, so a missing/null value is valid.
        (draft.DueAt is null || string.IsNullOrWhiteSpace(draft.DueAt) || HomeworkQuickDeadlines.TryParseDueAt(draft.DueAt, out _));

    private static bool PayloadMatchesDraft(SchoolPublicationEditOperation operation, SchoolEntryDraft draft)
    {
        // Legacy operations without IncludeDueAt must not be compared against a field they never sent.
        if (operation.IncludeDueAt && !HomeworkQuickDeadlines.AreEqual(operation.DueAt, draft.DueAt)) return false;
        var metadata = operation.ContentJson;
        if (operation.Content != draft.Body || StringField(metadata, "optionalContent") != draft.Optional.Trim()) return false;
        if (string.IsNullOrWhiteSpace(draft.Bring)) return !metadata.TryGetProperty("preparation", out _);
        return metadata.TryGetProperty("preparation", out var bring) && bring.ValueKind == JsonValueKind.Object &&
            StringField(bring, "text") == draft.Bring.Trim() && StringField(bring, "date") == draft.BringDate.Trim();
    }

    private static string? StringField(JsonElement value, string name) => !value.TryGetProperty(name, out var field) ? "" :
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static bool ValidMetadata(JsonElement? metadata) => metadata is null or { ValueKind: JsonValueKind.Object or JsonValueKind.Null };

    private static SchoolPublicationIdentity FreezeIdentity(SchoolPublicationIdentity identity) =>
        identity with { WorkspaceIds = Array.AsReadOnly(identity.WorkspaceIds.ToArray()) };

    private static SchoolPublicationEditOperation FreezeOperation(SchoolPublicationEditOperation operation) =>
        operation with { Original = FreezeIdentity(operation.Original), ContentJson = operation.ContentJson.Clone() };

    private static bool Unresolved(SchoolPublicationEditResult result) =>
        result.State is SchoolPublicationEditState.Pending or SchoolPublicationEditState.NotFound;

    private static (string, string) TargetOf(StagedEdit edit) => (edit.Original.PublicationId, edit.Draft.TargetId);
    private static (string, string) TargetOf(SchoolPublicationEditOperation operation) => (operation.Original.PublicationId, operation.TargetWorkspaceId);
}
