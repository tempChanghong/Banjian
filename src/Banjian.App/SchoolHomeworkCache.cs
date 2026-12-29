using System.Security.Cryptography;
using System.Text.Json;
using Banjian.Core;

namespace Banjian;

// A scoped board copy can seed a local draft. It is never a verified edit version or a receipt.
internal sealed record CachedHomework(DateOnly Date, DateTimeOffset ObservedAt, BoardCard[] Cards,
    string[]? WorkspaceIds = null);

internal sealed class SchoolHomeworkCache
{
    private sealed record Archive(DateOnly SavedOn, CachedHomework[] Days, bool Quarantined = false);
    internal bool Quarantined { get; private set; }
    private const int MaxBytes = 16 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { IgnoreReadOnlyProperties = true };
    private readonly Dictionary<DateOnly, CachedHomework> _days = [];
    private readonly string _path;
    private readonly byte[] _entropy;
    private DateOnly _today;

    internal SchoolHomeworkCache(string profile, SavedNoticeScreen screen, SchoolEntryContext context, DateOnly today)
    {
        _today = today;
        _path = Path.Combine(profile, "school-homework", "board-v1.dpapi");
        var key = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Origin = new Uri(screen.Origin).AbsoluteUri, context.SchoolId, context.BindingId,
            context.TermId, context.ClassId, context.CredentialVersion, screen.Session!.Token
        });
        try { _entropy = SHA256.HashData(key); }
        finally { CryptographicOperations.ZeroMemory(key); }
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var file = new FileInfo(_path);
            if (!file.Exists || file.Length > MaxBytes) return;
            byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(_path), _entropy, DataProtectionScope.CurrentUser);
            Archive? archive;
            try { archive = JsonSerializer.Deserialize<Archive>(clear, Options); }
            finally { CryptographicOperations.ZeroMemory(clear); }
            if (archive?.Days is not { Length: <= 7 } days || archive.SavedOn > today ||
                days.Any(day => day?.Cards is null || day.Cards.Any(card => card is null))) return;
            Quarantined = archive.Quarantined;
            foreach (var day in days)
                if (InWindow(day.Date)) _days[day.Date] = day;
            if (_days.Count != days.Length) Persist();
        }
        catch (Exception error) when (StorageFailure(error)) { /* A damaged copy cannot block local entry. */ }
    }

    private static bool StorageFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or CryptographicException or JsonException;

    private bool InWindow(DateOnly date) => _today.DayNumber - date.DayNumber is >= 0 and < 7;
    internal CachedHomework? Find(DateOnly date) => Quarantined ? null : _days.GetValueOrDefault(date);

    internal void Quarantine()
    {
        if (Quarantined) return;
        Quarantined = true;
        Persist();
    }

    // Only the main feed, after a fresh binding check, can release previously hidden dates.
    internal void Revalidate(IReadOnlySet<string> visible)
    {
        if (!Quarantined) return;
        foreach (var day in _days.Values.ToArray())
            if (day.WorkspaceIds is not { Length: > 0 } ids || !visible.SetEquals(ids))
                _days.Remove(day.Date);
        Quarantined = false;
        Persist();
    }

    internal void RollTo(DateOnly today)
    {
        if (_today == today) return;
        bool backwards = today < _today;
        _today = today;
        foreach (var day in _days.Keys.Where(day => backwards || !InWindow(day)).ToArray())
            _days.Remove(day);
        Persist();
    }

    internal void Remember(CachedHomework day)
    {
        if (!InWindow(day.Date)) return;
        // The board polls every 15 seconds. Flush changes immediately, and otherwise once per displayed minute.
        bool unchanged = _days.TryGetValue(day.Date, out var last) &&
            last.ObservedAt.ToUnixTimeSeconds() / 60 == day.ObservedAt.ToUnixTimeSeconds() / 60 &&
            (last.WorkspaceIds is null ? day.WorkspaceIds is null :
                day.WorkspaceIds is not null && last.WorkspaceIds.SequenceEqual(day.WorkspaceIds)) &&
            last.Cards.SequenceEqual(day.Cards);
        _days[day.Date] = day;
        if (!unchanged) Persist();
    }

    internal void ApplyRemovals(TrashJournal journal)
    {
        foreach (var day in _days.Values.ToArray())
        {
            var cards = day.Cards.Where(row => !journal.IsRemoved(row.RecordId, day.Date, row.SchoolRevision)).ToArray();
            if (cards.Length != day.Cards.Length) Remember(day with { Cards = cards });
        }
    }

    internal void Clear()
    {
        Quarantined = false;
        _days.Clear();
        Persist();
    }

    private void Persist()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            if (_days.Count == 0 && !Quarantined) { File.Delete(_path); return; }
            var clear = JsonSerializer.SerializeToUtf8Bytes(new Archive(_today, [.. _days.Values], Quarantined), Options);
            try
            {
                if (clear.Length > MaxBytes) { File.Delete(_path); return; }
                var bytes = ProtectedData.Protect(clear, _entropy, DataProtectionScope.CurrentUser);
                SchoolNoticeProfile.SaveFile(_path, bytes);
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
        catch (Exception error) when (StorageFailure(error))
        {
            // Do not resurrect an older board on restart after a failed replacement (e.g. an empty read).
            try { File.Delete(_path); }
            catch (Exception cleanup) when (StorageFailure(cleanup)) { }
        }
    }
}
