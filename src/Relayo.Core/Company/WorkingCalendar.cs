using System.Globalization;

namespace Relayo.Core.Company;

/// <summary>
/// День графика работы офиса («Settings → Office hours», как в Usedesk): рабочий ли, начало и конец («ЧЧ:ММ»; конец
/// «23:59» — до полуночи), перерыв.
/// </summary>
public sealed record WorkingDay(bool Enabled, string Start, string End, bool HasBreak = false, string? BreakStart = null,
    string? BreakEnd = null);

/// <summary>
/// Рабочее время компании в её часовом поясе: по нему SLA с «учитывать рабочее время» считает сроки. Дни — с понедельника.
/// Без БД, поэтому легко тестируется.
/// </summary>
public sealed class WorkingCalendar
{
    /// <summary>Сколько дней вперёд искать рабочее время: страховка от графика без рабочих дней.</summary>
    private const int MaxDays = 3660;

    private readonly TimeZoneInfo zone;
    private readonly IReadOnlyList<WorkingDay> days;

    public WorkingCalendar(TimeZoneInfo zone, IReadOnlyList<WorkingDay>? days)
    {
        this.zone = zone;
        this.days = days is { Count: 7 } ? days : AllDay;
        IsAlwaysOpen = this.days.All(d => d.Enabled && !d.HasBreak && Minutes(d.Start) == 0 && Minutes(d.End) >= 23 * 60 + 59);
    }

    /// <summary>Круглосуточно, без выходных: график по умолчанию.</summary>
    public static IReadOnlyList<WorkingDay> AllDay { get; } = Enumerable.Repeat(new WorkingDay(true, "00:00", "23:59"), 7).ToList();

    /// <summary>Работает круглосуточно: рабочее время совпадает с календарным.</summary>
    public bool IsAlwaysOpen { get; }

    /// <summary>Что не так с графиком (по-английски, для админки), или null.</summary>
    public static string? Validate(IReadOnlyList<WorkingDay>? days)
    {
        if (days is not { Count: 7 })
            return "Office hours need all 7 days of the week";
        foreach (var (d, i) in days.Select((d, i) => (d, i)))
        {
            var name = CultureInfo.InvariantCulture.DateTimeFormat.DayNames[(i + 1) % 7];
            if (!d.Enabled)
                continue;
            if (Minutes(d.Start) is not { } start || Minutes(d.End) is not { } end || start >= end)
                return $"{name}: set the start and end of the working day (HH:mm, the end after the start)";
            if (d.HasBreak && (Minutes(d.BreakStart) is not { } bs || Minutes(d.BreakEnd) is not { } be || bs >= be || bs < start || be > end))
                return $"{name}: the break must be inside the working day";
        }
        return null;
    }

    /// <summary>Момент, когда пройдёт <paramref name="duration"/> рабочего времени, начиная с <paramref name="start"/>.</summary>
    public DateTimeOffset Add(DateTimeOffset start, TimeSpan duration)
    {
        if (IsAlwaysOpen || duration <= TimeSpan.Zero)
            return start + duration;
        var left = duration;
        foreach (var (from, to) in Intervals(start))
        {
            var begin = from < start ? start : from;
            if (to <= begin)
                continue;
            if (to - begin >= left)
                return begin + left;
            left -= to - begin;
        }
        return start + duration;
    }

    /// <summary>Сколько рабочего времени между двумя моментами.</summary>
    public TimeSpan Between(DateTimeOffset from, DateTimeOffset to)
    {
        if (to <= from)
            return TimeSpan.Zero;
        if (IsAlwaysOpen)
            return to - from;
        var total = TimeSpan.Zero;
        foreach (var (a, b) in Intervals(from))
        {
            if (a >= to)
                break;
            var begin = a < from ? from : a;
            var end = b > to ? to : b;
            if (end > begin)
                total += end - begin;
        }
        return total;
    }

    /// <summary>Рабочие промежутки по порядку, начиная с дня, в который попадает <paramref name="from"/>.</summary>
    private IEnumerable<(DateTimeOffset From, DateTimeOffset To)> Intervals(DateTimeOffset from)
    {
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime);
        for (var i = 0; i < MaxDays; i++, date = date.AddDays(1))
        {
            var day = days[((int)date.DayOfWeek + 6) % 7];
            if (!day.Enabled || Minutes(day.Start) is not { } start || Minutes(day.End) is not { } end)
                continue;
            // «23:59» — до полуночи: иначе последняя минута дня выпадала бы из рабочего времени.
            if (end >= 23 * 60 + 59)
                end = 24 * 60;
            if (day.HasBreak && Minutes(day.BreakStart) is { } bs && Minutes(day.BreakEnd) is { } be && bs < be)
            {
                if (bs > start)
                    yield return (At(date, start), At(date, bs));
                if (end > be)
                    yield return (At(date, be), At(date, end));
            }
            else
                yield return (At(date, start), At(date, end));
        }
    }

    /// <summary>Местное время дня → UTC. Несуществующее при переходе на летнее время — на час позже.</summary>
    private DateTimeOffset At(DateOnly date, int minutes)
    {
        var local = date.ToDateTime(TimeOnly.MinValue).AddMinutes(minutes);
        if (zone.IsInvalidTime(local))
            local = local.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
    }

    /// <summary>«9:00», «09:00», «23:59» → минуты от начала дня.</summary>
    internal static int? Minutes(string? value) =>
        TimeOnly.TryParseExact(value?.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t.Hour * 60 + t.Minute
            : null;
}
