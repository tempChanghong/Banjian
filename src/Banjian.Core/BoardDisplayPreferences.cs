namespace Banjian.Core;

public sealed class BoardDisplayPreferences(string profile)
{
    public sealed record Settings(bool LargeDistanceText = false, bool DockLeft = false);

    private readonly LocalJsonFile<Settings> _file = new(Path.Combine(profile, "board-display.json"));

    public Settings Read() => _file.ReadExisting() ?? new();

    public void Save(Settings value) => _file.Write(value);
}
