using Microsoft.EntityFrameworkCore;
using Relayo.Core.Data;

namespace Relayo.Core.Company;

/// <summary>
/// Общие настройки компании («Settings → Company»). Одна запись на всю систему; пока её не сохранили,
/// действуют значения по умолчанию.
/// </summary>
public sealed class CompanySettings
{
    public const int SingletonId = 1;
    public const int TimeZoneMaxLength = 64;

    /// <summary>Часовой пояс по умолчанию: компания на Кипре.</summary>
    public const string DefaultTimeZone = "Asia/Nicosia";

    private CompanySettings()
    {
    }

    public CompanySettings(string timeZone, DateTimeOffset now)
    {
        SetTimeZone(timeZone, now);
    }

    public int Id { get; private set; } = SingletonId;

    /// <summary>
    /// Часовой пояс IANA (Europe/Moscow, Asia/Nicosia). По нему считаются «напомнить в 09:00» в правилах,
    /// а потом — рабочее время и SLA.
    /// </summary>
    public string TimeZone { get; private set; } = DefaultTimeZone;

    /// <summary>График работы офиса (7 дней с понедельника); null — круглосуточно (<see cref="WorkingCalendar.AllDay"/>).</summary>
    public List<WorkingDay>? WorkingHours { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public void SetTimeZone(string timeZone, DateTimeOffset now)
    {
        TimeZone = CompanyTime.Find(timeZone)?.Id
                   ?? throw new DomainException(ErrorCodes.InvalidInput, $"Unknown time zone “{timeZone}”");
        UpdatedAt = now;
    }

    public void SetWorkingHours(IReadOnlyList<WorkingDay> days, DateTimeOffset now)
    {
        if (WorkingCalendar.Validate(days) is { } problem)
            throw new DomainException(ErrorCodes.InvalidInput, problem);
        WorkingHours = days.Select(d => d with
        {
            Start = d.Start.Trim(), End = d.End.Trim(),
            BreakStart = d.HasBreak ? d.BreakStart?.Trim() : null, BreakEnd = d.HasBreak ? d.BreakEnd?.Trim() : null,
        }).ToList();
        UpdatedAt = now;
    }
}

public static class CompanyTime
{
    /// <summary>
    /// Часовой пояс по id IANA. Принимаются только id IANA (с «/» или UTC): их понимают и браузер, и .NET на Linux и Windows.
    /// </summary>
    public static TimeZoneInfo? Find(string? id)
    {
        id = id?.Trim();
        if (string.IsNullOrEmpty(id) || id.Length > CompanySettings.TimeZoneMaxLength || (!id.Contains('/') && id != "UTC"))
            return null;
        return TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone : null;
    }
}

/// <summary>Настройки компании: часовой пояс и график работы офиса (7 дней с понедельника).</summary>
public sealed record CompanySettingsView(string TimeZone, IReadOnlyList<WorkingDay> WorkingHours);

/// <param name="WorkingHours">null — график не менять.</param>
public sealed record CompanySettingsInput(string? TimeZone, IReadOnlyList<WorkingDay>? WorkingHours = null);

public sealed class CompanySettingsService(RelayoDbContext db, TimeProvider time)
{
    public async Task<CompanySettingsView> GetAsync(CancellationToken ct)
    {
        var settings = await db.CompanySettings.AsNoTracking().SingleOrDefaultAsync(ct);
        return new CompanySettingsView(settings?.TimeZone ?? CompanySettings.DefaultTimeZone,
            settings?.WorkingHours ?? WorkingCalendar.AllDay);
    }

    public async Task<CompanySettingsView> UpdateAsync(CompanySettingsInput input, CancellationToken ct)
    {
        var timeZone = input.TimeZone ?? string.Empty;
        var settings = await db.CompanySettings.SingleOrDefaultAsync(ct);
        if (settings is null)
        {
            settings = new CompanySettings(timeZone, time.GetUtcNow());
            db.CompanySettings.Add(settings);
        }
        else
            settings.SetTimeZone(timeZone, time.GetUtcNow());
        if (input.WorkingHours is { } hours)
            settings.SetWorkingHours(hours, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return await GetAsync(ct);
    }

    /// <summary>Рабочее время компании: часовой пояс и график работы офиса.</summary>
    public async Task<WorkingCalendar> CalendarAsync(CancellationToken ct)
    {
        var hours = await db.CompanySettings.AsNoTracking().Select(s => s.WorkingHours).SingleOrDefaultAsync(ct);
        return new WorkingCalendar(await TimeZoneAsync(ct), hours);
    }

    /// <summary>Часовой пояс компании. Если сохранённый пояс неизвестен системе — пояс по умолчанию.</summary>
    public async Task<TimeZoneInfo> TimeZoneAsync(CancellationToken ct)
    {
        var id = await db.CompanySettings.AsNoTracking().Select(s => s.TimeZone).SingleOrDefaultAsync(ct);
        return CompanyTime.Find(id) ?? CompanyTime.Find(CompanySettings.DefaultTimeZone) ?? TimeZoneInfo.Utc;
    }
}
