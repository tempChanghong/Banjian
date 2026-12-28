using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Banjian.Views;

namespace Banjian;

internal static class Program
{
    internal const int StudyEditAlreadyRunningExitCode = 3;

    internal static AppBuilder UseBoardDesktop(this AppBuilder builder) =>
        builder.UsePlatformDetect().With(BoardTypography.FontOptions);

    [STAThread]
    private static void Main(string[] args)
    {
        bool boardPreview = args.Contains("--preview-04", StringComparer.Ordinal);
        if (boardPreview && args.Length != 1)
        {
            Environment.ExitCode = 2;
            return;
        }

        if (args.Contains(SchoolAccessPresetStore.ProvisionArgument, StringComparer.Ordinal))
        {
            Environment.ExitCode = args is [SchoolAccessPresetStore.ProvisionArgument, var envelope]
                ? SchoolAccessPresetStore.ProvisionMachine(envelope)
                : 2;
            return;
        }

        if (args.Contains("--study-companion", StringComparer.Ordinal))
        {
            Environment.ExitCode = args is ["--study-companion"] ? StartStudyCompanion() : 2;
            return;
        }

        if (args.Contains("--study-edit", StringComparer.Ordinal))
        {
            if (args is ["--study-edit"]) Environment.ExitCode = StartStudyEdit(DefaultProfile());
            else if (args is ["--study-edit", "--profile", var custom] && ResolveProfile(custom) is { } studyProfile)
                Environment.ExitCode = StartStudyEdit(studyProfile);
            else Environment.ExitCode = 2;
            return;
        }

        int layout = Array.IndexOf(args, "--board-layout");
        var presentation = layout >= 0 && layout + 1 < args.Length && args[layout + 1] == "ledger"
            ? BoardPresentation.Ledger : BoardPresentation.Spread;

        if (boardPreview) presentation = BoardPresentation.Preview;
        bool entryPreview = boardPreview || args.Contains("--vs-entry-preview", StringComparer.Ordinal);
        bool boardOnlyPreview = entryPreview || args.Contains("--vs-local-profile", StringComparer.Ordinal);
        string profile = DefaultProfile();
        int option = Array.IndexOf(args, "--profile");
        if (entryPreview)
        {
            profile = boardPreview
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Banjian-Preview-04")
                : Path.Combine(AppContext.BaseDirectory, "vs-profile", "entry-preview");
        }
        else if (option >= 0)
        {
            if (option + 1 >= args.Length || ResolveProfile(args[option + 1]) is not { } explicitProfile)
            {
                Environment.ExitCode = 2;
                return;
            }
            profile = explicitProfile;
        }
        else if (Array.IndexOf(args, "--vs-local-profile") >= 0)
        {
            profile = Path.Combine(AppContext.BaseDirectory, "vs-profile",
                presentation == BoardPresentation.Ledger ? "ledger" : "spread");
        }

        using var session = new Mutex(true, ComputeProfileMutexName(profile), out bool first);
        if (!first) return;

        AppBuilder.Configure(() => new App
            {
                Profile = profile,
                Presentation = presentation,
                EntryPreview = entryPreview,
                IsAlternateProfile = ComputeProfileMutexName(profile) != ComputeProfileMutexName(DefaultProfile()),
                StartupPolicy = boardOnlyPreview ? StartupLoginPolicy.BoardOnly : StartupLoginPolicy.Auto
            })
            .UseBoardDesktop()
            .StartWithClassicDesktopLifetime([]);
    }

    private static int StartStudyCompanion()
    {
        if (!OperatingSystem.IsWindows() || !Console.IsInputRedirected) return 2;
        using var input = Console.OpenStandardInput();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var session = StudyCompanionSession.ReadAsync(input, deadline.Token).GetAwaiter().GetResult();
            return AppBuilder.Configure(() => new App { Profile = "", StudyCompanion = session })
                .UseBoardDesktop()
                .StartWithClassicDesktopLifetime([]);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            OperationCanceledException or System.Text.Json.JsonException)
        {
            return 2;
        }
    }

    private static int StartStudyEdit(string profile)
    {
        if (!OperatingSystem.IsWindows() || !Console.IsInputRedirected) return 2;
        using var input = Console.OpenStandardInput();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        StudyEditSession editSession;
        try
        {
            editSession = StudyEditSession.ReadAsync(input, deadline.Token).GetAwaiter().GetResult();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            OperationCanceledException or System.Text.Json.JsonException)
        {
            return 2;
        }

        using var mutex = new Mutex(true, ComputeProfileMutexName(profile), out bool first);
        if (!first) return StudyEditAlreadyRunningExitCode;

        return AppBuilder.Configure(() => new App
            {
                Profile = profile,
                StudyEdit = editSession,
                StartupPolicy = StartupLoginPolicy.Auto
            })
            .UseBoardDesktop()
            .StartWithClassicDesktopLifetime([]);
    }

    private static string DefaultProfile() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Banjian");

    private static string? ResolveProfile(string profile)
    {
        if (string.IsNullOrWhiteSpace(profile) || profile.StartsWith("--", StringComparison.Ordinal)) return null;
        try
        {
            return Path.GetFullPath(profile);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string ComputeProfileMutexName(string profile)
    {
        string key = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(profile).ToUpperInvariant())));
        return $"Local\\Banjian-{key}";
    }
}
