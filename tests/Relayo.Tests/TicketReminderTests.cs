using Relayo.Core;
using Relayo.Core.Automation;
using Relayo.Core.Company;
using Relayo.Core.Conversations;
using Relayo.Internal.Usedesk;

namespace Relayo.Tests;

public class TicketReminderTests
{
    private static readonly TimeZoneInfo Cyprus = CompanyTime.Find(CompanySettings.DefaultTimeZone)!;
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero); // 12:00 на Кипре (UTC+2)

    [Theory]
    [InlineData("after:720", "after:720")]
    [InlineData(" at:9:00 ", "at:09:00")]
    [InlineData("at:23:59", "at:23:59")]
    [InlineData("after:0", null)]
    [InlineData("after:43201", null)]
    [InlineData("at:24:00", null)]
    [InlineData("12h", null)]
    public void Value_is_normalized_or_rejected(string value, string? expected) =>
        Assert.Equal(expected, ReminderSchedule.Normalize(value));

    [Fact]
    public void After_counts_from_now() =>
        Assert.Equal(Now.AddHours(12), ReminderSchedule.Next("after:720", Now, Cyprus));

    [Fact]
    public void At_time_is_the_next_such_time_in_the_company_time_zone()
    {
        // 12:00 на Кипре: 09:00 сегодня уже прошло — завтра в 09:00 (07:00 UTC), 15:00 — сегодня.
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 7, 0, 0, TimeSpan.Zero), ReminderSchedule.Next("at:09:00", Now, Cyprus));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 13, 0, 0, TimeSpan.Zero), ReminderSchedule.Next("at:15:00", Now, Cyprus));
        // Летом на Кипре UTC+3.
        var summer = new DateTimeOffset(2026, 7, 1, 5, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 6, 0, 0, TimeSpan.Zero), ReminderSchedule.Next("at:09:00", summer, Cyprus));
    }

    [Fact]
    public void Only_iana_time_zones_are_accepted()
    {
        Assert.NotNull(CompanyTime.Find("Europe/Moscow"));
        Assert.NotNull(CompanyTime.Find("UTC"));
        Assert.Null(CompanyTime.Find("Russian Standard Time"));
        Assert.Null(CompanyTime.Find("Mars/Olympus"));
        Assert.Throws<DomainException>(() => new CompanySettings("Nowhere/City", Now));
    }

    [Fact]
    public void Reminder_returns_a_waiting_ticket_to_work_and_is_removed()
    {
        var ticket = Ticket.Open(Guid.NewGuid(), Now);
        ticket.OnOperatorMessage(Guid.NewGuid(), "Wait please", Now);
        ticket.SetReminder(Now.AddHours(1), Now);

        Assert.False(ticket.FireReminder(Now.AddMinutes(59)));
        Assert.NotNull(ticket.ReminderAt);
        Assert.True(ticket.FireReminder(Now.AddHours(1)));
        Assert.Null(ticket.ReminderAt);
        Assert.Equal(TicketStatus.InProgress, ticket.Status);
        // Второй раз то же отложенное сообщение ничего не делает.
        Assert.False(ticket.FireReminder(Now.AddHours(2)));
    }

    [Fact]
    public void Closed_ticket_has_no_reminder()
    {
        var ticket = Ticket.Open(Guid.NewGuid(), Now);
        ticket.SetReminder(Now.AddHours(1), Now);
        ticket.Close(Now);
        Assert.Null(ticket.ReminderAt);
        Assert.False(ticket.FireReminder(Now.AddHours(2)));
        Assert.Throws<DomainException>(() => ticket.SetReminder(Now.AddHours(1), Now));
    }

    [Fact]
    public void Reminder_in_the_past_is_rejected()
    {
        var ticket = Ticket.Open(Guid.NewGuid(), Now);
        Assert.Throws<DomainException>(() => ticket.SetReminder(Now.AddMinutes(-1), Now));
    }

    [Fact]
    public void Priority_and_reminder_conditions()
    {
        var ctx = new RuleContext(Channel.Widget, null, Guid.NewGuid(), TicketStatus.New, null, false, null, null,
            Priority: TicketPriority.Urgent, HasReminder: true);
        Assert.True(RuleMatcher.Matches(new RuleCondition("priority", "eq", "Urgent"), ctx, false, true));
        Assert.True(RuleMatcher.Matches(new RuleCondition("priority", "neq", "Low"), ctx, false, true));
        Assert.True(RuleMatcher.Matches(new RuleCondition("has_reminder", "eq", "true"), ctx, false, true));
        Assert.False(RuleMatcher.Matches(new RuleCondition("has_reminder", "eq", "false"), ctx, false, true));
    }

    private static UsedeskTrigger Trigger(IReadOnlyList<UsedeskTriggerTarget>? targets = null,
        IReadOnlyList<UsedeskTriggerCondition>? conditions = null, IReadOnlyList<UsedeskTriggerAction>? actions = null) =>
        new(1, "Reminder", null, true, false, 0, true, true, false,
            targets ?? [new("and", "message_from_client", null, null, null)], conditions ?? [],
            actions ?? [new(1, "create_comment", "Hello!", null)]);

    [Fact]
    public void Usedesk_priority_and_reminder_actions_are_imported()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(actions:
        [
            new(1, "update_priority", "urgent", null),
            new(2, "reminders_add", "{\"value\":\"delay\",\"offset\":\"12\\u0447\"}", null),
            new(3, "reminders_add", "{\"value\":\"time\",\"offset\":\"09:00\"}", null),
            new(4, "reminders_add", "{\"value\":\"delay\",\"offset\":\"15м\"}", null),
            new(5, "reminders_clear", "", null),
        ]), UsedeskRuleLookups.Empty);

        Assert.True(m.Complete);
        Assert.Equal(
        [
            new RuleAction("set_priority", "Urgent"),
            new RuleAction("set_reminder", "after:720"),
            new RuleAction("set_reminder", "at:09:00"),
            new RuleAction("set_reminder", "after:15"),
            new RuleAction("clear_reminder"),
        ], m.Input.Definition.Actions);
        Assert.Contains(m.Notes, n => n.Contains("company time zone"));
    }

    [Fact]
    public void Usedesk_priority_and_reminder_conditions_and_events_are_imported()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(
            targets: [new("and", "reminder_run", null, null, null)],
            conditions: [new("and", "ticket_priority", null, "ticket_priority_equals", "low"), new("and", "reminder", null, "no", null)]),
            UsedeskRuleLookups.Empty);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger(RuleCatalog.ReminderFired)], m.Input.Definition.WhenAll);
        Assert.Equal([new RuleCondition("priority", "eq", "Low"), new RuleCondition("has_reminder", "eq", "false")],
            m.Input.Definition.WhatAll);

        // Смена приоритета «на extreme»: событие и условие на новое значение.
        var changed = UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "ticket_changed", "priority", "__no_value__", "extreme")]),
            UsedeskRuleLookups.Empty);
        Assert.True(changed.Complete, string.Join("; ", changed.Missing));
        Assert.Equal([new RuleTrigger(RuleCatalog.PriorityChanged)], changed.Input.Definition.WhenAll);
        Assert.Equal([new RuleCondition("priority", "eq", "Extreme")], changed.Input.Definition.WhatAll);
    }

    [Theory]
    [InlineData("{\"value\":\"delay\",\"offset\":\"45д\"}")]
    [InlineData("{\"value\":\"time\",\"offset\":\"25:00\"}")]
    [InlineData("{\"value\":\"weekday\"}")]
    [InlineData("{\"value\":\"date\",\"date\":\"2026-12-31\"}")]
    [InlineData("{\"value\":\"time\",\"offset\":\"9:00\",\"repeat\":\"repeat_every_day\"}")]
    [InlineData("{\"value\":\"time\",\"offset\":\"9:00\",\"day_of_week\":[1,3]}")]
    [InlineData("{\"value\":\"time\",\"offset\":\"9:00\",\"next_day\":true}")]
    [InlineData("12ч")]
    public void Unknown_reminders_disable_the_rule(string value) =>
        Assert.False(UsedeskRuleMapping.Rule(Trigger(actions: [new(1, "reminders_add", value, null)]), UsedeskRuleLookups.Empty).Complete);

    [Fact]
    public void Reminder_extras_that_do_not_change_the_time_are_accepted()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(actions:
            [new(1, "reminders_add", "{\"value\":\"time\",\"offset\":\"9:00\",\"repeat\":\"\",\"day_of_week\":[],\"next_day\":false,\"comment\":\"Call back\"}", null)]),
            UsedeskRuleLookups.Empty);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleAction("set_reminder", "at:09:00")], m.Input.Definition.Actions);
        Assert.Contains(m.Notes, n => n.Contains("Reminder comment"));
    }

    [Fact]
    public void Time_left_before_a_reminder_is_not_imported() =>
        Assert.False(UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", "ticket_reminder", null, "reminder_calendar_less", "1ч")]),
            UsedeskRuleLookups.Empty).Complete);

    [Fact]
    public void Usedesk_conditions_without_a_value_are_always_met()
    {
        // «Все условия»: условие без значения просто пропускается.
        var all = UsedeskRuleMapping.Rule(Trigger(conditions:
            [new("and", "group", null, "group_equals", "__no_value__"), new("and", "ticket_priority", null, "ticket_priority_equals", "urgent")]),
            UsedeskRuleLookups.Empty);
        Assert.True(all.Complete, string.Join("; ", all.Missing));
        Assert.Equal([new RuleCondition("priority", "eq", "Urgent")], all.Input.Definition.WhatAll);
        Assert.Contains(all.Notes, n => n.Contains("always met"));

        // «Одно из условий»: условие без значения делает выполненной всю группу.
        var any = UsedeskRuleMapping.Rule(Trigger(conditions:
            [new("or", "status", null, "equals", "-"), new("or", "ticket_priority", null, "ticket_priority_equals", "low")]),
            UsedeskRuleLookups.Empty);
        Assert.True(any.Complete, string.Join("; ", any.Missing));
        Assert.Empty(any.Input.Definition.WhatAny);
    }

    [Fact]
    public void Pcre_code_points_in_regexes_become_dotnet_ones()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", "comment", null, "text_contains_regexp", "\\x{43E}\\x{43f}\\x{43b}\\x{430}\\x{442}")]),
            UsedeskRuleLookups.Empty);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        var pattern = m.Input.Definition.WhatAll.Single().Value!;
        Assert.Equal("\\u043E\\u043f\\u043b\\u0430\\u0442", pattern);
        Assert.Matches(new System.Text.RegularExpressions.Regex(pattern), "оплата");
    }
}
