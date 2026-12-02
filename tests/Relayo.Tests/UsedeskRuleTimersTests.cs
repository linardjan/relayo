using Relayo.Core.Automation;
using Relayo.Core.Conversations;
using Relayo.Core.Fields;
using Relayo.Internal.Usedesk;

namespace Relayo.Tests;

/// <summary>
/// Перенос из Usedesk: таймеры от времени тикета, заметка сотрудника, «кто написал последним», «тег содержит»,
/// «поле заполнено» и прежнее значение флажка.
/// </summary>
public class UsedeskRuleTimersTests
{
    private static readonly Guid Field195 = Guid.NewGuid();
    private static readonly Guid Flag142 = Guid.NewGuid();

    private static readonly UsedeskRuleLookups Lookups = UsedeskRuleLookups.Empty with
    {
        Fields = new Dictionary<int, UsedeskFieldLink>
        {
            [195] = new(Field195, TicketFieldType.List, new Dictionary<int, Guid>()),
            [142] = new(Flag142, TicketFieldType.Checkbox, new Dictionary<int, Guid>()),
        },
    };

    private static UsedeskTrigger Trigger(IReadOnlyList<UsedeskTriggerTarget>? targets = null,
        IReadOnlyList<UsedeskTriggerCondition>? conditions = null) =>
        new(1, "Close after 20 minutes", null, true, false, 0, true, true, false,
            targets ?? [new("and", "message_from_client", null, null, null)], conditions ?? [],
            [new(1, "update_status", "3", null)]);

    [Theory]
    [InlineData("last_updated_at", "datetime_passed", "20м", RuleCatalog.NoTicketUpdate, 20)]
    [InlineData("last_updated_at", "datetime_more_than", "15м", RuleCatalog.NoTicketUpdate, 15)]
    [InlineData("published_at", "datetime_passed", "1д", RuleCatalog.TicketAge, 1440)]
    public void Ticket_time_events_become_timers(string target, string condition, string value, string type, int minutes)
    {
        var m = UsedeskRuleMapping.Rule(Trigger([new("and", target, condition, value, null)]), Lookups);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger(type, minutes)], m.Input.Definition.WhenAll);
    }

    [Fact]
    public void Less_than_timer_of_the_ticket_is_not_supported()
    {
        var m = UsedeskRuleMapping.Rule(Trigger([new("and", "last_updated_at", "datetime_less_than", "20м", null)]), Lookups);
        Assert.False(m.Complete);
        Assert.Contains("only “more than N”", m.Missing[0]);
    }

    [Fact]
    public void Agent_comment_is_the_note_event()
    {
        var m = UsedeskRuleMapping.Rule(Trigger([new("and", "comment_from_agent", null, null, null)]), Lookups);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger(RuleCatalog.NoteAdded)], m.Input.Definition.WhenAll);
    }

    [Theory]
    [InlineData("client", null, "eq", "client")]
    [InlineData("trigger", null, "eq", "rule")]
    [InlineData("user", null, "eq", "operator")]
    [InlineData("equals", "client", "eq", "client")]
    [InlineData("not_equals", "trigger", "neq", "rule")]
    public void Last_message_from_is_imported(string condition, string? value, string op, string author)
    {
        var m = UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", "last_message_from", null, condition, value)]), Lookups);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleCondition("last_message_from", op, author)], m.Input.Definition.WhatAll);
    }

    [Fact]
    public void Tag_contains_text_is_a_tag_name_condition()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(conditions:
        [
            new("and", "tag", null, "text_contains", "5 Приветствие - Главное меню (Nepali)"),
            new("and", "tag", null, "text_not_contains", "spam"),
        ]), Lookups);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal(
        [
            new RuleCondition("tag_name", "contains", "5 Приветствие - Главное меню (Nepali)"),
            new RuleCondition("tag_name", "not_contains", "spam"),
        ], m.Input.Definition.WhatAll);
    }

    [Theory]
    [InlineData(195, "ticket_field_equals", "exists", "neq", "none")]
    [InlineData(195, "ticket_field_equals", "does_not_exist", "eq", "none")]
    [InlineData(195, "ticket_field_is_not_equal", "exists", "eq", "none")]
    [InlineData(142, "ticket_field_equals", "exists", "neq", "false")]
    public void Field_exists_is_imported_as_filled_or_empty(int field, string op, string value, string expectedOp, string expected)
    {
        var m = UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", $"ticket_field__{field}", null, op, value)]), Lookups);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        var c = Assert.Single(m.Input.Definition.WhatAll);
        Assert.Equal(("ticket_field", expectedOp, expected), (c.Field, c.Operator, c.Value));
    }

    [Theory]
    [InlineData("0", "1", "true")]
    [InlineData("1", "0", "false")]
    [InlineData("1", null, "false")]
    public void Checkbox_change_with_the_previous_value_is_imported(string before, string? after, string expected)
    {
        var m = UsedeskRuleMapping.Rule(Trigger([new("and", "ticket_changed", "ticket_field__142", before, after)]), Lookups);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger(RuleCatalog.FieldChanged, FieldId: Flag142)], m.Input.Definition.WhenAll);
        Assert.Equal([new RuleCondition("ticket_field", "eq", expected, Flag142)], m.Input.Definition.WhatAll);
    }

    [Fact]
    public void List_change_from_empty_to_a_missing_option_is_not_supported()
    {
        // «Было пусто» переносится, а варианта 5 в Relayo нет.
        var m = UsedeskRuleMapping.Rule(Trigger([new("and", "ticket_changed", "ticket_field__195", "0", "5")]), Lookups);
        Assert.False(m.Complete);
        Assert.Contains("option #5 is not in Relayo", m.Missing[0]);
    }

    [Fact]
    public void Tag_name_and_last_message_conditions_match()
    {
        var ctx = new RuleContext(Channel.Widget, null, Guid.NewGuid(), TicketStatus.New, null, false, null, null,
            TagNames: ["5 Приветствие - Главное меню (Nepali)", "vip"], LastMessageFrom: "rule");
        bool Match(string field, string op, string value) => RuleMatcher.Matches(new RuleCondition(field, op, value), ctx, false, true);

        Assert.True(Match("tag_name", "contains", "главное МЕНЮ"));
        Assert.False(Match("tag_name", "contains", "Bengal"));
        Assert.True(Match("tag_name", "not_contains", "Bengal"));
        Assert.False(Match("tag_name", "not_contains", "VIP"));
        Assert.True(RuleMatcher.Matches(new RuleCondition("tag_name", "not_contains", "vip"), ctx with { TagNames = null }, false, true));

        Assert.True(Match("last_message_from", "eq", "rule"));
        Assert.False(Match("last_message_from", "eq", "client"));
        Assert.True(Match("last_message_from", "neq", "client"));
    }

    private static readonly UsedeskRuleLookups ChannelLookups = UsedeskRuleLookups.Empty with
    {
        Channels = new Dictionary<int, string> { [7] = "telegram:bot" },
        UsedeskChannels = new Dictionary<int, UsedeskChannelRef>
        {
            [7] = new("Bot", "telegram", false),
            [209] = new("Old bot", "telegram", true),
            [208] = new("VK group", "vk", false),
            [210] = new("New bot", "telegram", false),
        },
    };

    private static RuleMapping Channels(IReadOnlyList<UsedeskTriggerCondition> conditions) =>
        UsedeskRuleMapping.Rule(Trigger(conditions: conditions), ChannelLookups);

    [Fact]
    public void Deleted_channel_in_one_of_conditions_is_dropped()
    {
        var m = Channels([new("or", "channel", null, "equals", "7"), new("or", "channel", null, "equals", "209"), new("or", "channel", null, "equals", "173")]);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleCondition("channel", "eq", "telegram:bot")], m.Input.Definition.WhatAny);
        Assert.Contains(m.Notes, n => n.Contains("“Old bot”", StringComparison.Ordinal) && n.Contains("deleted", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_deleted_channels_in_one_of_conditions_mean_the_rule_cannot_fire()
    {
        var m = Channels([new("or", "channel", null, "equals", "209"), new("or", "channel", null, "equals", "173")]);
        Assert.False(m.Complete);
        Assert.Contains("Relayo gets no tickets from any of its channels", m.Missing[0]);
    }

    [Fact]
    public void Deleted_channel_required_by_all_conditions_disables_the_rule()
    {
        var m = Channels([new("and", "channel", null, "equals", "209")]);
        Assert.False(m.Complete);
        Assert.Contains("is deleted in Usedesk", m.Missing[0]);
    }

    [Fact]
    public void Not_a_deleted_channel_is_always_met()
    {
        var m = Channels([new("and", "channel", null, "not_equals", "209"), new("and", "status", null, "equals", "1")]);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.DoesNotContain(m.Input.Definition.WhatAll, c => c.Field == "channel");
    }

    [Theory]
    [InlineData("208", "Relayo has no vk channels")]
    [InlineData("210", "is not imported yet (import Channels first)")]
    public void Existing_channel_that_is_not_in_Relayo_is_explained(string id, string why)
    {
        var m = Channels([new("and", "channel", null, "equals", id)]);
        Assert.False(m.Complete);
        Assert.Contains(why, m.Missing[0]);
    }

    [Fact]
    public void Deleted_rule_is_imported_disabled_and_marked()
    {
        var t = Trigger() with { Deleted = true };
        var m = UsedeskRuleMapping.Rule(t, Lookups);
        Assert.False(m.Input.IsEnabled);
        Assert.Equal("Close after 20 minutes (deleted)", m.Input.Name);
        Assert.Equal("Deleted in Usedesk: imported disabled for the history", m.Notes[0]);
    }

    [Fact]
    public void Deleted_field_and_options_are_imported_marked()
    {
        var f = new UsedeskField(5, "Topic", 2, null, true, true, false, false, null, false, 0,
            [new(1, "Payment", 0, false), new(2, "Old option", 1, false, Deleted: true)], [], Deleted: true);
        var m = UsedeskFieldMapping.Field(f);
        Assert.Equal("Topic (deleted)", m.Name);
        Assert.Equal([false, true], m.Options.Select(o => o.IsDeleted));
        Assert.Contains(m.Notes, n => n.StartsWith("Deleted in Usedesk", StringComparison.Ordinal));
    }
}
