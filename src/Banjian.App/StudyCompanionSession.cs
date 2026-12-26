using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;

namespace Banjian;

internal sealed class StudyCompanionSession
{
    private const int MaximumFrameBytes = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 8,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly Stream _parent;

    private StudyCompanionSession(Stream parent, StudyBoardFrame board)
    {
        _parent = parent;
        Board = board;
    }

    internal StudyBoardFrame Board { get; }

    internal static async Task<StudyCompanionSession> ReadAsync(Stream parent, CancellationToken token)
    {
        using var frame = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            int count = await parent.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) throw new InvalidDataException("Study board closed before its initial frame.");

            int newline = Array.IndexOf(buffer, (byte)'\n', 0, count);
            int length = newline < 0 ? count : newline;
            if (frame.Length + length > MaximumFrameBytes || newline >= 0 && newline != count - 1)
                throw new InvalidDataException("Invalid study board frame.");

            frame.Write(buffer, 0, length);
            if (newline >= 0) return new(parent, Parse(frame.ToArray()));
        }
    }

    private static StudyBoardFrame Parse(ReadOnlySpan<byte> frame)
    {
        if (frame.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) frame = frame[3..];
        var board = JsonSerializer.Deserialize<StudyBoardFrame>(frame, Json);
        static bool Text(string? value, int limit, bool multiline = false) => value is not null && value.Length <= limit &&
            !value.Any(character => char.IsControl(character) && !(multiline && character is '\r' or '\n' or '\t'));
        if (board is null || board.SessionId == Guid.Empty || board.Date.Year is < 2000 or > 9998 ||
            board.Left is < -32768 or > 32768 || board.Top is < -32768 or > 32768 ||
            board.Width is < 360 or > 16384 || board.Height is < 240 or > 16384 ||
            board.ClassName is { } className && !Text(className, 191) ||
            board.Assignments is null || board.Assignments.Length > 500 ||
            board.Assignments.Any(item => item is null || !Text(item.Id, 191) || item.Id.Length == 0 ||
                !Text(item.Subject, 191) || !Text(item.Title, 191, multiline: true) ||
                !Text(item.Content, MaximumFrameBytes, multiline: true) ||
                item.Group is { } group && !Text(group, 512)) ||
            board.Assignments.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != board.Assignments.Length ||
            board.Notices is { } notices && (notices.Length > 32 || notices.Any(notice => notice is null ||
                !Text(notice.Title, 512) || !Text(notice.Content, MaximumFrameBytes, multiline: true))))
            throw new InvalidDataException("The study board frame is not valid.");

        return board;
    }

    internal async Task WaitForParentExitAsync()
    {
        // EOF, unexpected data, and pipe failure all withdraw this window.
        try { _ = await _parent.ReadAsync(new byte[1]).ConfigureAwait(false); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }
}

internal sealed record StudyBoardFrame(Guid SessionId, DateOnly Date, int Left, int Top, int Width, int Height,
    StudyBoardAssignment[] Assignments, StudyBoardNotice[]? Notices = null, string? ClassName = null)
{
    internal PixelRect Placement => new(Left, Top, Width, Height);
}

internal sealed record StudyBoardAssignment(string Id, string Subject, string Title, string Content, string? Group = null);
internal sealed record StudyBoardNotice(string Title, string Content);
