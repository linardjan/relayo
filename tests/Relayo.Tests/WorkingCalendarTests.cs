using Relayo.Core.Company;
using Relayo.Core.Conversations;
using Relayo.Core.Sla;

namespace Relayo.Tests;

/// <summary>Рабочее время офиса для SLA: сроки и паузы в рабочих часах, переход на летнее время, проверка графика.</summary>
public class WorkingCalendarTests
{
    private static readonly TimeZoneInfo Cyprus = CompanyTime.Find(CompanySettings.DefaultTimeZone)!;

    /// <summary>Пн–Пт 09:00–18:00, перерыв 13:00–14:00, выходные — суббота и воскресенье.</summary>
    private static readonly IReadOnlyList<WorkingDay> OfficeWeek =
    [
        .. Enumerable.Repeat(new WorkingDay(true, "09:00", "18:00", true, "13:00", "14:00"), 5),
        new WorkingDay(false, "09:00", "18:00"),
        new WorkingDay(false, "09:00", "18:00"),
    ];

    /// <summary>Местное время на Кипре (зимой UTC+2) → момент.</summary>
    private static DateTimeOffset Local(int month, int day, int hour, int minute = 0, int year = 2026) =>
        new(TimeZoneInfo.ConvertTimeToUtc(new DateTime(year, month, day, hour, minute, 0), Cyprus), TimeSpan.Zero);

    [Fact]
    public void Default_schedule_is_always_open_and_matches_calendar_time()
    {
        var calendar = new WorkingCalendar(Cyprus, null);
        var start = Local(12, 4, 17, 30);

        Assert.True(calendar.IsAlwaysOpen);
        Assert.Equal(start.AddHours(50), calendar.Add(start, TimeSpan.FromHours(50)));
        Assert.Equal(TimeSpan.FromHours(50), calendar.Between(start, start.AddHours(50)));
    }

    [Fact]
    public void Add_skips_the_evening_and_the_weekend()
    {
        // Пятница 4 декабря 2026, 17:00 + 2 часа: час в пятницу, час в понедельник с 09:00.
        var calendar = new WorkingCalendar(Cyprus, OfficeWeek);

        Assert.False(calendar.IsAlwaysOpen);
        Assert.Equal(Local(12, 7, 10), calendar.Add(Local(12, 4, 17), TimeSpan.FromHours(2)));
    }

    [Fact]
    public void Add_skips_the_break_and_the_time_before_opening()
    {
        var calendar = new WorkingCalendar(Cyprus, OfficeWeek);

        Assert.Equal(Local(12, 7, 14, 30), calendar.Add(Local(12, 7, 13, 30), TimeSpan.FromMinutes(30)));
        Assert.Equal(Local(12, 7, 14, 30), calendar.Add(Local(12, 7, 12, 30), TimeSpan.FromMinutes(60)));
        Assert.Equal(Local(12, 7, 10), calendar.Add(Local(12, 7, 7), TimeSpan.FromHours(1)));
        Assert.Equal(Local(12, 5, 11), calendar.Add(Local(12, 5, 11), TimeSpan.Zero));
    }

    [Fact]
    public void Between_counts_only_working_time()
    {
        var calendar = new WorkingCalendar(Cyprus, OfficeWeek);

        Assert.Equal(TimeSpan.FromHours(2), calendar.Between(Local(12, 4, 17), Local(12, 7, 10)));
        Assert.Equal(TimeSpan.FromHours(2), calendar.Between(Local(12, 7, 12), Local(12, 7, 15)));
        Assert.Equal(TimeSpan.Zero, calendar.Between(Local(12, 5, 10), Local(12, 6, 20)));
        Assert.Equal(TimeSpan.Zero, calendar.Between(Local(12, 7, 15), Local(12, 7, 12)));
    }

    [Fact]
    public void Add_and_Between_agree()
    {
        var calendar = new WorkingCalendar(Cyprus, OfficeWeek);
        var start = Local(12, 3, 16, 45);
        var due = calendar.Add(start, TimeSpan.FromHours(20));

        Assert.Equal(TimeSpan.FromHours(20), calendar.Between(start, due));
    }

    [Fact]
    public void Day_ending_at_23_59_lasts_until_midnight()
    {
        // Без выходных, кроме воскресенья; суббота до «23:59» — значит до полуночи.
        var days = Enumerable.Repeat(new WorkingDay(true, "00:00", "23:59"), 6).Append(new WorkingDay(false, "00:00", "23:59")).ToList();
        var calendar = new WorkingCalendar(Cyprus, days);

        Assert.Equal(Local(12, 7, 0, 30), calendar.Add(Local(12, 5, 23, 30), TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Opening_hour_skipped_by_daylight_saving_time_moves_an_hour_later()
    {
        // 28 марта 2027 на Кипре часы переводят с 03:00 на 04:00: «03:30» не бывает, рабочий день начинается в 04:30.
        var days = Enumerable.Repeat(new WorkingDay(true, "03:30", "05:00"), 7).ToList();
        var calendar = new WorkingCalendar(Cyprus, days);
        var night = new DateTimeOffset(2027, 3, 28, 0, 0, 0, TimeSpan.Zero); // 02:00 по Кипру, ещё зимнее время

        Assert.Equal(new DateTimeOffset(2027, 3, 28, 1, 40, 0, TimeSpan.Zero), calendar.Add(night, TimeSpan.FromMinutes(10)));
    }

    [Fact]
    public void Schedule_without_working_days_falls_back_to_calendar_time()
    {
        var closed = Enumerable.Repeat(new WorkingDay(false, "09:00", "18:00"), 7).ToList();
        var calendar = new WorkingCalendar(Cyprus, closed);
        var start = Local(12, 7, 10);

        Assert.Equal(start.AddHours(1), calendar.Add(start, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Valid_schedules_pass()
    {
        Assert.Null(WorkingCalendar.Validate(WorkingCalendar.AllDay));
        Assert.Null(WorkingCalendar.Validate(OfficeWeek));
        // Выходной день не проверяется: время у него может быть любым.
        Assert.Null(WorkingCalendar.Validate([.. OfficeWeek.Take(6), new WorkingDay(false, "x", "")]));
    }

    [Theory]
    [InlineData("18:00", "09:00", false, null, null)]
    [InlineData("09:00", "09:00", false, null, null)]
    [InlineData("9", "18:00", false, null, null)]
    [InlineData("09:00", "24:00", false, null, null)]
    [InlineData("09:00", "18:00", true, "14:00", "13:00")]
    [InlineData("09:00", "18:00", true, "08:00", "10:00")]
    [InlineData("09:00", "18:00", true, "17:00", "19:00")]
    [InlineData("09:00", "18:00", true, null, null)]
    public void Invalid_day_is_rejected(string start, string end, bool hasBreak, string? breakStart, string? breakEnd)
    {
        var days = OfficeWeek.ToList();
        days[2] = new WorkingDay(true, start, end, hasBreak, breakStart, breakEnd);

        Assert.StartsWith("Wednesday", WorkingCalendar.Validate(days));
    }

    [Fact]
    public void Schedule_needs_seven_days()
    {
        Assert.NotNull(WorkingCalendar.Validate(null));
        Assert.NotNull(WorkingCalendar.Validate(OfficeWeek.Take(5).ToList()));
    }

    [Fact]
    public void Sla_policy_keeps_one_target_per_metric_and_priority_and_drops_empty_ones()
    {
        var now = DateTimeOffset.UtcNow;
        var policy = new SlaPolicy("Standard", now);
        policy.Update("Standard", true, false, false, false,
        [
            new SlaTarget(SlaMetric.Resolution, TicketPriority.Low, 3600),
            new SlaTarget(SlaMetric.FirstReply, TicketPriority.Medium, 600),
            new SlaTarget(SlaMetric.NextReply, TicketPriority.Medium, 0),
        ], now);

        Assert.Equal(600, policy.TargetSeconds(SlaMetric.FirstReply, TicketPriority.Medium));
        Assert.Null(policy.TargetSeconds(SlaMetric.NextReply, TicketPriority.Medium));
        Assert.Null(policy.TargetSeconds(SlaMetric.FirstReply, TicketPriority.Low));
        Assert.Equal(SlaMetric.FirstReply, policy.Targets[0].Metric);
        Assert.Throws<Relayo.Core.DomainException>(() => policy.Update("Standard", true, false, false, false,
            [new SlaTarget(SlaMetric.FirstReply, TicketPriority.Low, 60), new SlaTarget(SlaMetric.FirstReply, TicketPriority.Low, 120)], now));
        Assert.Throws<Relayo.Core.DomainException>(() => policy.Update("Standard", true, false, false, false,
            [new SlaTarget(SlaMetric.FirstReply, TicketPriority.Low, SlaPolicy.MaxSeconds + 1)], now));
    }
}
