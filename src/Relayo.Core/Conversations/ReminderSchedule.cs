using System.Globalization;
using System.Text.RegularExpressions;

namespace Relayo.Core.Conversations;

/// <summary>
/// Когда напомнить — значение действия правила «Поставить напоминание»: «after:&lt;минуты&gt;» — через столько минут
/// после срабатывания, «at:ЧЧ:ММ» — в ближайшее такое время по часовому поясу компании (как в Usedesk:
/// {"value":"delay","offset":"12ч"} и {"value":"time","offset":"09:00"}).
/// </summary>
public static partial class ReminderSchedule
{
    /// <summary>Дальше месяца напоминания не ставятся.</summary>
    public const int MaxMinutes = 30 * 24 * 60;

    public static string After(int minutes) => $"after:{minutes.ToString(CultureInfo.InvariantCulture)}";

    public static string At(TimeOnly time) => $"at:{time.ToString("HH:mm", CultureInfo.InvariantCulture)}";

    /// <summary>Значение в принятом виде (без пробелов, время — ЧЧ:ММ) или null, если оно неверное.</summary>
    public static string? Normalize(string? value)
    {
        value = value?.Trim();
        if (value is null)
            return null;
        if (value.StartsWith("after:", StringComparison.Ordinal)
            && int.TryParse(value["after:".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            && minutes is > 0 and <= MaxMinutes)
            return After(minutes);
        if (value.StartsWith("at:", StringComparison.Ordinal) && Clock().Match(value["at:".Length..]) is { Success: true } m)
            return At(new TimeOnly(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)));
        return null;
    }

    /// <summary>Когда сработает напоминание, поставленное сейчас. «at:» — сегодня, если время ещё не прошло, иначе завтра.</summary>
    public static DateTimeOffset? Next(string? value, DateTimeOffset now, TimeZoneInfo zone)
    {
        var normalized = Normalize(value);
        if (normalized is null)
            return null;
        if (normalized.StartsWith("after:", StringComparison.Ordinal))
            return now.AddMinutes(int.Parse(normalized["after:".Length..], CultureInfo.InvariantCulture));

        var time = TimeOnly.ParseExact(normalized["at:".Length..], "HH:mm", CultureInfo.InvariantCulture);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        for (var day = 0; day <= 2; day++)
        {
            var wall = DateOnly.FromDateTime(local.DateTime).AddDays(day).ToDateTime(time);
            // Время, которого нет из-за перевода часов, сдвигаем на час вперёд.
            if (zone.IsInvalidTime(wall))
                wall = wall.AddHours(1);
            var at = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
            if (at > now)
                return at;
        }
        return null;
    }

    [GeneratedRegex(@"^([01]?\d|2[0-3]):([0-5]\d)$")]
    private static partial Regex Clock();
}
