using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Banjian.Core;

public sealed record HomeworkQuickDeadline(string Label, string Time, int? DayOffset = null, string? DateRule = null, int? Weekday = null);

/// <summary>Shared quick-deadline contract used by the classroom screen and the school service.</summary>
public static class HomeworkQuickDeadlines
{
    public static readonly TimeSpan SchoolOffset = TimeSpan.FromHours(8);

    public static readonly HomeworkQuickDeadline[] Defaults =
    [
        new("明早 7:30", "07:30", DayOffset: 1),
        new("明天 12:00", "12:00", DayOffset: 1),
        new("明晚 18:00", "18:00", DayOffset: 1),
        new("后早 7:30", "07:30", DayOffset: 2),
        new("下周一 7:30", "07:30", DateRule: "next-weekday", Weekday: 1),
    ];

    private static readonly Regex Timestamp = new(
        @"^\d{4}-\d{2}-\d{2}[Tt ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?<offset> ?(?:[Zz]|[+-]\d{2}:?\d{2}))?$",
        RegexOptions.CultureInvariant);

    public static HomeworkQuickDeadline[] Sanitize(JsonElement? raw)
    {
        if (raw is null || raw.Value.ValueKind != JsonValueKind.Array) return [.. Defaults];
        var items = raw.Value.EnumerateArray().ToArray();
        if (items.Length is < 1 or > 8) return [.. Defaults];

        var normalized = new HomeworkQuickDeadline[items.Length];
        for (int index = 0; index < items.Length; index++)
        {
            JsonElement item = items[index];
            string label = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("label", out var labelValue) &&
                labelValue.ValueKind == JsonValueKind.String ? labelValue.GetString()!.Trim() : "";
            string time = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("time", out var timeValue) &&
                timeValue.ValueKind == JsonValueKind.String ? timeValue.GetString()!.Trim() : "";
            if (label.Length is < 1 or > 16 || !IsValidTime(time)) return [.. Defaults];

            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("dateRule", out var rule) &&
                rule.ValueKind == JsonValueKind.String && rule.GetString() == "next-weekday")
            {
                if (!TryReadInteger(item, "weekday", out int weekday) || weekday is < 0 or > 6) return [.. Defaults];
                normalized[index] = new(label, time, DateRule: "next-weekday", Weekday: weekday);
            }
            else
            {
                if (!TryReadInteger(item, "dayOffset", out int dayOffset) || dayOffset is < 0 or > 14) return [.. Defaults];
                normalized[index] = new(label, time, DayOffset: dayOffset);
            }
        }
        return normalized;
    }

    public static DateTimeOffset Resolve(HomeworkQuickDeadline preset, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(preset);
        var local = now.ToOffset(SchoolOffset);
        DateTime targetDate;
        if (preset.DateRule == "next-weekday" && preset.Weekday is >= 0 and <= 6)
        {
            int daysUntil = (preset.Weekday.Value - (int)local.DayOfWeek + 7) % 7;
            if (daysUntil == 0) daysUntil = 7;
            targetDate = local.Date.AddDays(daysUntil);
        }
        else
        {
            targetDate = local.Date.AddDays(preset.DayOffset ?? 1);
        }

        if (!TryParseTime(preset.Time, out int hour, out int minute))
            throw new InvalidDataException("快捷截止时间格式不正确。");
        return new DateTimeOffset(targetDate.Year, targetDate.Month, targetDate.Day, hour, minute, 0, SchoolOffset);
    }

    /// <summary>Parses an ISO timestamp without ever depending on the machine's local time zone.</summary>
    public static bool TryParseDueAt(string? value, out DateTimeOffset dueAt)
    {
        dueAt = default;
        if (string.IsNullOrWhiteSpace(value)) return false;
        string text = value.Trim();
        // TryParse alone supplies missing dates from the machine's clock.
        // Supply the school offset before parsing so invalid instants fail here.
        var match = Timestamp.Match(text);
        if (!match.Success) return false;
        if (!match.Groups["offset"].Success) text += "+08:00";
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) ||
            parsed.Year < 2000 || parsed.UtcTicks > DateTime.MaxValue.Ticks - SchoolOffset.Ticks) return false;
        dueAt = parsed;
        return true;
    }

    public static string FormatUtcIso(DateTimeOffset dueAt) =>
        dueAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static string NormalizeDueAt(string? value) => string.IsNullOrWhiteSpace(value) ? "" :
        TryParseDueAt(value, out var parsed) ? FormatUtcIso(parsed) : value.Trim();

    public static bool AreEqual(string? left, string? right)
    {
        bool leftEmpty = string.IsNullOrWhiteSpace(left), rightEmpty = string.IsNullOrWhiteSpace(right);
        if (leftEmpty || rightEmpty) return leftEmpty && rightEmpty;
        if (TryParseDueAt(left, out var leftDue) && TryParseDueAt(right, out var rightDue))
            return leftDue.ToUniversalTime() == rightDue.ToUniversalTime();
        return string.Equals(left, right, StringComparison.Ordinal);
    }

    public static bool AreEqual(DateTimeOffset? left, string? right)
    {
        if (left is null) return string.IsNullOrWhiteSpace(right);
        return TryParseDueAt(right, out var parsed) && left.Value.ToUniversalTime() == parsed.ToUniversalTime();
    }

    public static string FormatDisplay(DateTimeOffset dueAt) =>
        dueAt.ToOffset(SchoolOffset).ToString("M 月 d 日 HH:mm", CultureInfo.InvariantCulture);

    public static string FormatDisplay(string? value) => TryParseDueAt(value, out var parsed) ? FormatDisplay(parsed) : "";

    private static bool TryParseTime(string? value, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        if (value is not { Length: 5 } || value[2] != ':') return false;
        if (value[0] is < '0' or > '2' || value[1] is < '0' or > '9' ||
            value[3] is < '0' or > '5' || value[4] is < '0' or > '9') return false;
        if (value[0] == '2' && value[1] > '3') return false;
        hour = (value[0] - '0') * 10 + (value[1] - '0');
        minute = (value[3] - '0') * 10 + (value[4] - '0');
        return true;
    }

    private static bool IsValidTime(string value) => TryParseTime(value, out _, out _);

    private static bool TryReadInteger(JsonElement item, string name, out int value)
    {
        value = 0;
        return item.ValueKind == JsonValueKind.Object &&
            item.TryGetProperty(name, out var raw) &&
            raw.ValueKind == JsonValueKind.Number &&
            raw.TryGetDouble(out double number) &&
            TryConvertInteger(number, out value);
    }

    private static bool TryConvertInteger(double value, out int number)
    {
        number = 0;
        if (double.IsNaN(value) || double.IsInfinity(value) || value != Math.Truncate(value) ||
            value < int.MinValue || value > int.MaxValue) return false;
        number = (int)value;
        return true;
    }
}
