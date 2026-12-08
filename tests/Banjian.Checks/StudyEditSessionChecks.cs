using System.Text;
using System.Text.Json;
using Avalonia;
using Banjian;

internal static class StudyEditSessionChecks
{
    private const string Session = "8f1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d";
    private static readonly Guid SessionId = Guid.Parse(Session);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    internal static void Run()
    {
        CheckMetadataContract();
        CheckValidFrames();
        CheckInvalidFrames();
        CheckWaitForParentExit();
    }

    private static void CheckMetadataContract()
    {
        Require(Banjian.Program.StudyEditAlreadyRunningExitCode == 3,
            "the study-edit already-running exit code is the dedicated value 3");

        Type session = typeof(StudyEditSession);
        Require(session.FullName == "Banjian.StudyEditSession" && session.Namespace == "Banjian" &&
            session.IsClass && session.IsSealed && session.IsNotPublic,
            "the study-edit session keeps its Banjian namespace and metadata-visible type name");
    }

    private static void CheckValidFrames()
    {
        var date = new DateOnly(2026, 12, 8);
        var frame = new StudyEditFrame(SessionId, 120, 80, 1280, 800, date);
        var session = Read(JsonSerializer.Serialize(frame, Web));
        Require(session.Frame == frame && session.Frame.Date == date,
            "a frame with a board date round-trips exactly");
        Require(session.Frame.Placement == new PixelRect(120, 80, 1280, 800),
            "a frame exposes its pixel placement");

        string withoutDate =
            """{"sessionId":"8f1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d","left":-32768,"top":32768,"width":360,"height":240}""";
        var minimal = Read(withoutDate);
        Require(minimal.Frame.Date is null &&
            minimal.Frame.Placement == new PixelRect(-32768, 32768, 360, 240),
            "an omitted date and the minimum accepted bounds parse correctly");

        var bom = Read(JsonSerializer.Serialize(frame, Web), bom: true);
        Require(bom.Frame == frame, "an optional UTF-8 BOM is accepted");
    }

    private static void CheckInvalidFrames()
    {
        RequireInvalid(JsonSerializer.Serialize(new StudyEditFrame(Guid.Empty, 0, 0, 1200, 800), Web),
            "an empty session ID is rejected");
        RequireInvalid(JsonSerializer.Serialize(new StudyEditFrame(SessionId, 0, 0, 359, 800), Web),
            "a width below 360 is rejected");
        RequireInvalid(JsonSerializer.Serialize(new StudyEditFrame(SessionId, 0, 0, 1200, 239), Web),
            "a height below 240 is rejected");

        string unknown = JsonSerializer.Serialize(new
        {
            sessionId = SessionId,
            left = 0,
            top = 0,
            width = 1200,
            height = 800,
            unknown = true
        }, Web);
        RequireInvalid(unknown, "an unknown frame field is rejected");

        using (var trailing = new MemoryStream(Encoding.UTF8.GetBytes(
                   JsonSerializer.Serialize(new StudyEditFrame(SessionId, 0, 0, 1200, 800), Web) + "\n{}")))
        {
            RequireInvalidStream(trailing, "data after the terminating newline is rejected");
        }

        using (var empty = new MemoryStream())
        {
            RequireInvalidStream(empty, "a stream that ends before any frame is rejected");
        }

        using (var unclosed = new MemoryStream(Encoding.UTF8.GetBytes(
                   JsonSerializer.Serialize(new StudyEditFrame(SessionId, 0, 0, 1200, 800), Web))))
        {
            RequireInvalidStream(unclosed, "a stream that ends before its newline is rejected");
        }

        using (var oversized = new MemoryStream(Encoding.UTF8.GetBytes(new string(' ', 64 * 1024 + 1))))
        {
            RequireInvalidStream(oversized, "a frame larger than 64 KiB is rejected");
        }
    }

    private static void CheckWaitForParentExit()
    {
        using var stream = FrameStream(JsonSerializer.Serialize(
            new StudyEditFrame(SessionId, 0, 0, 1200, 800), Web));
        var session = StudyEditSession.ReadAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
        Require(session.WaitForParentExitAsync().Wait(TimeSpan.FromSeconds(2)),
            "waiting for the parent completes as soon as the input stream reaches EOF");

        var disposedStream = FrameStream(JsonSerializer.Serialize(
            new StudyEditFrame(SessionId, 0, 0, 1200, 800), Web));
        var disposedSession = StudyEditSession.ReadAsync(disposedStream, CancellationToken.None)
            .GetAwaiter().GetResult();
        disposedStream.Dispose();
        Require(disposedSession.WaitForParentExitAsync().Wait(TimeSpan.FromSeconds(2)),
            "a disposed parent stream also completes the wait safely");
    }

    private static StudyEditSession Read(string json, bool bom = false)
    {
        using var stream = FrameStream(json, bom);
        return StudyEditSession.ReadAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static MemoryStream FrameStream(string json, bool bom = false)
    {
        byte[] body = Encoding.UTF8.GetBytes(json + "\n");
        if (!bom) return new MemoryStream(body);

        byte[] payload = new byte[body.Length + 3];
        payload[0] = 0xEF;
        payload[1] = 0xBB;
        payload[2] = 0xBF;
        body.CopyTo(payload, 3);
        return new MemoryStream(payload);
    }

    private static void RequireInvalid(string json, string description)
    {
        using var stream = FrameStream(json);
        RequireInvalidStream(stream, description);
    }

    private static void RequireInvalidStream(Stream stream, string description)
    {
        try
        {
            _ = StudyEditSession.ReadAsync(stream, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (InvalidDataException)
        {
            Console.WriteLine("PASS " + description);
            return;
        }

        throw new InvalidOperationException(description);
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
        Console.WriteLine("PASS " + description);
    }
}
