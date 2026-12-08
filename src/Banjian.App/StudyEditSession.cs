using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;

namespace Banjian;

internal sealed class StudyEditSession
{
    private const int MaximumFrameBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 8,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly Stream _parent;

    private StudyEditSession(Stream parent, StudyEditFrame frame)
    {
        _parent = parent;
        Frame = frame;
    }

    internal StudyEditFrame Frame { get; }

    internal static async Task<StudyEditSession> ReadAsync(Stream parent, CancellationToken token)
    {
        using var frame = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            int count;
            try
            {
                count = await parent.ReadAsync(buffer, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException error) when (token.IsCancellationRequested)
            {
                throw new InvalidDataException("Study edit frame was not received in time.", error);
            }

            if (count == 0) throw new InvalidDataException("Study edit session closed before its initial frame.");

            int newline = Array.IndexOf(buffer, (byte)'\n', 0, count);
            int length = newline < 0 ? count : newline;
            if (frame.Length + length > MaximumFrameBytes || newline >= 0 && newline != count - 1)
                throw new InvalidDataException("Invalid study edit frame.");

            frame.Write(buffer, 0, length);
            if (newline >= 0) return new(parent, Parse(frame.ToArray()));
        }
    }

    private static StudyEditFrame Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) bytes = bytes[3..];
        StudyEditFrame? frame;
        try
        {
            frame = JsonSerializer.Deserialize<StudyEditFrame>(bytes, Json);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The study edit frame is not valid.", error);
        }

        if (frame is null || frame.SessionId == Guid.Empty ||
            frame.Left is < -32768 or > 32768 ||
            frame.Top is < -32768 or > 32768 ||
            frame.Width is < 360 or > 16384 ||
            frame.Height is < 240 or > 16384 ||
            frame.Date is { } date && (date.Year is < 2000 or > 9998))
            throw new InvalidDataException("The study edit frame is not valid.");

        return frame;
    }

    internal async Task WaitForParentExitAsync()
    {
        // EOF, unexpected data, and pipe failure all withdraw this window.
        try { _ = await _parent.ReadAsync(new byte[1]).ConfigureAwait(false); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }
}

internal sealed record StudyEditFrame(Guid SessionId, int Left, int Top, int Width, int Height, DateOnly? Date = null)
{
    internal PixelRect Placement => new(Left, Top, Width, Height);
}
