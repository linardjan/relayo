using Relayo.Core.Automation;
using Relayo.Core.Fields;
using Relayo.Internal.Usedesk;

namespace Relayo.Tests;

public class UsedeskRuleMappingTests
{
    private static readonly Guid Agent = Guid.NewGuid();
    private static readonly Guid Group = Guid.NewGuid();
    private static readonly Guid Widget = Guid.NewGuid();
    private static readonly Guid Topic = Guid.NewGuid();
    private static readonly Guid Language = Guid.NewGuid();
    private static readonly Guid Checked = Guid.NewGuid();
    private static readonly Guid Contract = Guid.NewGuid();

    private static readonly UsedeskRuleLookups Lookups = new(
        new Dictionary<int, Guid> { [44] = Agent },
        new Dictionary<int, Guid> { [28] = Group },
        new Dictionary<int, string> { [7] = $"widget:{Widget}", [9] = "email:mail9" },
        new HashSet<int> { 9 },
        new Dictionary<int, UsedeskFieldLink>
        {
            [55] = new(Topic, TicketFieldType.List, new Dictionary<int, Guid> { [420] = Language }),
            [134] = new(Checked, TicketFieldType.Checkbox, new Dictionary<int, Guid>()),
            [41] = new(Contract, TicketFieldType.Text, new Dictionary<int, Guid>()),
        });

    private static UsedeskTrigger Trigger(
        IReadOnlyList<UsedeskTriggerTarget>? targets = null,
        IReadOnlyList<UsedeskTriggerCondition>? conditions = null,
        IReadOnlyList<UsedeskTriggerAction>? actions = null,
        bool enabled = true,
        bool manual = false) =>
        new(752, "Language bot", "<p>Asks for the language</p>", enabled, manual, 0, true, true, false,
            targets ?? [new("and", "message_from_client", null, null, null)],
            conditions ?? [],
            actions ?? [new(1, "create_comment", "Hello!", null)]);

    [Fact]
    public void Simple_rule_is_imported_enabled_as_is()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(
            conditions:
            [
                new("and", "channel", null, "equals", "7"),
                new("or", "comment", null, "text_contains", "оплата"),
                new("or", "comment", null, "text_not_equals", "привет"),
            ],
            actions:
            [
                new(2, "update_status", "5", null),
                new(1, "create_comment", "<p>Здравствуйте!</p><p>Мы скоро ответим.</p>", null),
                new(3, "update_assignee", "44", null),
            ]), Lookups);

        Assert.True(m.Complete);
        Assert.True(m.Input.IsEnabled);
        Assert.True(m.Input.UseWordForms);
        Assert.Equal("Asks for the language", m.Input.Description);
        var d = m.Input.Definition;
        Assert.Equal([new RuleTrigger("client_message")], d.WhenAll);
        Assert.Equal([new RuleCondition("channel", "eq", $"widget:{Widget}")], d.WhatAll);
        Assert.Equal([new RuleCondition("message_text", "contains", "оплата"), new RuleCondition("message_text", "neq", "привет")], d.WhatAny);
        // Действия — по порядку id.
        Assert.Equal(
        [
            new RuleAction("send_message", "Здравствуйте!\nМы скоро ответим."),
            new RuleAction("set_status", "WaitingClient"),
            new RuleAction("assign", Agent.ToString()),
        ], d.Actions);
    }

    [Fact]
    public void Unsupported_parts_disable_the_rule_and_are_listed_in_the_description()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(
            conditions: [new("and", "ticket_field__77", null, "ticket_field_equals", "357"), new("and", "status", null, "equals", "8")],
            actions: [new(1, "add_tags", "vip", null), new(2, "create_comment", "Hi", null)]), Lookups);

        Assert.False(m.Complete);
        Assert.False(m.Input.IsEnabled);
        Assert.Equal(2, m.Missing.Count);
        Assert.Contains("ticket field #77 is not imported yet", m.Missing[0]);
        Assert.Contains("tags", m.Missing[1]);
        Assert.Contains("Not imported from Usedesk:", m.Input.Description);
        // Перенесённое остаётся: правило можно доделать в Relayo.
        Assert.Equal([new RuleCondition("status", "eq", "New")], m.Input.Definition.WhatAll);
        Assert.Equal([new RuleAction("send_message", "Hi")], m.Input.Definition.Actions);
        Assert.Equal("Imported disabled: some parts have no match in Relayo", m.Notes[0]);
    }

    [Fact]
    public void Disabled_in_usedesk_stays_disabled() =>
        Assert.False(UsedeskRuleMapping.Rule(Trigger(enabled: false), Lookups).Input.IsEnabled);

    [Fact]
    public void Status_change_event_becomes_event_and_condition()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "ticket_changed", "status_id", "__no_value__", "6")]), Lookups);
        Assert.True(m.Complete);
        Assert.Equal([new RuleTrigger("status_changed")], m.Input.Definition.WhenAll);
        Assert.Equal([new RuleCondition("status", "eq", "InProgress")], m.Input.Definition.WhatAll);

        var closed = UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "ticket_changed", "status_id", "", "3")]), Lookups);
        Assert.Equal([new RuleTrigger("ticket_closed")], closed.Input.Definition.WhenAll);
        Assert.Empty(closed.Input.Definition.WhatAll);

        // Прежнего статуса у события Relayo нет.
        Assert.False(UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "ticket_changed", "status_id", "2", "3")]), Lookups).Complete);
    }

    [Fact]
    public void Derived_condition_only_when_the_event_is_the_only_one()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(targets:
        [
            new("or", "ticket_changed", "assignee_id", null, "44"),
            new("or", "message_from_client", null, null, null),
        ]), Lookups);
        Assert.False(m.Complete);
        Assert.Equal([new RuleTrigger("ticket_assigned"), new RuleTrigger("client_message")], m.Input.Definition.WhenAny);
        Assert.Empty(m.Input.Definition.WhatAll);
    }

    [Theory]
    [InlineData("15м", 15)]
    [InlineData("12ч", 720)]
    [InlineData("1д", 1440)]
    [InlineData("2h", 120)]
    [InlineData("1d", 1440)]
    [InlineData("0д 0ч 0м 5с", 1)]
    [InlineData("1ч 30м", 90)]
    public void Intervals(string value, int minutes) =>
        Assert.Equal(minutes, UsedeskRuleMapping.Interval(value, []).Minutes);

    [Theory]
    [InlineData("")]
    [InlineData("05/01/2026")]
    [InlineData("15 parsecs")]
    [InlineData("8д")]
    public void Bad_intervals(string value) => Assert.Null(UsedeskRuleMapping.Interval(value, []).Minutes);

    [Fact]
    public void Timers()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "last_client_commented_at", "datetime_more_than", "15м", null)]), Lookups);
        Assert.True(m.Complete);
        Assert.Equal([new RuleTrigger("no_operator_reply", 15)], m.Input.Definition.WhenAll);

        var reply = UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "last_user_commented_at", "datetime_passed", "1d", null)]), Lookups);
        Assert.Equal([new RuleTrigger("no_client_reply", 1440)], reply.Input.Definition.WhenAll);

        Assert.False(UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "published_at", "datetime_less_than", "1d", null)]), Lookups).Complete);
    }

    [Fact]
    public void Out_of_hours_message()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "message_from_client", "datetime_working_time", "not_working_time", null)]), Lookups);
        Assert.Equal([new RuleTrigger("out_of_hours_message")], m.Input.Definition.WhenAll);
        Assert.False(UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "message_from_client", "datetime_working_time", "working_time", null)]), Lookups).Complete);
    }

    [Fact]
    public void References_to_records_that_are_not_imported_yet()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(
            conditions:
            [
                new("and", "assignee", null, "equals", "45"),
                new("and", "group", null, "group_equals", "99"),
                new("and", "channel", null, "equals", "9"),
                new("and", "group", null, "group_not_equals", "28"),
                new("and", "assignee", null, "equals", "0"),
            ]), Lookups);
        Assert.Contains("agent #45 is not imported yet", m.Missing[0]);
        Assert.Contains("group #99 is not imported yet", m.Missing[1]);
        Assert.Equal(2, m.Missing.Count);
        // Перенесённый почтовый канал — обычное условие (заработает, когда Relayo начнёт принимать письма).
        Assert.Equal([new RuleCondition("channel", "eq", "email:mail9"), new RuleCondition("group", "neq", Group.ToString()),
            new RuleCondition("assignee", "eq", "none")], m.Input.Definition.WhatAll);
    }

    [Fact]
    public void Notes_vip_and_unassign()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(actions:
        [
            new(1, "create_private_comment", "Check the payment", null),
            new(2, "client_vip", "1", null),
            new(3, "update_assignee", "0", null),
            new(4, "update_status", "2", null),
        ]), Lookups);
        Assert.True(m.Complete);
        Assert.Equal(
        [
            new RuleAction("add_note", "Check the payment"),
            new RuleAction("set_vip", "true"),
            new RuleAction("unassign"),
            new RuleAction("close_ticket"),
        ], m.Input.Definition.Actions);
        Assert.Contains(m.Notes, n => n.Contains("Solved"));
    }

    [Fact]
    public void Unknown_variables_in_replies_are_not_sent_to_clients()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(actions: [new(1, "create_comment", "Здравствуйте, {{client_name}}! Тикет {ticket.number}", null)]), Lookups);
        Assert.False(m.Complete);
        Assert.Contains("{{client_name}}", m.Missing[0]);
        // Свои переменные Relayo не мешают.
        Assert.Equal(["{{client_name}}", "[name]", "%agent%"], UsedeskRuleMapping.Placeholders("{{client_name}} {ticket.number} [name] %agent% {client.name}"));
    }

    [Fact]
    public void Invalid_regex_is_not_imported()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", "comment", null, "text_contains_regexp", "(оплат")]), Lookups);
        Assert.False(m.Complete);
        Assert.Empty(m.Input.Definition.WhatAll);
    }

    [Fact]
    public void Rule_without_events_or_actions_is_a_disabled_draft()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(targets: [], actions: []), Lookups);
        Assert.False(m.Input.IsEnabled);
        Assert.Equal(2, m.Missing.Count);

        // Ручному правилу событие не нужно.
        Assert.True(UsedeskRuleMapping.Rule(Trigger(targets: [], manual: true), Lookups).Complete);
    }

    [Fact]
    public void Html_to_text_keeps_line_breaks()
    {
        Assert.Equal("Line 1\nLine 2\n\nLine 3 & more", UsedeskRuleMapping.HtmlToText("<p>Line 1<br>Line 2</p>\n\n\n<div>Line   3 &amp; more</div>"));
        Assert.Equal("", UsedeskRuleMapping.HtmlToText("<p></p>"));
    }

    [Fact]
    public void Ticket_fields_in_conditions_events_and_actions()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(
            targets: [new("and", "ticket_changed", "ticket_field__55", "__no_value__", "420")],
            conditions:
            [
                new("and", "ticket_field__41", null, "text_contains", "15/"),
                new("and", "ticket_field__55", null, "ticket_field_is_not_equal", "0"),
            ],
            actions: [new(1, "ticket_field__134", "1", null), new(2, "ticket_field__55", "0", null)]), Lookups);

        Assert.True(m.Complete);
        var d = m.Input.Definition;
        Assert.Equal([new RuleTrigger(RuleCatalog.FieldChanged, FieldId: Topic)], d.WhenAll);
        Assert.Equal(
        [
            new RuleCondition("ticket_field", "eq", Language.ToString(), Topic),
            new RuleCondition("ticket_field", "contains", "15/", Contract),
            new RuleCondition("ticket_field", "neq", "none", Topic),
        ], d.WhatAll);
        Assert.Equal([new RuleAction("set_ticket_field", "true", Checked), new RuleAction("set_ticket_field", "none", Topic)], d.Actions);
    }

    [Fact]
    public void Client_message_with_a_field_becomes_event_and_condition()
    {
        // Так записано правило #95 на проде: «message_from_client ticket_field__134 → 1».
        var m = UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "message_from_client", "ticket_field__134", null, "1")]), Lookups);
        Assert.True(m.Complete);
        Assert.Equal([new RuleTrigger("client_message")], m.Input.Definition.WhenAll);
        Assert.Equal([new RuleCondition("ticket_field", "eq", "true", Checked)], m.Input.Definition.WhatAll);
    }

    [Fact]
    public void Field_problems()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(
            conditions:
            [
                new("and", "ticket_field__55", null, "ticket_field_equals", "999"),
                new("and", "ticket_field__55", null, "text_contains", "x"),
            ],
            actions: [new(1, "update_assignee", "group-120", null)]), Lookups);
        Assert.Contains("option #999 is not in Relayo", m.Missing[0]);
        Assert.Contains("only with text fields", m.Missing[1]);
        Assert.Contains("group #120 is not imported yet", m.Missing[2]);
    }

    [Fact]
    public void Group_assignment_and_subject()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(actions:
        [
            new(1, "update_assignee", "group-28", null),
            new(2, "update_subject", "<p>Оплата: тикет {ticket.number}</p>", null),
        ]), Lookups);
        Assert.True(m.Complete);
        Assert.Equal([new RuleAction("set_group", Group.ToString()), new RuleAction("set_subject", "Оплата: тикет {ticket.number}")], m.Input.Definition.Actions);
        Assert.Contains(m.Notes, n => n.StartsWith("Assigning to a group"));

        Assert.False(UsedeskRuleMapping.Rule(Trigger(actions: [new(1, "update_subject", "Заказ {{order_id}}", null)]), Lookups).Complete);
        Assert.False(UsedeskRuleMapping.Rule(Trigger(actions: [new(1, "update_assignee", "group-25,group-41", null)]), Lookups).Complete);
    }

    [Fact]
    public void Usedesk_fields()
    {
        var connected = new UsedeskField(56, "Подтема", 4, 55, Required: true, Active: true, Hidden: false, AddTag: true, Mask: null, Api: false, Sort: 2,
            [new(430, "Перевод", 1, false), new(431, "", 2, true)],
            [new("and", "channel", "equals", "7"), new("and", "tag", "equals", "vip"), new("or", "ticket_field__55", "ticket_field_equals", "420")]);
        var mapping = UsedeskFieldMapping.Field(connected);
        Assert.Equal(TicketFieldType.List, mapping.Type);
        Assert.Equal([new ImportedFieldOption(430, "Перевод", false), new ImportedFieldOption(431, "Option 431", true)], mapping.Options);
        Assert.Contains(mapping.Notes, n => n.Contains("tags"));

        var (conditions, skipped) = UsedeskFieldMapping.Conditions(connected, Lookups);
        Assert.Equal([new RuleCondition("channel", "eq", $"widget:{Widget}")], conditions.All);
        Assert.Equal([new RuleCondition("ticket_field", "eq", Language.ToString(), Topic)], conditions.Any);
        Assert.Single(skipped);
        Assert.StartsWith("Display condition “tag", skipped[0]);

        Assert.Null(UsedeskFieldMapping.Field(connected with { TypeId = 9 }).Type);
        Assert.Equal(TicketFieldType.Checkbox, UsedeskFieldMapping.Field(connected with { TypeId = 3 }).Type);
    }

    [Fact]
    public void Bot_tokens_are_removed_from_import_logs() =>
        Assert.Equal("GET https://api.telegram.org/bot***/getMe failed for ***",
            UsedeskLog.Safe("GET https://api.telegram.org/bot123456:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA/getMe failed for 654321:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB"));
}
