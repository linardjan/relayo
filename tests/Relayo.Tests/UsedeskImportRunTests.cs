using Relayo.Core.Automation;
using Relayo.Core.Fields;
using Relayo.Internal.Usedesk;

namespace Relayo.Tests;

/// <summary>
/// Перенос правил и полей по предупреждениям прогона импорта на проде (02.12.2026): несколько событий «стал X» через
/// «или», статусы без пары в Relayo, почтовые и прочие каналы без тикетов, «напоминание сработало» с «меньше N»,
/// длинный адрес запроса.
/// </summary>
public class UsedeskImportRunTests
{
    private static readonly Guid Field41 = Guid.NewGuid();
    private static readonly Guid Option355 = Guid.NewGuid();
    private static readonly Guid Option667 = Guid.NewGuid();
    private static readonly Guid Option2379 = Guid.NewGuid();
    private static readonly Guid Field21 = Guid.NewGuid();
    private static readonly Guid Field28 = Guid.NewGuid();
    private static readonly Guid Option297 = Guid.NewGuid();

    private static readonly Guid Group52 = Guid.NewGuid();
    private static readonly Guid Agent451 = Guid.NewGuid();
    private static readonly Guid Agent452 = Guid.NewGuid();

    private static readonly UsedeskRuleLookups Lookups = UsedeskRuleLookups.Empty with
    {
        Users = new Dictionary<int, Guid> { [451] = Agent451, [452] = Agent452 },
        Groups = new Dictionary<int, Guid> { [52] = Group52 },
        Channels = new Dictionary<int, string> { [11] = "widget:site", [136] = "email:mail136" },
        EmailChannels = new HashSet<int> { 136 },
        UsedeskChannels = new Dictionary<int, UsedeskChannelRef>
        {
            [11] = new("Site", "widget", false),
            [136] = new("Почта Operation Support", "email", false),
            [170] = new("Почта Backoffice", "email", false),
            [148] = new("API HR", "api", false),
            [38] = new("Old chat", "widget", true),
        },
        Fields = new Dictionary<int, UsedeskFieldLink>
        {
            [41] = new(Field41, TicketFieldType.List, new Dictionary<int, Guid> { [355] = Option355, [667] = Option667, [2379] = Option2379 }),
            [21] = new(Field21, TicketFieldType.Text, new Dictionary<int, Guid>()),
            [28] = new(Field28, TicketFieldType.List, new Dictionary<int, Guid> { [297] = Option297 }),
        },
    };

    private static UsedeskTrigger Trigger(IReadOnlyList<UsedeskTriggerTarget> targets, IReadOnlyList<UsedeskTriggerCondition>? conditions = null,
        IReadOnlyList<UsedeskTriggerAction>? actions = null) =>
        new(1, "Rule", null, true, false, 0, false, true, false, targets, conditions ?? [],
            actions ?? [new(1, "create_private_comment", "Note", null)]);

    private static UsedeskTriggerTarget Status(string to, string boolean = "or") => new(boolean, "ticket_changed", "status_id", "__no_value__", to);

    private static RuleMapping Map(IReadOnlyList<UsedeskTriggerTarget> targets, IReadOnlyList<UsedeskTriggerCondition>? conditions = null) =>
        UsedeskRuleMapping.Rule(Trigger(targets, conditions), Lookups);

    [Fact]
    public void Several_status_events_become_one_event_and_one_of_the_conditions()
    {
        // Spam (7) и Deleted (4) в Relayo нет — эти события не наступят.
        var m = Map([Status("7"), Status("4"), Status("5"), Status("6")]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger("status_changed")], m.Input.Definition.WhenAny);
        Assert.Empty(m.Input.Definition.WhenAll);
        Assert.Equal([new RuleCondition("status", "eq", "WaitingClient"), new RuleCondition("status", "eq", "InProgress")],
            m.Input.Definition.WhatAny);
        Assert.Contains(m.Notes, n => n.Contains("Relayo has no status Spam"));
        Assert.Contains(m.Notes, n => n.Contains("Relayo has no status Deleted"));
    }

    [Fact]
    public void Closing_joins_other_statuses_as_status_closed()
    {
        var m = Map([Status("3"), Status("5")]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger("status_changed")], m.Input.Definition.WhenAny);
        Assert.Equal([new RuleCondition("status", "eq", "Closed"), new RuleCondition("status", "eq", "WaitingClient")],
            m.Input.Definition.WhatAny);
    }

    [Fact]
    public void Status_event_without_a_value_makes_the_others_unnecessary()
    {
        var m = Map([Status("5"), Status("__no_value__")]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger("status_changed")], m.Input.Definition.WhenAny);
        Assert.Empty(m.Input.Definition.WhatAny);
    }

    [Fact]
    public void Several_field_values_become_one_event_and_one_of_the_conditions()
    {
        var m = Map([new("or", "ticket_changed", "ticket_field__41", "__no_value__", "355"), new("or", "ticket_changed", "ticket_field__41", "-", "667")]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger(RuleCatalog.FieldChanged, FieldId: Field41)], m.Input.Definition.WhenAny);
        Assert.Equal([new RuleCondition("ticket_field", "eq", Option355.ToString(), Field41), new RuleCondition("ticket_field", "eq", Option667.ToString(), Field41)],
            m.Input.Definition.WhatAny);
    }

    [Fact]
    public void Events_of_different_kinds_with_values_are_not_joined()
    {
        var m = Map([Status("5"), new("or", "ticket_changed", "ticket_field__41", "__no_value__", "355")]);

        Assert.False(m.Complete);
        Assert.Contains(m.Missing, x => x.Contains("only when it is the only event"));
    }

    [Fact]
    public void Events_are_not_joined_when_the_rule_has_own_one_of_conditions()
    {
        var m = Map([Status("5"), Status("6")], [new("or", "channel", null, "equals", "11"), new("or", "status", null, "equals", "8")]);

        Assert.False(m.Complete);
        Assert.Contains(m.Missing, x => x.Contains("only when it is the only event"));
    }

    [Fact]
    public void Only_statuses_relayo_lacks_mean_the_rule_cannot_fire()
    {
        var m = Map([Status("7"), Status("4")]);

        Assert.False(m.Complete);
        Assert.Contains("All its events are statuses Relayo does not have", m.Missing[0]);
    }

    [Theory]
    [InlineData("148", "Relayo has no api channels")]
    [InlineData("38", "deleted in Usedesk")]
    public void Not_a_channel_without_tickets_is_always_met(string id, string why)
    {
        var m = Map([new("and", "message_from_client", null, null, null)], [new("and", "channel", null, "not_equals", id)]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Empty(m.Input.Definition.WhatAll);
        Assert.Contains(m.Notes, n => n.Contains(why));
    }

    [Theory]
    [InlineData("equals", "eq")]
    [InlineData("not_equals", "neq")]
    public void Imported_email_channel_is_a_channel_condition(string op, string expected)
    {
        // Писем Relayo пока не принимает: условие переносится как есть и заработает вместе с почтой.
        var m = Map([new("and", "message_from_client", null, null, null)], [new("and", "channel", null, op, "136")]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleCondition("channel", expected, "email:mail136")], m.Input.Definition.WhatAll);
        Assert.Contains(m.Notes, n => n.Contains("does not receive email yet"));
    }

    [Fact]
    public void Email_channel_that_is_not_imported_waits_for_the_channels_import()
    {
        var m = Map([new("and", "message_from_client", null, null, null)], [new("and", "channel", null, "equals", "170")]);

        Assert.False(m.Complete);
        Assert.Contains("“Почта Backoffice” (email) is not imported yet", m.Missing[0]);
    }

    [Fact]
    public void Reminder_fired_with_less_than_n_left_is_the_reminder_event()
    {
        var m = Map([new("and", "reminder_run", "reminder_calendar_less", null, "1")]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger(RuleCatalog.ReminderFired)], m.Input.Definition.WhenAll);

        var never = Map([new("and", "reminder_run", "reminder_calendar_more", null, "1")]);
        Assert.False(never.Complete);
    }

    [Fact]
    public void Field_display_condition_on_a_channel_without_tickets_is_dropped()
    {
        var field = new UsedeskField(75, "Errors for QC", 1, null, false, true, false, false, null, false, 0, [],
        [
            new("and", "channel", "not_equals", "38"), new("and", "channel", "not_equals", "148"), new("and", "channel", "not_equals", "136"),
            new("and", "channel", "not_equals", "11"),
        ]);

        var (conditions, skipped) = UsedeskFieldMapping.Conditions(field, Lookups);

        Assert.Empty(skipped);
        Assert.Equal([new RuleCondition("channel", "neq", "email:mail136"), new RuleCondition("channel", "neq", "widget:site")], conditions.All);
    }

    [Fact]
    public void Long_get_query_with_the_text_in_the_url_is_imported()
    {
        var text = string.Concat(Enumerable.Repeat("%D0%9F", 500)); // 3000 символов: «П» × 500
        var ok = UsedeskRuleMapping.Rule(Trigger([new("and", "message_from_client", null, null, null)],
            actions: [new(1, "get_query", $"https://api.telegram.org/bot000:fake/sendMessage?chat_id=1&text={text}", null)]), Lookups);
        Assert.True(ok.Complete, string.Join("; ", ok.Missing));

        var tooLong = UsedeskRuleMapping.Rule(Trigger([new("and", "message_from_client", null, null, null)],
            actions: [new(1, "get_query", $"https://example.test/?q={new string('a', 8100)}", null)]), Lookups);
        Assert.False(tooLong.Complete);
        Assert.Contains("up to 8000 characters", tooLong.Missing[0]);
    }

    [Fact]
    public void Field_events_with_was_and_now_keep_the_values_in_the_event()
    {
        // Правило 4267 на проде: поле 41 стало одним из трёх значений или перестало им быть.
        UsedeskTriggerTarget E(string from, string to) => new("or", "ticket_changed", "ticket_field__41", from, to);
        var m = Map([E("-", "355"), E("-", "667"), E("-", "2379"), E("355", "-"), E("667", "-"), E("2379", "-")]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        RuleTrigger T(string? from, string? to) => new(RuleCatalog.FieldChanged, FieldId: Field41, From: from, To: to);
        Assert.Equal(
            [
                T(null, Option355.ToString()), T(null, Option667.ToString()), T(null, Option2379.ToString()),
                T(Option355.ToString(), null), T(Option667.ToString(), null), T(Option2379.ToString(), null),
            ], m.Input.Definition.WhenAny);
        Assert.Empty(m.Input.Definition.WhatAll);
        Assert.Empty(m.Input.Definition.WhatAny);
    }

    [Fact]
    public void Field_event_with_only_the_previous_value()
    {
        // Правило 3359: сообщение клиента, или изменилось поле 21, или поле 28 было «MAD».
        var m = Map(
        [
            new("and", "message_from_client", null, null, null),
            new("or", "ticket_changed", "ticket_field__21", null, null),
            new("or", "ticket_changed", "ticket_field__28", "297", "-"),
        ]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger("client_message")], m.Input.Definition.WhenAll);
        Assert.Equal([new RuleTrigger(RuleCatalog.FieldChanged, FieldId: Field21), new RuleTrigger(RuleCatalog.FieldChanged, FieldId: Field28, From: Option297.ToString())],
            m.Input.Definition.WhenAny);
    }

    [Fact]
    public void Single_was_and_now_event()
    {
        var m = Map([new("and", "ticket_changed", "ticket_field__41", "355", "667")]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger(RuleCatalog.FieldChanged, FieldId: Field41, From: Option355.ToString(), To: Option667.ToString())],
            m.Input.Definition.WhenAll);
        Assert.Empty(m.Input.Definition.WhatAll);
    }

    [Theory]
    [InlineData(null, "none", true)]
    [InlineData(null, "false", true)]
    [InlineData("true", "false", false)]
    [InlineData("true", "true", true)]
    [InlineData(" Hello  world ", "hello world", true)]
    [InlineData("a", "none", false)]
    public void Field_value_comparison(string? actual, string expected, bool result) =>
        Assert.Equal(result, RuleMatcher.FieldValueIs(actual, expected));

    [Fact]
    public void Rocket_chat_notification_is_an_http_request_with_the_relayo_ticket_link()
    {
        // Уведомление в Rocket.Chat (входящий вебхук) — POST из правила; ссылка на тикет Usedesk → на тикет Relayo.
        const string value = """
            {
                "url": "https://rocketchat.example.com/hooks/0123456789abcdef01234567/EXAMPLE_WEBHOOK_TOKEN",
                "data": {
                    "roomId": "abcdef0123456789abcdef01",
                    "text": "New ticket\nhttps://usedesk.example.com/tickets/{{ticket_id}}"
                }
            }
            """;
        var m = UsedeskRuleMapping.Rule(Trigger([new("and", "message_from_client", null, null, null)],
            actions: [new(1, "post_query", value, null)]), Lookups);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        var action = Assert.Single(m.Input.Definition.Actions);
        Assert.Equal("http_request", action.Type);
        var config = HttpRequestConfig.Parse(action.Value)!;
        Assert.Equal("POST", config.Method);
        Assert.Equal("https://rocketchat.example.com/hooks/0123456789abcdef01234567/EXAMPLE_WEBHOOK_TOKEN", config.Url);
        Assert.Equal("abcdef0123456789abcdef01", config.Body!["roomId"]);
        Assert.Equal("New ticket\n{ticket.url}", config.Body["text"]);
    }

    private static RuleMapping Notify(string value) => UsedeskRuleMapping.Rule(Trigger([new("and", "last_client_commented_at", "datetime_more_than", "1д", null)],
        actions: [new(1, "update_priority", "urgent", null), new(2, "user_message", value, null)]), Lookups);

    [Fact]
    public void User_message_to_the_assignee_is_a_bell_notification()
    {
        // Как на проде: все 74 правила — «поднять приоритет и уведомить исполнителя».
        var m = Notify("""{"users":["current_assignee"],"subject":"{{ticket_subject}}","message":"<p>Клиент ожидает ответа больше 1 дня.</p>"}""");

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleAction("set_priority", "Urgent"), new RuleAction("notify_assignee", "Клиент ожидает ответа больше 1 дня.")],
            m.Input.Definition.Actions);
        Assert.Contains(m.Notes, n => n.Contains("bell"));
    }

    [Fact]
    public void User_message_with_own_subject_and_variables()
    {
        var m = Notify("""{"users":["current_assignee"],"subject":"Срочно","message":"<p>Тикет {{ticket_id}}: {{ticket_subject}}</p><p>https://secure.usedesk.ru/tickets/{{ticket_id}}</p>"}""");

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal("Срочно\nТикет {ticket.number}: {ticket.subject}\n{ticket.url}", m.Input.Definition.Actions[1].Value);
    }

    [Theory]
    [InlineData("""{"users":["123"],"message":"Hi"}""", "notifies only the assignee")]
    [InlineData("""{"users":["current_assignee"],"message":"<p></p>"}""", "empty notification")]
    [InlineData("""{"users":["current_assignee"],"message":"{{client_balance}}"}""", "no match in Relayo for {{client_balance}}")]
    [InlineData("not json", "unknown notification format")]
    public void User_message_that_cannot_be_imported(string value, string problem)
    {
        var m = Notify(value);

        Assert.False(m.Complete);
        Assert.Contains(problem, m.Missing[0]);
    }

    [Theory]
    [InlineData("online_in_chats", "eq")]
    [InlineData("online_in_tickets", "eq")]
    [InlineData("offline_in_chats", "neq")]
    [InlineData("offline_in_tickets", "neq")]
    public void Agents_online_status_becomes_agents_online(string op, string expected)
    {
        var m = Map([new("and", "message_from_client", null, null, null)],
            [new("and", "agents_online_status", null, op, "group-52_user-451,group-52_user-452,group-52")]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleCondition("agents_online", expected, $"group:{Group52},user:{Agent451},user:{Agent452}")], m.Input.Definition.WhatAll);
        Assert.Contains(m.Notes, n => n.Contains("one status"));
    }

    [Fact]
    public void Agents_online_status_with_a_group_that_is_not_imported_disables_the_rule()
    {
        var m = Map([new("and", "message_from_client", null, null, null)], [new("and", "agents_online_status", null, "online_in_chats", "group-25")]);

        Assert.False(m.Complete);
        Assert.Contains("group #25 is not imported yet", m.Missing[0]);
    }

    [Theory]
    [InlineData("assignee_online_chat", "offline", "false")]
    [InlineData("assignee_online_ticket", "offline", "false")]
    [InlineData("assignee_online_ticket", "online", "true")]
    public void Assignee_online_status_becomes_assignee_online(string op, string value, string expected)
    {
        var m = Map([new("and", "message_from_client", null, null, null)], [new("and", "assignee_online_status", null, op, value)]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleCondition("assignee_online", "eq", expected)], m.Input.Definition.WhatAll);
    }

    [Fact]
    public void Online_conditions_match_the_agents_who_are_online()
    {
        var other = Guid.NewGuid();
        var ctx = new RuleContext(null, null, Guid.NewGuid(), Relayo.Core.Conversations.TicketStatus.New, Agent451, false, null, null,
            OnlineAgents: [new OnlineAgent(Agent452, [Group52])]);
        bool M(string field, string op, string value) => RuleMatcher.Matches(new RuleCondition(field, op, value), ctx, false, true);

        Assert.True(M("assignee_online", "eq", "false"));
        Assert.False(M("assignee_online", "eq", "true"));
        Assert.True(M("agents_online", "eq", $"group:{Group52}"));
        Assert.True(M("agents_online", "eq", $"user:{Agent452}"));
        Assert.False(M("agents_online", "eq", $"user:{Agent451}"));
        Assert.True(M("agents_online", "neq", $"user:{Agent451},user:{other}"));
        Assert.False(M("agents_online", "neq", $"user:{other},group:{Group52}"));
        Assert.True(M("assignee_online", "eq", "true") == false);
        Assert.True(RuleMatcher.Matches(new RuleCondition("assignee_online", "eq", "true"), ctx with { AssigneeId = Agent452 }, false, true));
    }

    [Fact]
    public void Agent_note_event_with_a_field_is_the_note_event_and_the_field_condition()
    {
        // Правило «Перевод в ожидание ответа 1st Line UZ»: заметка сотрудника, поле 41 = 355.
        var m = Map([new("and", "comment_from_agent", "ticket_field__41", null, "355")]);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger(RuleCatalog.NoteAdded)], m.Input.Definition.WhenAll);
        Assert.Equal([new RuleCondition("ticket_field", "eq", Option355.ToString(), Field41)], m.Input.Definition.WhatAll);
    }
}
