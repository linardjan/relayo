using Relayo.Core.Automation;
using Relayo.Core.Conversations;
using Relayo.Core.Sla;
using Relayo.Internal.Usedesk;

namespace Relayo.Tests;

/// <summary>Перенос SLA из Usedesk: политики с целями и SLA в правилах (события, условие, действие).</summary>
public class UsedeskSlaMappingTests
{
    private static readonly Guid Standard = Guid.NewGuid();
    private static readonly Guid Vip = Guid.NewGuid();
    private static readonly Guid Old = Guid.NewGuid();

    private static readonly UsedeskRuleLookups Lookups = UsedeskRuleLookups.Empty with
    {
        SlaPolicies = new Dictionary<int, UsedeskSlaLink>
        {
            [1] = new(Standard, "Standard", true),
            [8] = new(Vip, "VIP", true),
            [4] = new(Old, "Old (deleted)", false),
        },
    };

    private static UsedeskSlaPolicy Policy(IReadOnlyList<UsedeskSlaTarget>? targets = null, bool enabled = true, bool isDefault = false,
        bool deleted = false, bool workTime = false, int? channel = null, string name = "Стандарт") =>
        new(1, name, enabled, isDefault, deleted, workTime, CountPrivateComments: true, ByAssignee: false, Sort: 1, channel,
            targets ?? [new(1, "first_reply_time", "medium", 600)]);

    private static UsedeskTrigger Trigger(IReadOnlyList<UsedeskTriggerTarget>? targets = null,
        IReadOnlyList<UsedeskTriggerCondition>? conditions = null, IReadOnlyList<UsedeskTriggerAction>? actions = null) =>
        new(1, "SLA", null, true, false, 0, false, true, false,
            targets ?? [new("and", "message_from_client", null, null, null)], conditions ?? [],
            actions ?? [new(1, "create_private_comment", "SLA", null)]);

    [Fact]
    public void Policy_targets_by_metric_and_priority_in_seconds()
    {
        var m = UsedeskSlaMapping.Policy(Policy(
        [
            new(1, "first_reply_time", "low", 1200), new(2, "first_reply_time", "medium", 600),
            new(3, "next_reply_time", "urgent", 180), new(4, "close_time", "extreme", 86400),
            // В коде Usedesk ключи короче — тоже понимаем.
            new(5, "next_reply", "low", 900),
        ]));

        Assert.Equal(
            [
                new SlaTarget(SlaMetric.FirstReply, TicketPriority.Low, 1200), new SlaTarget(SlaMetric.FirstReply, TicketPriority.Medium, 600),
                new SlaTarget(SlaMetric.NextReply, TicketPriority.Urgent, 180), new SlaTarget(SlaMetric.Resolution, TicketPriority.Extreme, 86400),
                new SlaTarget(SlaMetric.NextReply, TicketPriority.Low, 900),
            ], m.Input.Targets);
        Assert.Equal("Стандарт", m.Input.Name);
        Assert.True(m.Input.IsEnabled);
        Assert.True(m.Input.CountNotes);
        Assert.Empty(m.Notes);
    }

    [Fact]
    public void Zero_target_means_no_target_and_bad_ones_are_listed()
    {
        var m = UsedeskSlaMapping.Policy(Policy(
        [
            new(1, "first_reply_time", "medium", 0),
            new(2, "close_time", null, 3600),
            new(3, "reaction_time", "medium", 60),
            new(4, "first_reply_time", "high", 60),
            new(5, "next_reply_time", "medium", 60), new(6, "next_reply_time", "medium", 120),
            new(7, "close_time", "low", SlaPolicy.MaxSeconds + 1L),
        ]));

        Assert.Equal([new SlaTarget(SlaMetric.NextReply, TicketPriority.Medium, 60)], m.Input.Targets);
        Assert.Contains(m.Notes, n => n.Contains("without a priority"));
        Assert.Contains(m.Notes, n => n.Contains("unknown metric"));
        Assert.Contains(m.Notes, n => n.Contains("unknown priority"));
        Assert.Contains(m.Notes, n => n.Contains("set twice"));
        Assert.Contains(m.Notes, n => n.Contains("longer than a year"));
        Assert.DoesNotContain(m.Notes, n => n.Contains("first_reply_time × medium"));
    }

    [Fact]
    public void Default_only_when_enabled_and_not_deleted()
    {
        Assert.True(UsedeskSlaMapping.Policy(Policy(isDefault: true)).Input.IsDefault);

        var disabled = UsedeskSlaMapping.Policy(Policy(isDefault: true, enabled: false));
        Assert.False(disabled.Input.IsDefault);
        Assert.False(disabled.Input.IsEnabled);
        Assert.Contains(disabled.Notes, n => n.Contains("ordinary policy"));

        var deleted = UsedeskSlaMapping.Policy(Policy(isDefault: true, deleted: true));
        Assert.False(deleted.Input.IsDefault);
        Assert.False(deleted.Input.IsEnabled);
        Assert.Equal("Стандарт (deleted)", deleted.Input.Name);
    }

    [Fact]
    public void Office_hours_channel_and_empty_policy_are_noted()
    {
        var m = UsedeskSlaMapping.Policy(Policy([], workTime: true, channel: 11, name: " "));

        Assert.True(m.Input.UseWorkingHours);
        Assert.Equal("Usedesk SLA 1", m.Input.Name);
        Assert.Contains(m.Notes, n => n.Contains("Office hours"));
        Assert.Contains(m.Notes, n => n.Contains("channel #11"));
        Assert.Contains(m.Notes, n => n.Contains("No targets"));
    }

    [Theory]
    [InlineData("8")]
    [InlineData(" 8 ")]
    [InlineData("{\"sla_policy_id\":8,\"sla_slot_id\":null}")]
    public void Update_sla_policy_becomes_set_sla_policy(string value)
    {
        var m = UsedeskRuleMapping.Rule(Trigger(actions: [new(1, "update_sla_policy", value, null)]), Lookups);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleAction("set_sla_policy", Vip.ToString())], m.Input.Definition.Actions);
    }

    [Fact]
    public void Policy_that_is_not_imported_disables_the_rule()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(actions: [new(1, "update_sla_policy", "10", null)]), Lookups);

        Assert.False(m.Complete);
        Assert.Contains("SLA policy #10 is not imported yet", m.Missing[0]);
        Assert.False(m.Input.IsEnabled);
    }

    [Fact]
    public void Deleted_policy_is_kept_with_a_note()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(actions: [new(1, "update_sla_policy", "4", null)]), Lookups);

        Assert.True(m.Complete);
        Assert.Contains(m.Notes, n => n.Contains("“Old (deleted)” is disabled or deleted"));
    }

    [Theory]
    [InlineData("equals", "eq")]
    [InlineData("not_equals", "neq")]
    public void Sla_policy_condition(string op, string expected)
    {
        var m = UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", "sla_policy", null, op, "1")]), Lookups);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleCondition("sla_policy", expected, Standard.ToString())], m.Input.Definition.WhatAll);
    }

    [Fact]
    public void Sla_policy_condition_without_value_is_always_met()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", "sla_policy", null, "equals", "__no_value__")]), Lookups);

        Assert.True(m.Complete);
        Assert.Empty(m.Input.Definition.WhatAll);
    }

    [Theory]
    [InlineData("sla_before_next_fail", "sla_calendar_less", "10м", RuleCatalog.SlaDueSoon, 10)]
    [InlineData("sla_before_next_fail", "sla_working_time_less", "1ч", RuleCatalog.SlaDueSoon, 60)]
    [InlineData("sla_after_last_fail", "sla_calendar_more", "1ч", RuleCatalog.SlaBreached, 60)]
    [InlineData("sla_after_last_fail", "sla_working_time_more", "30m", RuleCatalog.SlaBreached, 30)]
    public void Sla_events_become_timers(string target, string condition, string value, string type, int minutes)
    {
        var m = UsedeskRuleMapping.Rule(Trigger([new("and", target, condition, value, null)]), Lookups);

        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleTrigger(type, minutes)], m.Input.Definition.WhenAll);
        Assert.Equal(condition.Contains("working"), m.Notes.Any(n => n.Contains("calendar minutes")));
    }

    [Theory]
    [InlineData("sla_before_next_fail", "sla_calendar_more", "never fires")]
    [InlineData("sla_after_last_fail", "sla_working_time_less", "never fires")]
    [InlineData("sla_after_last_fail", "sla_calendar_equal", "never fires")]
    [InlineData("sla_before_next_fail", "datetime_more_than", "unknown SLA condition")]
    public void Sla_events_that_never_fire_in_usedesk_disable_the_rule(string target, string condition, string problem)
    {
        var m = UsedeskRuleMapping.Rule(Trigger([new("and", target, condition, "10м", null)]), Lookups);

        Assert.False(m.Complete);
        Assert.Contains(problem, m.Missing[0]);
    }

    [Fact]
    public void Sla_time_condition_is_not_supported()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", "sla_before_next_fail", null, "sla_calendar_less", "10м")]), Lookups);

        Assert.False(m.Complete);
        Assert.Contains("time left to an SLA deadline", m.Missing[0]);
    }
}
