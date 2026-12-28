using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Banjian.Core;

namespace Banjian;

internal sealed record SavedNoticeScreen(string Origin, string SchoolCode, string LoginCode, SchoolScreenSession? Session)
{
    internal bool HasCompleteSession => Session is { } session &&
        !string.IsNullOrWhiteSpace(session.Token) && !string.IsNullOrWhiteSpace(session.BindingId) &&
        !string.IsNullOrWhiteSpace(session.SchoolId) && !string.IsNullOrWhiteSpace(session.ClassName);
}

internal enum SavedNoticeState { Missing, Usable, SessionMissing, MalformedOrUnreadable }

internal sealed record NoticeStartupRead(SavedNoticeState State, SavedNoticeScreen? Saved);

internal sealed class SchoolNoticeProfile(string profile)
{
    private const int MaxSessionBytes = 64 * 1024;
    private readonly string _sessionPath = Path.Combine(profile, "notice-screen.dpapi");
    private readonly string _seedPath = Path.Combine(profile, "notice-screen-id");

    public SavedNoticeScreen? Load()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(_sessionPath)) return null;
        byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(_sessionPath), null, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<SavedNoticeScreen>(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    /// <summary>
    /// Read-only startup diagnosis. Unlike <see cref="Load"/>, this never throws for a damaged
    /// profile and never deletes the original file.
    /// </summary>
    public NoticeStartupRead ReadStartup()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(_sessionPath)) return new(SavedNoticeState.Missing, null);
        try
        {
            var file = new FileInfo(_sessionPath);
            if (file.Length is < 1 or > MaxSessionBytes) return new(SavedNoticeState.MalformedOrUnreadable, null);
            byte[] protectedBytes = File.ReadAllBytes(_sessionPath);
            byte[] clear = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            try
            {
                SavedNoticeScreen? saved = JsonSerializer.Deserialize<SavedNoticeScreen>(clear);
                if (saved is null || !SchoolNoticeClient.TryOrigin(saved.Origin, out _) ||
                    string.IsNullOrWhiteSpace(saved.SchoolCode) || string.IsNullOrWhiteSpace(saved.LoginCode) ||
                    saved.SchoolCode.Length > 512 || saved.LoginCode.Length > 512)
                    return new(SavedNoticeState.MalformedOrUnreadable, null);
                if (!saved.HasCompleteSession)
                    return new(SavedNoticeState.SessionMissing, saved);
                return new(SavedNoticeState.Usable, saved);
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            CryptographicException or JsonException or NotSupportedException or ArgumentException or
            InvalidOperationException)
        {
            return new(SavedNoticeState.MalformedOrUnreadable, null);
        }
    }

    public void Save(SavedNoticeScreen connection)
    {
        if (!OperatingSystem.IsWindows()) return;
        byte[] clear = JsonSerializer.SerializeToUtf8Bytes(connection);
        try { SaveFile(_sessionPath, ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public void Forget() => File.Delete(_sessionPath);

    public string Fingerprint(Uri origin, string schoolCode, string loginCode)
    {
        byte[] seed;
        try { seed = File.ReadAllBytes(_seedPath); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            seed = RandomNumberGenerator.GetBytes(32);
            SaveFile(_seedPath, seed);
        }
        if (seed.Length != 32) throw new InvalidDataException("班笺大屏标识损坏。");
        string scope = $"{origin.AbsoluteUri}\n{schoolCode.ToUpperInvariant()}\n{loginCode.ToUpperInvariant()}";
        return Convert.ToHexStringLower(HMACSHA256.HashData(seed, Encoding.UTF8.GetBytes(scope)))[..32];
    }

    internal static void SaveFile(string target, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string pending = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(flushToDisk: true);
            }
            File.Move(pending, target, overwrite: true);
        }
        finally { File.Delete(pending); }
    }
}
