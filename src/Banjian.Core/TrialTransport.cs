namespace Banjian.Core;

public sealed class TrialTransport(string profile) : IHomeworkTransport
{
    private readonly LocalJsonFile<Publication[]> _ledger = new(Path.Combine(profile, "trial-receipts.json"));

    public Publication? Submit(Publication request)
    {
        Publication[] entries = _ledger.Read(() => []);
        Publication? existing = Array.Find(entries, item => item.RequestId == request.RequestId);
        if (existing is not null)
        {
            if (existing.BatchId != request.BatchId || existing.Scope != request.Scope || existing.Entry != request.Entry)
                throw new InvalidDataException("同一操作编号不能用于不同内容。");
            return existing;
        }

        Publication received = request with { Confirmed = true };
        _ledger.Write([..entries, received]);
        // The simulator commits one subject and drops its reply. Lookup remains read-only.
        return request.Entry.SubjectId == "physics" ? null : received;
    }

    public Publication? Find(BoardScope scope, Guid requestId) =>
        Array.Find(_ledger.Read(() => []), item => item.Scope == scope && item.RequestId == requestId);
}
