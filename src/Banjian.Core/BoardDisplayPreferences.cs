namespace Banjian.Core;

public sealed class BoardDisplayPreferences(string profile)
{
    private sealed record Settings(bool LargeDistanceText);

    private readonly LocalJsonFile<Settings> _file = new(Path.Combine(profile, "board-display.json"));

    public bool ReadLargeDistanceText() => _file.ReadExisting()?.LargeDistanceText ?? false;

    public void SaveLargeDistanceText(bool value) => _file.Write(new(value));
}
