using Avalonia;
using Banjian.Views;

namespace Banjian;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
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

        int layout = Array.IndexOf(args, "--board-layout");
        var presentation = layout >= 0 && layout + 1 < args.Length && args[layout + 1] == "ledger"
            ? BoardPresentation.Ledger : BoardPresentation.Spread;

        bool entryPreview = args.Contains("--vs-entry-preview", StringComparer.Ordinal);
        bool boardOnlyPreview = entryPreview || args.Contains("--vs-local-profile", StringComparer.Ordinal);
        string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Banjian");
        int option = Array.IndexOf(args, "--profile");
        if (entryPreview)
        {
            profile = Path.Combine(AppContext.BaseDirectory, "vs-profile", "entry-preview");
        }
        else if (option >= 0 && option + 1 < args.Length)
        {
            profile = Path.GetFullPath(args[option + 1]);
        }
        else if (Array.IndexOf(args, "--vs-local-profile") >= 0)
        {
            profile = Path.Combine(AppContext.BaseDirectory, "vs-profile",
                presentation == BoardPresentation.Ledger ? "ledger" : "spread");
        }

        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(profile).ToUpperInvariant())));
        using var session = new Mutex(true, $"Local\\Banjian-{key}", out bool first);
        if (!first) return;

        AppBuilder.Configure(() => new App
            {
                Profile = profile,
                Presentation = presentation,
                EntryPreview = entryPreview,
                StartupPolicy = boardOnlyPreview ? StartupLoginPolicy.BoardOnly : StartupLoginPolicy.Auto
            })
            .UsePlatformDetect()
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
                .UsePlatformDetect()
                .StartWithClassicDesktopLifetime([]);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
            OperationCanceledException or System.Text.Json.JsonException)
        {
            return 2;
        }
    }
}
