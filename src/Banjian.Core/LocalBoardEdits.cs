namespace Banjian.Core;

public sealed class LocalBoardEdits
{
    private sealed record State(SchoolEntryDraft[] Drafts, SchoolEntryDraft[] Applied);

    private readonly LocalJsonFile<State> _file;
    private State _state;
    private bool _dirty;

    public LocalBoardEdits(string profile, DateOnly date, bool preview)
    {
        _file = new(Path.Combine(profile, preview ? "entry-preview-card-edits" : "local-card-edits",
            date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".json"));
        _state = _file.Read(() => new([], []));
        if (!Valid(_state.Drafts) || !Valid(_state.Applied) || _state.Applied.Any(draft => !draft.IsValid))
            throw new InvalidDataException("本机作业修改记录不完整。");
    }

    public SchoolEntryDraft? DraftFor(SchoolEntryChoice choice) => Find(_state.Drafts, choice);
    public SchoolEntryDraft? AppliedFor(SchoolEntryChoice choice) => Find(_state.Applied, choice);

    public void Stage(SchoolEntryDraft draft)
    {
        draft = Normalize(draft);
        _state = _state with { Drafts = [.. Without(_state.Drafts, draft), draft] };
        _dirty = true;
    }

    public void Apply(SchoolEntryDraft draft)
    {
        draft = Normalize(draft);
        if (!draft.IsValid) throw new InvalidDataException("当前作业不能保存。");
        Save(new(Without(_state.Drafts, draft), [.. Without(_state.Applied, draft), draft]));
    }

    public void Flush()
    {
        if (_dirty) Save(_state);
    }

    private void Save(State next)
    {
        _file.Write(next);
        _state = next;
        _dirty = false;
    }

    private static bool Valid(SchoolEntryDraft[]? drafts) => drafts is not null && drafts.All(draft =>
        draft is not null && !string.IsNullOrWhiteSpace(draft.SubjectId) && !string.IsNullOrWhiteSpace(draft.TargetId) &&
        draft.Body is not null && draft.Optional is not null && draft.Bring is not null && draft.BringDate is not null &&
        // Legacy local files predate DueAt, so a missing/null value is valid.
        (draft.DueAt is null || string.IsNullOrWhiteSpace(draft.DueAt) || HomeworkQuickDeadlines.TryParseDueAt(draft.DueAt, out _))) &&
        drafts.Select(draft => (draft.SubjectId, draft.TargetId)).Distinct().Count() == drafts.Length;

    private static SchoolEntryDraft Normalize(SchoolEntryDraft draft) =>
        draft with { DueAt = HomeworkQuickDeadlines.NormalizeDueAt(draft.DueAt) };

    private static SchoolEntryDraft? Find(SchoolEntryDraft[] drafts, SchoolEntryChoice choice) =>
        drafts.FirstOrDefault(draft => draft.SubjectId == choice.SubjectId && draft.TargetId == choice.TargetId);

    private static SchoolEntryDraft[] Without(SchoolEntryDraft[] drafts, SchoolEntryDraft target) =>
        drafts.Where(draft => draft.SubjectId != target.SubjectId || draft.TargetId != target.TargetId).ToArray();
}
