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

    public DateTimeOffset UpdatedAt { get; private set; }

    public void SetTimeZone(string timeZone, DateTimeOffset now)
    {
        TimeZone = CompanyTime.Find(timeZone)?.Id
                   ?? throw new DomainException(ErrorCodes.InvalidInput, $"Unknown time zone “{timeZone}”");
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

public sealed record CompanySettingsView(string TimeZone);

public sealed record CompanySettingsInput(string? TimeZone);

public sealed class CompanySettingsService(RelayoDbContext db, TimeProvider time)
{
    public async Task<CompanySettingsView> GetAsync(CancellationToken ct)
    {
        var settings = await db.CompanySettings.AsNoTracking().SingleOrDefaultAsync(ct);
        return new CompanySettingsView(settings?.TimeZone ?? CompanySettings.DefaultTimeZone);
    }

    public async Task<CompanySettingsView> UpdateAsync(CompanySettingsInput input, CancellationToken ct)
    {
        var timeZone = input.TimeZone ?? string.Empty;
        var settings = await db.CompanySettings.SingleOrDefaultAsync(ct);
        if (settings is null)
            db.CompanySettings.Add(new CompanySettings(timeZone, time.GetUtcNow()));
        else
            settings.SetTimeZone(timeZone, time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return await GetAsync(ct);
    }

    /// <summary>Часовой пояс компании. Если сохранённый пояс неизвестен системе — пояс по умолчанию.</summary>
    public async Task<TimeZoneInfo> TimeZoneAsync(CancellationToken ct)
    {
        var id = await db.CompanySettings.AsNoTracking().Select(s => s.TimeZone).SingleOrDefaultAsync(ct);
        return CompanyTime.Find(id) ?? CompanyTime.Find(CompanySettings.DefaultTimeZone) ?? TimeZoneInfo.Utc;
    }
}
