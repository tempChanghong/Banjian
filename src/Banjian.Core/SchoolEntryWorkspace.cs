using System.Security.Cryptography;
using System.Text.Json;

namespace Banjian.Core;

public enum SchoolEntryState { Unsent, Pending, Saved, Rejected }

public sealed record SchoolEntryOperation(Guid RequestId, SchoolEntryDraft Draft, SchoolEntryChoice Choice, SchoolEntryState State,
    bool Recovered = false, string Error = "")
{
    public string? PublicationId { get; init; }
    public string? ReviewFingerprint { get; init; }
    public bool RequestConflict { get; init; }
}

// A deliberate display copy. Autosave can change the editor without exposing unfinished text.
public sealed record LocalDisplay(SchoolEntryChoice Choice, SchoolEntryDraft Draft, long CredentialVersion,
    Guid Id, bool Accepted = false)
{
    public Guid? RequestId { get; init; }
    public string? PublicationId { get; init; }
    public DateTimeOffset? AcceptedAt { get; init; }

    public bool IsResolvedBy(SchoolBoardSnapshot board) => Accepted &&
        (!board.WorkspaceIds.Contains(Choice.TargetId) || PublicationId is { } id &&
            (board.WithdrawnIds.Contains(id) || board.Assignments.Any(a => a.Id == id && board.MatchesTarget(a, Choice))));
}

public sealed record TemporaryTransfer(Guid Id, SchoolEntryScope Destination, string SubjectId);
public sealed record DraftDestination(string SubjectId, string TargetId, long CredentialVersion, bool LocalOnly);

public sealed record SchoolEntryStateFile(SchoolEntryScope Scope, SchoolEntryDraft[] Drafts, SchoolEntryOperation[] Results)
{
    public TemporaryTransfer? Transfer { get; init; }
    public Guid[] CompletedTransfers { get; init; } = [];
    public LocalDisplay[] Displays { get; init; } = [];
    public DraftDestination[] Destinations { get; init; } = [];
    // Older files have IDs only. Names are for recovery display, never for routing a submission.
    public SchoolEntryChoice[] DraftLabels { get; init; } = [];
}

public sealed class SchoolEntryWorkspace
{
    private readonly LocalJsonFile<SchoolEntryStateFile> _file;
    private SchoolEntryStateFile _state;
    private bool _dirty;

    public SchoolEntryScope Scope => _state.Scope;
    public IReadOnlyList<SchoolEntryDraft> Drafts => _state.Drafts;
    public IReadOnlyList<LocalDisplay> Displays => _state.Displays;
    public IReadOnlyList<SchoolEntryOperation> Results => _state.Results;
    public IReadOnlyList<SchoolEntryChoice> DraftLabels => _state.DraftLabels;
    public bool HasUnresolved => _state.Results.Any(item => item.State is SchoolEntryState.Pending or SchoolEntryState.Unsent);
    public bool HasUnresolvedFor(SchoolEntryChoice choice) => HasUnresolvedFor(choice.SubjectId, choice.TargetId);
    public bool HasUnresolvedFor(string subjectId, string targetId) =>
        _state.Results.Any(item => item.Draft.SubjectId == subjectId && item.Draft.TargetId == targetId &&
            item.State is SchoolEntryState.Pending or SchoolEntryState.Unsent);

    public SchoolEntryWorkspace(string profile, SchoolEntryScope scope, IReadOnlyList<SchoolEntryDraft>? initialDrafts = null)
    {
        _file = new(Path.Combine(profile, "school-homework", FileName(scope)));
        var initial = new SchoolEntryStateFile(scope, initialDrafts?.ToArray() ?? [], []);
        _state = _file.Read(() => initial);
        Validate(_state, scope);
        if (_state.Transfer is { } transfer)
        {
            // A power loss can occur between any two file replacements. Resolve the intent
            // before exposing the source again, including on a fully offline restart.
            var destination = new LocalJsonFile<SchoolEntryStateFile>(
                Path.Combine(profile, "school-homework", FileName(transfer.Destination))).ReadExisting();
            if (destination is not null) Validate(destination, transfer.Destination);
            FinishTransfer(transfer, destination?.CompletedTransfers.Contains(transfer.Id) == true);
        }
        // An existing empty file also counts as migrated, so clearing a draft is permanent.
        if (ReferenceEquals(_state, initial) && initial.Drafts.Length > 0)
            Save(initial);
    }

    private static string FileName(SchoolEntryScope scope) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope))) + ".json";

    private static void Validate(SchoolEntryStateFile state, SchoolEntryScope scope)
    {
        if (state.CompletedTransfers is null || state.Transfer is { } transfer &&
            (scope.TermId != "local-only" || transfer.Destination is not { } target || transfer.Id == Guid.Empty ||
             target.SchoolId != scope.SchoolId || target.BindingId != scope.BindingId || target.Date != scope.Date ||
             target.Origin != scope.Origin || target.TermId == "local-only") ||
            state.Scope != scope || state.Drafts is null || state.Results is null ||
            state.Displays is null || state.Displays.Any(d => d is null || d.Id == Guid.Empty ||
                d.CredentialVersion < 1 || d.Choice is null || !IsDraft(d.Draft) || !d.Draft.IsValid ||
                !IsTarget(d.Draft, d.Choice)) ||
            state.Displays.DistinctBy(d => (d.Choice.SubjectId, d.Choice.TargetId)).Count() != state.Displays.Length ||
            state.DraftLabels is null || state.DraftLabels.Any(choice => choice is null) ||
            state.Destinations is null || state.Destinations.Any(item => item is null || item.CredentialVersion < 1) ||
            state.Destinations.DistinctBy(item => (item.SubjectId, item.TargetId)).Count() != state.Destinations.Length ||
            state.Drafts.Any(draft => !IsDraft(draft)) ||
            state.Drafts.Select(draft => (draft.SubjectId, draft.TargetId)).Distinct().Count() != state.Drafts.Length ||
            state.Results.Any(item => item is null || item.RequestId == Guid.Empty || !IsDraft(item.Draft) ||
                !item.Draft.IsValid || item.Choice is null || item.Choice.SubjectId != item.Draft.SubjectId ||
                item.Choice.TargetId != item.Draft.TargetId || !Enum.IsDefined(item.State)) ||
            state.Results.Select(item => item.RequestId).Distinct().Count() != state.Results.Length)
            throw new InvalidDataException("本机作业草稿或原编号记录不完整。");
    }

    public static IEnumerable<SchoolEntryStateFile> DiscoverOtherDates(string profile, SchoolEntryScope scope,
        SchoolEntryScope? temporary = null)
    {
        string directory = Path.Combine(profile, "school-homework");
        if (!Directory.Exists(directory)) yield break;
        string current = FileName(scope);
        string? local = temporary is null ? null : FileName(temporary);
        foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
        {
            string name = Path.GetFileName(path);
            if (name == current || name == local || name.Length != 69 || !name[..64].All(Uri.IsHexDigit)) continue;
            SchoolEntryStateFile? state;
            try
            {
                state = new LocalJsonFile<SchoolEntryStateFile>(path).ReadExisting();
                if (state?.Scope is not { } stored) continue;
                var atCurrentDate = stored with { Date = scope.Date };
                if ((atCurrentDate != scope && atCurrentDate != temporary) || name != FileName(stored)) continue;
                Validate(state, stored);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // A hash alone cannot identify the school or date of an unreadable file.
                continue;
            }
            if (state.Transfer is not null) continue;
            if (state.Drafts.Length > 0 || (state.Scope.TermId == "local-only" && state.Displays.Length > 0) ||
                state.Results.Any(item => item.State is SchoolEntryState.Pending or SchoolEntryState.Unsent))
                yield return state;
        }
    }

    public DraftDestination? Destination(SchoolEntryChoice choice)
    {
        var saved = _state.Destinations.SingleOrDefault(d => d.SubjectId == choice.SubjectId && d.TargetId == choice.TargetId);
        // A display from an older client is already evidence of local intent.
        var display = Displays.SingleOrDefault(d => !d.Accepted && IsTarget(d.Draft, choice));
        return saved ?? (display is null ? null : new(choice.SubjectId, choice.TargetId, display.CredentialVersion, true));
    }

    private DraftDestination[] WithDestination(SchoolEntryChoice choice, long credential, bool localOnly) =>
        [.._state.Destinations.Where(d => d.SubjectId != choice.SubjectId || d.TargetId != choice.TargetId),
            new(choice.SubjectId, choice.TargetId, credential, localOnly)];

    public void ConfirmDestination(SchoolEntryChoice choice, long credential)
    {
        if (credential < 1 || HasUnresolvedFor(choice) ||
            Destination(choice) is null && !Drafts.Any(d => IsTarget(d, choice)))
            throw new InvalidDataException("请先核对班级和提交状态。");
        Save(_state with { Destinations = WithDestination(choice, credential, true) });
    }

    public void Stage(SchoolEntryDraft draft, SchoolEntryChoice? choice = null, long? credential = null, bool localOnly = false)
    {
        var destinations = _state.Destinations;
        if (credential is { } version && choice is not null && IsTarget(draft, choice))
        {
            var prior = Destination(choice);
            if (version < 1 || prior is not null && prior.CredentialVersion != version)
                throw new InvalidDataException("请重新选择班级。");
            destinations = WithDestination(choice, version, localOnly || prior?.LocalOnly == true);
        }
        var other = _state.Drafts.Where(item => !SameTarget(item, draft)).ToArray();
        var labels = _state.DraftLabels.Where(item => !IsTarget(draft, item)).ToArray();
        _state = _state with
        {
            Drafts = draft.HasInput ? [..other, draft] : other,
            Destinations = destinations,
            DraftLabels = draft.HasInput && choice is not null && IsTarget(draft, choice) ? [..labels, choice] : labels
        };
        _dirty = true;
    }

    public void Flush()
    {
        if (_dirty) Save(_state);
    }

    public void Display(SchoolEntryChoice choice, long credentialVersion)
    {
        var draft = Drafts.SingleOrDefault(d => IsTarget(d, choice));
        if (draft is not { IsValid: true } || credentialVersion < 1 || HasUnresolvedFor(choice) ||
            Destination(choice) is { } prior && prior.CredentialVersion != credentialVersion)
            throw new InvalidDataException("请先核对作业内容和提交状态。");
        var previous = Displays.SingleOrDefault(d => IsTarget(d.Draft, choice));
        var display = new LocalDisplay(choice, draft, credentialVersion,
            previous is { Accepted: false } ? previous.Id : Guid.NewGuid());
        Save(_state with { Displays = [..Displays.Where(d => d != previous), display],
            Destinations = WithDestination(choice, credentialVersion, true) });
    }

    public void TransferTo(SchoolEntryWorkspace book, SchoolEntryDraft draft, SchoolEntryChoice choice, long credential)
    {
        var display = Displays.SingleOrDefault(d => SameTarget(d.Draft, draft));
        if (Scope.TermId != "local-only" || book.Scope.TermId == Scope.TermId || credential < 1 ||
            Scope.Origin != book.Scope.Origin || Scope.BindingId != book.Scope.BindingId ||
            Scope.SchoolId != book.Scope.SchoolId || Scope.Date != book.Scope.Date ||
            _state.Transfer is not null || Results.Count != 0 ||
            !(Drafts.Contains(draft) || display?.Draft == draft) || book.HasUnresolvedFor(choice) ||
            book.Drafts.Any(d => IsTarget(d, choice)) || book.Displays.Any(d => IsTarget(d.Draft, choice)))
            throw new InvalidDataException("本机记录已变化，请重新核对。");

        SchoolEntryDraft Map(SchoolEntryDraft d) => d with { SubjectId = choice.SubjectId, TargetId = choice.TargetId };
        var transfer = new TemporaryTransfer(Guid.NewGuid(), book.Scope, draft.SubjectId);
        Save(_state with { Transfer = transfer });
        var target = book._state;
        book.Save(target with
        {
            CompletedTransfers = [..target.CompletedTransfers, transfer.Id],
            Drafts = [..target.Drafts, Map(draft)],
            DraftLabels = [..target.DraftLabels, choice],
            Destinations = book.WithDestination(choice, credential, true),
            Displays = display is null ? target.Displays :
                [..target.Displays, new LocalDisplay(choice, Map(display.Draft), credential, display.Id)]
        });
        FinishTransfer(transfer, true);
    }

    private void FinishTransfer(TemporaryTransfer transfer, bool committed) => Save(_state with
    {
        Transfer = null,
        Drafts = committed ? Drafts.Where(d => d.SubjectId != transfer.SubjectId).ToArray() : _state.Drafts,
        Displays = committed ? Displays.Where(d => d.Choice.SubjectId != transfer.SubjectId).ToArray() : _state.Displays
    });

    public void Withdraw(LocalDisplay display)
    {
        if (!Displays.Contains(display)) return;
        Save(_state with { Displays = Displays.Where(d => d != display).ToArray(),
            Destinations = WithDestination(display.Choice, display.CredentialVersion, true) });
    }

    // Called only for a complete feed request started after the corresponding receipt.
    public void RetireAcceptedDisplays(IReadOnlyCollection<Guid> ids)
    {
        var remaining = Displays.Where(d => !d.Accepted || !ids.Contains(d.Id)).ToArray();
        if (remaining.Length != Displays.Count) Save(_state with { Displays = remaining });
    }

    public SchoolEntryOperation Queue(SchoolEntryChoice choice, SchoolEntryDraft? reviewed = null, string? reviewFingerprint = null)
    {
        var draft = _state.Drafts.SingleOrDefault(item => IsTarget(item, choice));
        if (Scope.TermId == "local-only" || HasUnresolvedFor(choice) || draft is null || !draft.IsValid ||
            Destination(choice)?.LocalOnly == true && reviewed != draft)
            throw new InvalidDataException("当前作业无法发布，原草稿已保留。");
        var queued = new SchoolEntryOperation(Guid.NewGuid(), Normalize(draft), choice, SchoolEntryState.Unsent)
            { ReviewFingerprint = reviewFingerprint };
        // Keep the last settled operation per target, including across application restarts.
        Save(_state with
        {
            Results = [.. _state.Results.Where(item => !IsTarget(item.Draft, choice)), queued]
        });
        return queued;
    }

    public SchoolEntryOperation Begin(Guid requestId, string? reviewFingerprint = null) =>
        Set(requestId, SchoolEntryState.Pending, reviewFingerprint: reviewFingerprint);

    public void Accept(Guid requestId, bool recovered = false, string? publicationId = null, DateTimeOffset? acceptedAt = null) =>
        Set(requestId, SchoolEntryState.Saved, recovered: recovered, publicationId: publicationId, acceptedAt: acceptedAt);

    public void Reject(Guid requestId, string error) => Set(requestId, SchoolEntryState.Rejected, error);

    public void MarkRequestConflict(Guid requestId)
    {
        var current = _state.Results.Single(item => item.RequestId == requestId);
        if (current.State != SchoolEntryState.Pending) throw new InvalidDataException("原编号不在核对中。");
        Save(_state with { Results = _state.Results.Select(item =>
            item.RequestId == requestId ? item with { RequestConflict = true } : item).ToArray() });
    }

    private SchoolEntryOperation Set(Guid requestId, SchoolEntryState state, string error = "", bool recovered = false,
        string? publicationId = null, DateTimeOffset? acceptedAt = null, string? reviewFingerprint = null)
    {
        var current = _state.Results.Single(item => item.RequestId == requestId);
        if (current.State is SchoolEntryState.Saved or SchoolEntryState.Rejected ||
            current.RequestConflict && state != SchoolEntryState.Rejected)
            throw new InvalidDataException("这笔作业已经有明确结果。");
        var updated = current with { State = state, Error = error, Recovered = recovered,
            PublicationId = publicationId, ReviewFingerprint = reviewFingerprint ?? current.ReviewFingerprint };
        Save(_state with
        {
            Results = _state.Results.Select(item => item.RequestId == requestId ? updated : item).ToArray(),
            Displays = state == SchoolEntryState.Saved
                ? Displays.Select(d => !d.Accepted && IsTarget(d.Draft, updated.Choice) && Normalize(d.Draft) == updated.Draft
                    ? d with { Accepted = true, RequestId = requestId, PublicationId = publicationId,
                        AcceptedAt = acceptedAt ?? DateTimeOffset.UtcNow } : d).ToArray()
                : _state.Displays,
            Drafts = state == SchoolEntryState.Saved
                ? _state.Drafts.Where(item => Normalize(item) != Normalize(updated.Draft)).ToArray()
                : _state.Drafts
        });
        return updated;
    }

    private void Save(SchoolEntryStateFile next)
    {
        next = next with
        {
            DraftLabels = next.DraftLabels.Where(label => next.Drafts.Any(d => IsTarget(d, label))).ToArray(),
            Destinations = next.Destinations.Where(item =>
                next.Drafts.Any(d => d.SubjectId == item.SubjectId && d.TargetId == item.TargetId) ||
                next.Displays.Any(d => !d.Accepted && d.Choice.SubjectId == item.SubjectId && d.Choice.TargetId == item.TargetId)).ToArray()
        };
        _file.Write(next);
        _state = next;
        _dirty = false;
    }

    private static bool SameTarget(SchoolEntryDraft lhs, SchoolEntryDraft rhs) => lhs.SubjectId == rhs.SubjectId && lhs.TargetId == rhs.TargetId;

    private static bool IsTarget(SchoolEntryDraft draft, SchoolEntryChoice choice) =>
        draft.SubjectId == choice.SubjectId && draft.TargetId == choice.TargetId;

    private static SchoolEntryDraft Normalize(SchoolEntryDraft draft) => draft with
    {
        Body = draft.Body.Trim(), Optional = draft.Optional.Trim(), Bring = draft.Bring.Trim(),
        BringDate = draft.BringDate.Trim(), DueAt = HomeworkQuickDeadlines.NormalizeDueAt(draft.DueAt)
    };

    private static bool IsDraft(SchoolEntryDraft? draft) =>
        draft is not null && !string.IsNullOrWhiteSpace(draft.SubjectId) && !string.IsNullOrWhiteSpace(draft.TargetId) &&
        draft.Body is not null && draft.Optional is not null && draft.Bring is not null && draft.BringDate is not null &&
        // Legacy local files predate DueAt, so a missing/null value is valid.
        (draft.DueAt is null || string.IsNullOrWhiteSpace(draft.DueAt) || HomeworkQuickDeadlines.TryParseDueAt(draft.DueAt, out _));
}


public static class SchoolEntryContextCache
{
    private static (string Targets, string Disabled) CachePaths(string profile, string origin, SchoolScreenSession session)
    {
        string key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new[] { origin, session.SchoolId, session.BindingId, session.Token })));
        string directory = Path.Combine(profile, "school-homework");
        return (Path.Combine(directory, "targets-" + key + ".json"),
            Path.Combine(directory, "entry-disabled-" + key + ".json"));
    }

    public static SchoolEntryContext LocalCatalogue(string origin, SchoolScreenSession session)
    {
        string key = Path.GetFileNameWithoutExtension(CachePaths("", origin, session).Targets);
        string[] subjects = ["语文", "数学", "英语", "物理", "化学", "生物", "政治", "历史", "地理", "其他"];
        return new(session.SchoolId, "local-only", session.BindingId, key, 1,
            subjects.Select(name => new SchoolEntryChoice($"local:{name}", name, "local-only", "仅本机", false)).ToArray())
            { ClassName = session.ClassName };
    }

    public static SchoolEntryContext? Load(string profile, string origin, SchoolScreenSession session)
    {
        var paths = CachePaths(profile, origin, session);
        var disabled = new LocalJsonFile<SchoolEntryContext>(paths.Disabled).ReadExisting();
        if (disabled is not null)
        {
            if (disabled is not { SupportsPublication: false, Choices.Length: 0 } || !MatchesSession(disabled, session))
                throw new InvalidDataException("本机作业录入停用记录不完整。");
            return WithQuickDeadlines(disabled);
        }

        var context = new LocalJsonFile<SchoolEntryContext>(paths.Targets).ReadExisting();
        if (context is null) return null;
        if (!MatchesSession(context, session) || string.IsNullOrWhiteSpace(context.TermId) ||
            string.IsNullOrWhiteSpace(context.ClassId) || context.Choices.Any(c => c is null ||
                string.IsNullOrWhiteSpace(c.SubjectId) || string.IsNullOrWhiteSpace(c.TargetId) ||
                string.IsNullOrWhiteSpace(c.Subject) || string.IsNullOrWhiteSpace(c.Target)))
            throw new InvalidDataException("本机科目记录不完整或与当前学校不符。");
        return WithQuickDeadlines(context);
    }

    private static SchoolEntryContext WithQuickDeadlines(SchoolEntryContext context) =>
        context.QuickDeadlines is null ? context with { QuickDeadlines = HomeworkQuickDeadlines.Defaults } : context;

    public static void Save(string profile, string origin, SchoolScreenSession session, SchoolEntryContext context)
    {
        var paths = CachePaths(profile, origin, session);
        if (!context.SupportsPublication)
        {
            // A reader can block replacing the old targets file. Store the verified denial separately.
            new LocalJsonFile<SchoolEntryContext>(paths.Disabled).Write(context);
            return;
        }

        // An interrupted restoration must leave the earlier denial in control.
        new LocalJsonFile<SchoolEntryContext>(paths.Targets).Write(context);
        File.Delete(paths.Disabled);
    }

    private static bool MatchesSession(SchoolEntryContext context, SchoolScreenSession session) =>
        context.SchoolId == session.SchoolId && context.BindingId == session.BindingId &&
        context.CredentialVersion > 0 && context.Choices is not null;
}
