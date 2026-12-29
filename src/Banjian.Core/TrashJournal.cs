using System.Security.Cryptography;
using System.Text.Json;

namespace Banjian.Core;

// One outstanding operation per binding and class. The disk record cannot supply a body,
// a server credential or a review token, and is never used to initiate a POST.
public sealed class TrashJournal
{
    private sealed record Removal(string Id, DateOnly Date, int Revision);
    private sealed record State(TrashOperation? Pending, Removal[] Removed, bool RequestConflict = false);
    private readonly LocalJsonFile<State> _file;
    private State _state;
    public SchoolEntryScope Scope { get; }
    public TrashOperation? Pending => _state.Pending;
    public bool RequestConflict => _state.RequestConflict;

    public TrashJournal(string profile, SchoolEntryScope scope)
    {
        Scope = scope with { Date = default };
        var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Scope)));
        _file = new(Path.Combine(profile, "school-homework", $"trash-{key}.json"));
        _state = _file.Read(() => new(null, []));
        if (_state.Pending is { } op && (op.Scope is null || (op.Scope with { Date = default }) != Scope ||
            op.RequestId == Guid.Empty || op.Revision <= 0 || !SchoolNoticeClient.IsPublicationRouteId(op.PublicationId) ||
            op.Restore && !SchoolNoticeClient.IsPublicationRouteId(op.TrashId)) ||
            _state.Removed is null || _state.Removed.Any(r => r is null || !SchoolNoticeClient.IsPublicationRouteId(r.Id)))
            throw new InvalidDataException("回收站记录不完整。");
    }

    public void Begin(TrashOperation operation)
    {
        if (Pending is not null || (operation.Scope with { Date = default }) != Scope)
            throw new InvalidOperationException("请先核对原操作。");
        Save(_state with { Pending = operation });
    }

    public void MarkRequestConflict(TrashOperation operation)
    {
        if (operation != Pending) throw new InvalidOperationException("操作编号不符。");
        Save(_state with { RequestConflict = true });
    }

    public void Finish(TrashOperation operation, TrashReceipt? receipt, DateOnly today)
    {
        if (operation != Pending) throw new InvalidOperationException("操作编号不符。");
        if (RequestConflict && receipt is not null) throw new InvalidDataException("冲突编号不能证明操作成功。");
        var rows = _state.Removed.Where(row => today.DayNumber - row.Date.DayNumber < 7).ToList();
        if (receipt is not null && !operation.Restore)
        {
            rows.RemoveAll(r => r.Id == operation.PublicationId && r.Date == operation.Scope.Date);
            rows.Add(new(operation.PublicationId, operation.Scope.Date, receipt.DeletedRevision));
        }
        Save(new(null, [.. rows]));
    }

    public bool IsRemoved(string id, DateOnly date, int? revision) =>
        _state.Removed.Any(row => row.Id == id && row.Date == date && (revision ?? 0) <= row.Revision);

    public SchoolBoardSnapshot Filter(SchoolBoardSnapshot board)
    {
        if (_state.Removed.Length == 0) return board;
        var hidden = board.Assignments.Where(a => IsRemoved(a.Id, board.Date, a.Publication?.Revision))
            .Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var prep in board.Preparations)
            if (IsRemoved(prep.PublicationId, prep.BoardDate, prep.Revision)) hidden.Add(prep.PublicationId);
        return hidden.Count == 0 ? board : Without(board, hidden);
    }

    private static SchoolBoardSnapshot Without(SchoolBoardSnapshot board, HashSet<string> hidden) => board with
    {
        Assignments = board.Assignments.Where(a => !hidden.Contains(a.Id)).ToArray(),
        Preparations = board.Preparations.Where(p => !hidden.Contains(p.PublicationId)).ToArray(),
        AssignmentTargets = board.AssignmentTargets.Where(pair => !hidden.Contains(pair.Key)).ToDictionary(),
    };

    private void Save(State next)
    {
        _file.Write(next);
        _state = next;
    }
}
