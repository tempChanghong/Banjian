namespace Banjian.Core;

public sealed record BoardScope(string BindingId, string SchoolId, string TermId, DateOnly Date);
public sealed record Subject(string Id, string Name, string TargetId, string TargetName);
public sealed record Entry(string SubjectId, string TargetId, string Text);
public sealed record Publication(Guid RequestId, Guid BatchId, BoardScope Scope, Entry Entry, bool Confirmed = false);
public sealed record WorkspaceSnapshot(BoardScope Scope, Entry[] Drafts, Publication[] Publications,
    Guid? CurrentBatch = null, bool ShowResults = false);

public interface IHomeworkTransport
{
    Publication? Submit(Publication request);
    Publication? Find(BoardScope scope, Guid requestId);
}

public sealed class HomeworkWorkspace
{
    private readonly LocalJsonFile<WorkspaceSnapshot> _file;
    private readonly IHomeworkTransport _transport;
    private readonly Dictionary<string, Subject> _subjects;
    private WorkspaceSnapshot _snapshot;
    private bool _draftsChanged;

    public BoardScope Scope => _snapshot.Scope;
    public IReadOnlyList<Entry> Drafts => _snapshot.Drafts;
    public IReadOnlyList<Publication> Publications => _snapshot.Publications;
    public IEnumerable<Publication> CurrentResults => _snapshot.Publications.Where(item => item.BatchId == _snapshot.CurrentBatch);
    public bool ShowResults => _snapshot.ShowResults;
    public bool HasPending => _snapshot.Publications.Any(item => !item.Confirmed);

    public HomeworkWorkspace(string profile, BoardScope scope, IEnumerable<Subject> subjects, IHomeworkTransport transport)
    {
        _subjects = subjects.ToDictionary(subject => subject.Id, StringComparer.Ordinal);
        _transport = transport;
        // Each screen, term and board date owns its drafts and uncertain requests.
        string scopeIdentity = System.Text.Json.JsonSerializer.Serialize(scope);
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(scopeIdentity)));
        _file = new(Path.Combine(profile, "boards", $"{key}.json"));
        _snapshot = _file.Read(() => new(scope, [], []));
        if (_snapshot.Scope != scope || _snapshot.Drafts is null || _snapshot.Publications is null ||
            _snapshot.Drafts.Any(entry => !IsKnown(entry)) ||
            _snapshot.Publications.Any(item => item is null || item.Scope != scope || item.RequestId == Guid.Empty ||
                item.BatchId == Guid.Empty || !IsKnown(item.Entry)) ||
            (_snapshot.ShowResults && !CurrentResults.Any()) ||
            _snapshot.Drafts.Select(entry => entry.SubjectId).Distinct(StringComparer.Ordinal).Count() != _snapshot.Drafts.Length ||
            _snapshot.Publications.Select(item => item.RequestId).Distinct().Count() != _snapshot.Publications.Length ||
            _snapshot.Publications.Select(item => (item.BatchId, item.Entry.SubjectId)).Distinct().Count() != _snapshot.Publications.Length ||
            _snapshot.Publications.Any(item => !item.Confirmed && (!_snapshot.ShowResults || item.BatchId != _snapshot.CurrentBatch)))
            throw new InvalidDataException("本机草稿或操作记录与当前看板范围不一致。");
    }

    public void StageText(string subjectId, string text)
    {
        Subject subject = _subjects[subjectId];
        Entry[] drafts = _snapshot.Drafts.Where(item => item.SubjectId != subjectId).ToArray();
        if (!string.IsNullOrWhiteSpace(text))
            drafts = [..drafts, new(subject.Id, subject.TargetId, text)];
        _snapshot = _snapshot with { Drafts = drafts };
        _draftsChanged = true;
    }

    public void FlushDrafts()
    {
        if (_draftsChanged) Save(_snapshot);
    }

    public void Submit()
    {
        if (_snapshot.ShowResults)
            throw new InvalidOperationException("请先核对或收起上一次提交结果。");
        if (_snapshot.Drafts.Length == 0) return;
        Guid batchId = Guid.NewGuid();
        var queued = _subjects.Values
            .Select(subject => Array.Find(_snapshot.Drafts, draft => draft.SubjectId == subject.Id))
            .OfType<Entry>()
            .Select(draft => new Publication(Guid.NewGuid(), batchId, Scope, draft with { Text = draft.Text.Trim() }))
            .ToArray();
        // Persist the complete intent before any submission. Recovery only reads these IDs.
        Save(_snapshot with
        {
            Drafts = [], Publications = [.._snapshot.Publications, ..queued], CurrentBatch = batchId, ShowResults = true
        });

        foreach (Publication request in queued)
        {
            Publication? receipt = _transport.Submit(request);
            if (Matches(request, receipt)) MarkConfirmed(request.RequestId);
        }
    }

    public bool Verify(Guid requestId)
    {
        Publication? request = Array.Find(_snapshot.Publications, item => item.RequestId == requestId);
        if (request is null || request.Confirmed) return request?.Confirmed == true;
        Publication? receipt = _transport.Find(request.Scope, requestId);
        if (!Matches(request, receipt)) return false;
        MarkConfirmed(requestId);
        return true;
    }

    public void Finish()
    {
        if (HasPending) throw new InvalidOperationException("还有作业待核实。");
        Save(_snapshot with { ShowResults = false });
    }

    private bool IsKnown(Entry? entry) => entry is not null &&
        entry.SubjectId is not null && entry.Text is not null &&
        _subjects.TryGetValue(entry.SubjectId, out Subject? subject) && subject.TargetId == entry.TargetId;

    private static bool Matches(Publication request, Publication? receipt) =>
        receipt is { Confirmed: true } && receipt.RequestId == request.RequestId &&
        receipt.BatchId == request.BatchId && receipt.Scope == request.Scope && receipt.Entry == request.Entry;

    private void MarkConfirmed(Guid requestId) =>
        Save(_snapshot with
        {
            Publications = _snapshot.Publications.Select(item =>
                item.RequestId == requestId ? item with { Confirmed = true } : item).ToArray()
        });

    private void Save(WorkspaceSnapshot snapshot)
    {
        _file.Write(snapshot);
        _snapshot = snapshot;
        _draftsChanged = false;
    }
}
