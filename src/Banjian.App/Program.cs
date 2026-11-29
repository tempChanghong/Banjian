using Avalonia;

namespace Banjian;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Banjian");
        int option = Array.IndexOf(args, "--profile");
        if (option >= 0 && option + 1 < args.Length) profile = Path.GetFullPath(args[option + 1]);

        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(profile).ToUpperInvariant())));
        using var session = new Mutex(true, $"Local\\Banjian-{key}", out bool first);
        if (!first) return;

        AppBuilder.Configure(() => new App { Profile = profile })
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime([]);
    }
}
