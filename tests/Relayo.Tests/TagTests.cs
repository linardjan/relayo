using Relayo.Core;
using Relayo.Core.Automation;
using Relayo.Core.Conversations;
using Relayo.Core.Fields;
using Relayo.Core.Tags;
using Relayo.Internal.Usedesk;

namespace Relayo.Tests;

public class TagTests
{
    private static readonly Guid Distribute = Guid.NewGuid();
    private static readonly Guid Remind = Guid.NewGuid();

    private static readonly UsedeskRuleLookups Lookups = UsedeskRuleLookups.Empty with
    {
        Tags = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase) { ["Распределить"] = Distribute, ["Напоминание"] = Remind },
    };

    private static UsedeskTrigger Trigger(IReadOnlyList<UsedeskTriggerTarget>? targets = null,
        IReadOnlyList<UsedeskTriggerCondition>? conditions = null, IReadOnlyList<UsedeskTriggerAction>? actions = null) =>
        new(1, "Tags", null, true, false, 0, true, true, false,
            targets ?? [new("and", "message_from_client", null, null, null)], conditions ?? [],
            actions ?? [new(1, "create_comment", "Hello!", null)]);

    [Theory]
    [InlineData("  Оплата   по  счёту ", "Оплата по счёту")]
    [InlineData("VIP", "VIP")]
    public void Tag_name_is_trimmed(string name, string expected) => Assert.Equal(expected, Tag.Normalize(name));

    [Fact]
    public void Empty_or_long_tag_name_is_rejected()
    {
        Assert.Throws<DomainException>(() => Tag.Normalize("   "));
        Assert.Throws<DomainException>(() => Tag.Normalize(new string('a', Tag.NameMaxLength + 1)));
    }

    [Fact]
    public void Tag_condition_checks_whether_the_ticket_has_the_tag()
    {
        var ctx = new RuleContext(Channel.Widget, null, Guid.NewGuid(), TicketStatus.New, null, false, null, null,
            Tags: new HashSet<Guid> { Distribute });
        Assert.True(RuleMatcher.Matches(new RuleCondition("tag", "eq", Distribute.ToString()), ctx, false, true));
        Assert.False(RuleMatcher.Matches(new RuleCondition("tag", "neq", Distribute.ToString()), ctx, false, true));
        Assert.False(RuleMatcher.Matches(new RuleCondition("tag", "eq", Remind.ToString()), ctx, false, true));
        Assert.True(RuleMatcher.Matches(new RuleCondition("tag", "neq", Remind.ToString()), ctx, false, true));
        // Тегов у тикета нет.
        var empty = ctx with { Tags = null };
        Assert.True(RuleMatcher.Matches(new RuleCondition("tag", "neq", Distribute.ToString()), empty, false, true));
    }

    [Fact]
    public void Rule_using_a_tag_is_found()
    {
        var d = new RuleDefinition([], [], [new RuleCondition("tag", "eq", Distribute.ToString())], [], [new RuleAction("add_tag", Remind.ToString())]);
        Assert.True(TagService.UsesTag(d, Distribute));
        Assert.True(TagService.UsesTag(d, Remind));
        Assert.False(TagService.UsesTag(d, Guid.NewGuid()));
    }

    [Theory]
    [InlineData("Распределить", new[] { "Распределить" })]
    [InlineData("Вес торта, доставка", new[] { "Вес торта", "доставка" })]
    [InlineData("[\"a\",\"b\"]", new[] { "a", "b" })]
    [InlineData("__no_value__", new string[0])]
    public void Usedesk_tag_values_are_split(string value, string[] expected) =>
        Assert.Equal(expected, UsedeskRuleMapping.TagList(value));

    [Fact]
    public void Usedesk_tag_actions_and_conditions_are_imported()
    {
        // Как на проде: правило ставит «Распределить», другое — распределяет и снимает его.
        var m = UsedeskRuleMapping.Rule(Trigger(
            conditions: [new("and", "tag", null, "text_equals", "Распределить"), new("and", "tag", null, "text_not_equals", "Напоминание")],
            actions: [new(1, "add_tags", "Напоминание", null), new(2, "delete_tags", "распределить", null)]), Lookups);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleCondition("tag", "eq", Distribute.ToString()), new RuleCondition("tag", "neq", Remind.ToString())],
            m.Input.Definition.WhatAll);
        Assert.Equal([new RuleAction("add_tag", Remind.ToString()), new RuleAction("remove_tag", Distribute.ToString())],
            m.Input.Definition.Actions);
    }

    [Fact]
    public void Usedesk_tag_names_are_collected_for_creation()
    {
        var t = Trigger(conditions: [new("and", "tag", null, "text_equals", "Новый"), new("and", "tag", null, "text_equals", "37 Вывод")],
            actions: [new(1, "add_tags", "Распределить, новый", null)]);
        var fieldTags = new Dictionary<string, UsedeskFieldTag>(StringComparer.OrdinalIgnoreCase)
        {
            ["37 Вывод"] = new(Guid.NewGuid(), Guid.NewGuid(), "Тематика"),
        };
        // Тег поля не создаётся: условие на него станет условием на поле.
        Assert.Equal(["Распределить", "новый"], UsedeskRuleMapping.TagNames(t, Lookups with { FieldTags = fieldTags }));
    }

    [Fact]
    public void Usedesk_condition_on_a_field_tag_becomes_a_field_condition()
    {
        var fieldId = Guid.NewGuid();
        var optionId = Guid.NewGuid();
        var lookups = Lookups with
        {
            FieldTags = new Dictionary<string, UsedeskFieldTag>(StringComparer.OrdinalIgnoreCase) { ["37 Вывод"] = new(fieldId, optionId, "Тематика") },
        };
        var m = UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", "tag", null, "text_not_equals", "37 вывод")]), lookups);
        Assert.True(m.Complete);
        Assert.Equal([new RuleCondition("ticket_field", "neq", optionId.ToString(), fieldId)], m.Input.Definition.WhatAll);
        Assert.Contains(m.Notes, n => n.Contains("Тематика", StringComparison.Ordinal));

        // Поле ещё не перенесено — правило выключено с причиной.
        var pending = lookups with
        {
            FieldTags = new Dictionary<string, UsedeskFieldTag>(StringComparer.OrdinalIgnoreCase) { ["37 Вывод"] = new(null, null, "Тематика") },
        };
        var p = UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", "tag", null, "text_equals", "37 Вывод")]), pending);
        Assert.Contains(p.Missing, x => x.Contains("import Ticket fields first", StringComparison.Ordinal));
    }

    [Fact]
    public void Field_tags_come_from_list_fields_with_add_tag()
    {
        var fieldId = Guid.NewGuid();
        var optionId = Guid.NewGuid();
        UsedeskField Field(int id, int type, bool addTag) => new(id, "Тематика", type, null, false, true, false, addTag, null, false, 0,
            [new UsedeskFieldOption(id * 10, " 37  Вывод ", 0, false)], []);
        var links = new Dictionary<int, UsedeskFieldLink> { [1] = new(fieldId, TicketFieldType.List, new Dictionary<int, Guid> { [10] = optionId }) };

        var tags = UsedeskFieldMapping.FieldTags([Field(1, 2, true), Field(2, 2, false), Field(3, 1, true)], links);
        Assert.Equal(["Тематика:37 Вывод", "37 Вывод"], tags.Keys);
        Assert.Equal(new UsedeskFieldTag(fieldId, optionId, "Тематика"), tags["37 вывод"]);
        Assert.Equal(new UsedeskFieldTag(fieldId, optionId, "Тематика"), tags["тематика:37 Вывод"]);
    }

    [Fact]
    public void Usedesk_tags_event_is_imported()
    {
        var any = UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "ticket_changed", "tags", null, null)]), Lookups);
        Assert.Equal([new RuleTrigger(RuleCatalog.TagsChanged)], any.Input.Definition.WhenAll);

        var added = UsedeskRuleMapping.Rule(Trigger(targets: [new("and", "ticket_changed", "tags", "__no_value__", "Распределить")]), Lookups);
        Assert.True(added.Complete);
        Assert.Equal([new RuleCondition("tag", "eq", Distribute.ToString())], added.Input.Definition.WhatAll);
    }

    [Fact]
    public void Usedesk_tag_condition_without_value_is_always_met()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", "tag", null, "text_equals", "-")]), Lookups);
        Assert.True(m.Complete);
        Assert.Empty(m.Input.Definition.WhatAll);
    }

    [Fact]
    public void Usedesk_tag_condition_with_other_operators_is_not_imported()
    {
        var m = UsedeskRuleMapping.Rule(Trigger(conditions: [new("and", "tag", null, "text_contains", "Распред")]), Lookups);
        Assert.False(m.Complete);
    }
}
