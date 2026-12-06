namespace Banjian;

internal enum StartupLoginPolicy
{
    BoardOnly,
    Auto
}

internal sealed record StartupSchoolContext
{
    internal StartupSchoolContext(StartupLoginPolicy policy,
        Func<SchoolAccessPreset?>? presetReader = null,
        Func<string, SchoolAccessPreset>? presetImporter = null,
        Func<SchoolAccessPresetReadResult>? presetDetailReader = null)
    {
        Policy = policy;
        PresetDetailReader = presetDetailReader ??
            (presetReader is not null
                ? () => presetReader() is { } preset
                    ? new SchoolAccessPresetReadResult(preset, SchoolAccessPresetReadIssue.None, null)
                    : new SchoolAccessPresetReadResult(null, SchoolAccessPresetReadIssue.None, null)
                : policy == StartupLoginPolicy.Auto
                    ? static () => SchoolAccessPresetStore.ReadForStartupDetailed()
                    : null);
        PresetReader = presetReader ??
            (PresetDetailReader is { } detailed ? () => detailed().Preset : null);
        PresetImporter = presetImporter ?? (policy == StartupLoginPolicy.Auto
            ? static path => SchoolAccessPresetStore.ReadImportedFile(path)
            : null);
    }

    internal StartupLoginPolicy Policy { get; }
    internal Func<SchoolAccessPreset?>? PresetReader { get; }
    internal Func<SchoolAccessPresetReadResult>? PresetDetailReader { get; }
    internal Func<string, SchoolAccessPreset>? PresetImporter { get; }
}
