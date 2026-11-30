using Relayo.Core;
using Relayo.Core.Automation;
using Relayo.Core.Conversations;
using Relayo.Core.Fields;

namespace Relayo.Tests;

public class TicketFieldTests
{
    private static readonly Guid Topic = Guid.NewGuid();
    private static readonly Guid Payment = Guid.NewGuid();
    private static readonly Guid Contract = Guid.NewGuid();
    private static readonly Guid Checked = Guid.NewGuid();

    private static RuleContext Context(Dictionary<Guid, string>? fields = null, string? channel = "widget:1", Guid? group = null) =>
        new(Channel.Widget, channel, Guid.NewGuid(), TicketStatus.New, null, false, null, null, group, fields ?? []);

    private static bool Matches(string op, string value, Guid field, Dictionary<Guid, string> fields) =>
        RuleMatcher.Matches(new RuleCondition("ticket_field", op, value, field), Context(fields), useWordForms: false, ignoreHtml: true);

    [Fact]
    public void Field_conditions()
    {
        var values = new Dictionary<Guid, string> { [Topic] = Payment.ToString(), [Contract] = "Договор 15/2", [Checked] = "true" };

        Assert.True(Matches("eq", Payment.ToString(), Topic, values));
        Assert.False(Matches("neq", Payment.ToString(), Topic, values));
        Assert.True(Matches("neq", Guid.NewGuid().ToString(), Topic, values));
        // Текст — без учёта регистра; «содержит» — по подстроке.
        Assert.True(Matches("eq", "договор 15/2", Contract, values));
        Assert.True(Matches("contains", "15/2", Contract, values));
        Assert.True(Matches("not_contains", "16", Contract, values));
        // Флажок: «false» — не отмечен, то есть значения нет.
        Assert.True(Matches("eq", "true", Checked, values));
        Assert.False(Matches("eq", "false", Checked, values));
        Assert.True(Matches("eq", "false", Checked, []));
        // «none» — значения нет.
        Assert.True(Matches("eq", "none", Topic, []));
        Assert.True(Matches("neq", "none", Topic, values));
        // Без поля условие не выполняется.
        Assert.False(RuleMatcher.Matches(new RuleCondition("ticket_field", "eq", "x"), Context(values), false, true));
    }

    [Fact]
    public void Child_field_is_shown_when_the_parent_has_a_value_and_conditions_match()
    {
        var parent = new TicketField("Topic", TicketFieldType.List, 0, DateTimeOffset.UtcNow);
        var child = new TicketField("Subtopic", TicketFieldType.List, 1, DateTimeOffset.UtcNow);
        child.SetParent(parent.Id);
        var widgetOnly = new TicketField("Contract", TicketFieldType.Text, 2, DateTimeOffset.UtcNow);
        widgetOnly.SetConditions(new TicketFieldConditions([new RuleCondition("channel", "eq", "widget:1")], []));
        var disabled = new TicketField("Old", TicketFieldType.Text, 3, DateTimeOffset.UtcNow);
        disabled.Configure(isActive: false, isHidden: false, isRequired: false);
        var fields = new[] { parent, child, widgetOnly, disabled };

        var empty = TicketFieldService.Visibility(fields, Context());
        Assert.True(empty(parent));
        Assert.False(empty(child));
        Assert.True(empty(widgetOnly));
        Assert.False(empty(disabled));

        var filled = TicketFieldService.Visibility(fields, Context(new() { [parent.Id] = Guid.NewGuid().ToString() }, channel: "telegram:2"));
        Assert.True(filled(child));
        Assert.False(filled(widgetOnly));
    }

    [Fact]
    public void Agent_groups_limit_the_field()
    {
        var field = new TicketField("Topic", TicketFieldType.List, 0, DateTimeOffset.UtcNow);
        var support = Guid.NewGuid();
        Assert.True(field.AvailableTo([], isAdmin: false));
        field.SetAgentGroups([support, support]);
        Assert.Single(field.AgentGroupIds);
        Assert.False(field.AvailableTo([Guid.NewGuid()], isAdmin: false));
        Assert.True(field.AvailableTo([support], isAdmin: false));
        Assert.True(field.AvailableTo([], isAdmin: true));
    }

    [Fact]
    public void Field_cannot_be_its_own_parent()
    {
        var field = new TicketField("Topic", TicketFieldType.List, 0, DateTimeOffset.UtcNow);
        Assert.Throws<DomainException>(() => field.SetParent(field.Id));
    }

    [Fact]
    public void Values_by_field_type()
    {
        var list = new TicketField("Topic", TicketFieldType.List, 0, DateTimeOffset.UtcNow);
        var open = new TicketFieldOption(list.Id, "Payment", 0);
        var hidden = new TicketFieldOption(list.Id, "Bot only", 1);
        hidden.Update("Bot only", 1, isHidden: true);
        var deleted = new TicketFieldOption(list.Id, "Old", 2);
        deleted.MarkDeleted();
        list.Options.AddRange([open, hidden, deleted]);

        Assert.Equal(open.Id, TicketFieldService.Parse(list, open.Id.ToString(), forAgent: true).Value!.Value.OptionId);
        // Скрытый вариант ставит только правило, удалённый — никто.
        Assert.NotNull(TicketFieldService.Parse(list, hidden.Id.ToString(), forAgent: true).Problem);
        Assert.Null(TicketFieldService.Parse(list, hidden.Id.ToString(), forAgent: false).Problem);
        Assert.NotNull(TicketFieldService.Parse(list, deleted.Id.ToString(), forAgent: false).Problem);
        Assert.Null(TicketFieldService.Parse(list, "none", forAgent: true).Value);

        var checkbox = new TicketField("Checked", TicketFieldType.Checkbox, 1, DateTimeOffset.UtcNow);
        Assert.Equal("true", TicketFieldService.Parse(checkbox, "true", true).Value!.Value.Text);
        Assert.Null(TicketFieldService.Parse(checkbox, "false", true).Value);
        Assert.NotNull(TicketFieldService.Parse(checkbox, "1", true).Problem);

        var text = new TicketField("Contract", TicketFieldType.Text, 2, DateTimeOffset.UtcNow);
        Assert.Equal("15/2", TicketFieldService.Parse(text, "  15/2 ", true).Value!.Value.Text);
        Assert.NotNull(TicketFieldService.Parse(text, new string('x', 256), true).Problem);
    }
}
