using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Relayo.Core.Automation;
using Relayo.Core.Conversations;
using Relayo.Core.Fields;

namespace Relayo.Internal.Usedesk;

/// <summary>
/// Что уже перенесено в Relayo: на это ссылаются условия и действия правил.
/// <paramref name="Channels"/> — company_email_channels.id → ключ канала правил (widget:…, telegram:…, whatsapp:…);
/// <paramref name="EmailChannels"/> — перенесённые почтовые каналы: условий по ним в правилах пока нет;
/// <paramref name="Fields"/> — перенесённые доп. поля (ticket_fields.id);
/// <paramref name="Tags"/> — теги Relayo по имени (без учёта регистра): их создают до сопоставления (<see cref="UsedeskRuleMapping.TagNames"/>);
/// <paramref name="FieldTags"/> — теги, которые в Usedesk ставит значение доп. поля (add_tag): имя варианта → поле и вариант;
/// <paramref name="SlaPolicies"/> — перенесённые политики SLA (sla.id);
/// <paramref name="Companies"/> — перенесённые компании клиентов (client_companies.id).
/// </summary>
public sealed record UsedeskRuleLookups(
    IReadOnlyDictionary<int, Guid> Users,
    IReadOnlyDictionary<int, Guid> Groups,
    IReadOnlyDictionary<int, string> Channels,
    IReadOnlySet<int> EmailChannels,
    IReadOnlyDictionary<int, UsedeskFieldLink>? Fields = null,
    IReadOnlyDictionary<string, Guid>? Tags = null,
    IReadOnlyDictionary<string, UsedeskFieldTag>? FieldTags = null,
    IReadOnlyDictionary<int, UsedeskChannelRef>? UsedeskChannels = null,
    IReadOnlyDictionary<int, UsedeskSlaLink>? SlaPolicies = null,
    IReadOnlyDictionary<int, Guid>? Companies = null)
{
    public static readonly UsedeskRuleLookups Empty = new(new Dictionary<int, Guid>(), new Dictionary<int, Guid>(),
        new Dictionary<int, string>(), new HashSet<int>());
}

/// <summary>
/// Канал Usedesk, на который ссылаются условия правил: по нему видно, удалён ли он и какого он вида
/// (<see cref="UsedeskImportService.Platform"/>).
/// </summary>
public sealed record UsedeskChannelRef(string Name, string Platform, bool Deleted);

/// <summary>
/// Тег, который в Usedesk ставит доп. поле с add_tag: вариант списка с тем же именем. В Relayo значения полей тегами
/// не становятся — условие на такой тег переносится условием на поле.
/// </summary>
/// <param name="FieldId">null — поле ещё не перенесено.</param>
/// <param name="Value">Значение поля в условии Relayo: id варианта, «true» у флажка, текст; null — поле не перенесено.</param>
/// <param name="Text">Текстовое поле: ключ — «Поле:», значение — часть имени тега после двоеточия.</param>
public sealed record UsedeskFieldTag(Guid? FieldId, string? Value, string FieldName, bool Text = false);

/// <summary>Перенесённое доп. поле: id в Relayo, тип и варианты (ticket_field_options.id → id варианта).</summary>
public sealed record UsedeskFieldLink(Guid Id, TicketFieldType Type, IReadOnlyDictionary<int, Guid> Options);

/// <summary>
/// Правило Usedesk в виде правила Relayo. <paramref name="Missing"/> — что не перенесено: тогда правило выключено,
/// а список дописан в описание. <paramref name="Notes"/> — оговорки, правило с ними переносится как есть.
/// </summary>
public sealed record RuleMapping(RuleInput Input, IReadOnlyList<string> Missing, IReadOnlyList<string> Notes)
{
    public bool Complete => Missing.Count == 0;
}

/// <summary>
/// Сопоставление правил Usedesk (triggers, trigger_targets, trigger_conditions, trigger_actions) с правилами Relayo —
/// docs/usedesk-migration.md, 2.12. Без обращений к базам: всё, что здесь решается, проверяют модульные тесты.
/// Часть без пары в Relayo не выбрасывается молча: правило переносится выключенным с перечнем неперенесённого —
/// из «всех условий» пропажа расширила бы правило, из действий — выполнила бы его наполовину.
/// </summary>
public static partial class UsedeskRuleMapping
{
    private const int MaxMinutes = 7 * 24 * 60;

    /// <summary>ticket_statuses Usedesk: набор общий для всего Usedesk (2.3).</summary>
    private static readonly Dictionary<int, string> StatusNames = new()
    {
        [1] = "Opened", [2] = "Solved", [3] = "Closed", [4] = "Deleted", [5] = "Pending",
        [6] = "In progress", [7] = "Spam", [8] = "New", [9] = "Delivery", [10] = "Merged",
    };

    public static RuleMapping Rule(UsedeskTrigger t, UsedeskRuleLookups lookups)
    {
        var missing = new List<string>();
        var notes = new List<string>();

        // События. Условие, которое следует из события («статус стал X»), добавляется к «всем условиям», когда событие
        // у правила одно; несколько «стал X» одного вида через «или» — одно событие и «одно из условий» (OneOf).
        var whenAll = new List<RuleTrigger>();
        var whenAny = new List<RuleTrigger>();
        var derived = new List<RuleCondition>();
        var derivedAny = new List<RuleCondition>();
        var events = new List<(RuleTrigger Trigger, RuleCondition? Condition, UsedeskTriggerTarget Target)>();
        var droppedEvents = 0;
        foreach (var target in t.Targets)
        {
            // «Статус стал Spam / Deleted…» — таких статусов в Relayo нет: среди событий «или» это событие не наступит.
            if (t.Targets.Count > 1 && IsOr(target.Boolean) && StatusRelayoLacks(target) is { } lacking)
            {
                notes.Add($"Event “{Describe(target)}” dropped: Relayo has no status {lacking}, tickets never get it");
                droppedEvents++;
                continue;
            }
            var (trigger, condition, problem) = Event(target, lookups, notes);
            if (problem is not null)
            {
                missing.Add(problem);
                continue;
            }
            (IsOr(target.Boolean) ? whenAny : whenAll).Add(trigger!);
            events.Add((trigger!, condition, target));
        }
        if (droppedEvents > 0 && events.Count == 0 && missing.Count == 0)
            missing.Add("All its events are statuses Relayo does not have: the rule cannot fire");
        if (events.Any(e => e.Condition is not null))
        {
            if (events.Count == 1)
                derived.Add(events[0].Condition!);
            else if (OneOf(events, t) is { } combined)
            {
                whenAll.Clear();
                whenAny = [combined.Trigger];
                derivedAny.AddRange(combined.Conditions);
                notes.Add("Several “changes to” events: imported as one event and “one of the conditions”");
            }
            else
                foreach (var e in events.Where(e => e.Condition is not null))
                {
                    // «Поле стало X» — значением в самом событии; прочие «стало X» (статус, приоритет…) — только условием.
                    if (e.Trigger.Type == RuleCatalog.FieldChanged && e.Condition is { Field: "ticket_field", Operator: "eq" } c
                        && c.FieldId == e.Trigger.FieldId)
                    {
                        var list = IsOr(e.Target.Boolean) ? whenAny : whenAll;
                        list[list.FindIndex(x => ReferenceEquals(x, e.Trigger))] = e.Trigger with { To = c.Value };
                    }
                    else
                        missing.Add($"Event “{Describe(e.Target)}”: the value it changes to can be checked only when it is the only event");
                }
        }

        var whatAll = new List<RuleCondition>(derived);
        var whatAny = new List<RuleCondition>(derivedAny);
        var anyAlwaysMet = false;
        var anyNeverMet = false;
        foreach (var c in t.Conditions)
        {
            // Канал, из которого в Relayo тикетов не будет (удалён в Usedesk или такого вида каналов в Relayo нет).
            // «Канал = такой» никогда не выполняется, «канал ≠ такой» — всегда.
            if (NoTicketsChannel(c, lookups) is { } gone)
            {
                var what = $"channel #{gone.Id}{(gone.Name is { } dn ? $" “{dn}”" : "")}";
                if (c.Condition?.Trim() is "not_equals")
                {
                    notes.Add($"Condition “channel is not {what}” dropped: {gone.Why}, the condition is always met");
                    if (IsOr(c.Boolean))
                        anyAlwaysMet = true;
                }
                else if (IsOr(c.Boolean))
                {
                    notes.Add($"Condition “channel is {what}” dropped: {gone.Why}, Relayo gets no tickets from it");
                    anyNeverMet = true;
                }
                else
                    missing.Add($"Condition “channel equals {gone.Id}”: {what} — {gone.Why}, the rule cannot fire on new tickets");
                continue;
            }
            var (condition, problem) = Condition(c, lookups, notes);
            if (condition is not null)
                (IsOr(c.Boolean) ? whatAny : whatAll).Add(condition);
            else if (problem is not null)
                missing.Add(problem);
            // Условие без значения выполнено всегда: в «одном из условий» оно делает выполненной всю группу.
            else if (IsOr(c.Boolean))
                anyAlwaysMet = true;
        }
        if (anyAlwaysMet)
            whatAny.Clear();
        else if (anyNeverMet && whatAny.Count == 0)
            missing.Add("“One of the conditions”: Relayo gets no tickets from any of its channels, the rule cannot fire on new tickets");

        var actions = new List<RuleAction>();
        foreach (var a in t.Actions.OrderBy(a => a.Id))
        {
            if (a.Action.Trim() is "add_tags" or "delete_tags")
            {
                var (tagActions, tagProblem) = TagActions(a, lookups);
                if (tagProblem is not null)
                    missing.Add(tagProblem);
                else
                    actions.AddRange(tagActions);
                continue;
            }
            var (action, problem) = Action(a, lookups, notes);
            if (action is null)
                missing.Add(problem!);
            else
                actions.Add(action);
        }

        if (whenAll.Count + whenAny.Count == 0 && !t.Manual && t.Targets.Count == 0)
            missing.Add("The rule has no events");
        if (actions.Count == 0 && t.Actions.Count == 0)
            missing.Add("The rule has no actions");

        var name = UsedeskMapping.Clip(t.Name, Core.Automation.Rule.NameMaxLength) is { Length: > 0 } n ? n : $"Usedesk rule {t.Id}";
        // Удалённое правило — для истории (журнал старых тикетов ссылается на него): выключенным, с пометкой в имени.
        if (t.Deleted)
        {
            name = UsedeskMapping.DeletedName(name, Core.Automation.Rule.NameMaxLength);
            notes.Insert(0, "Deleted in Usedesk: imported disabled for the history");
        }
        else if (missing.Count > 0 && t.Enabled)
            notes.Insert(0, "Imported disabled: some parts have no match in Relayo");
        else if (!t.Enabled)
            notes.Insert(0, "Disabled in Usedesk: imported disabled");

        var input = new RuleInput(
            name,
            Description(t.Description, missing),
            IsEnabled: t.Enabled && !t.Deleted && missing.Count == 0,
            IsManual: t.Manual,
            UseWordForms: t.UseWordForms,
            IgnoreHtml: t.IgnoreHtml,
            // В Usedesk нет ни признака, ни действия «остановить обработку».
            StopProcessing: false,
            new RuleDefinition(whenAll, whenAny, whatAll, whatAny, actions));
        return new RuleMapping(input, missing, notes.Distinct().ToList());
    }

    /// <summary>
    /// Несколько событий одного вида через «или» («статус стал Pending» или «стал In progress», «поле 41 стало 355» или
    /// «стало 667») — одно событие и «одно из условий». Только если все события такие (иначе условия сузили бы другие
    /// события) и своих «одного из условий» у правила нет. Закрытие — status_changed со статусом Closed: при закрытии
    /// правила получают и его. Событие без значения («статус изменился») — без условий.
    /// </summary>
    private static (RuleTrigger Trigger, List<RuleCondition> Conditions)? OneOf(
        IReadOnlyList<(RuleTrigger Trigger, RuleCondition? Condition, UsedeskTriggerTarget Target)> events, UsedeskTrigger t)
    {
        if (events.Any(e => !IsOr(e.Target.Boolean) || e.Trigger.From is not null || e.Trigger.To is not null)
            || t.Conditions.Any(c => IsOr(c.Boolean)))
            return null;
        var normalized = events.Select(e => e.Trigger.Type == "ticket_closed"
            ? (Trigger: new RuleTrigger("status_changed"), Condition: (RuleCondition?)new RuleCondition("status", "eq", nameof(TicketStatus.Closed)))
            : (e.Trigger, e.Condition)).ToList();
        var first = normalized[0].Trigger;
        if (normalized.Any(e => e.Trigger.Type != first.Type || e.Trigger.FieldId != first.FieldId || e.Trigger.Minutes != first.Minutes))
            return null;
        if (normalized.Any(e => e.Condition is null))
            return (first, []);
        return (first, normalized.Select(e => e.Condition!).Distinct().ToList());
    }

    /// <summary>«Статус стал X», где X — статус Usedesk, которого в Relayo нет (Spam, Deleted, Delivery).</summary>
    private static string? StatusRelayoLacks(UsedeskTriggerTarget e) =>
        e.Target.Trim() == "ticket_changed" && e.Condition?.Trim() == "status_id" && IsAny(e.Value)
        && TryInt(e.NewValue, out var id) && id is 4 or 7 or 9
            ? StatusNames[id]
            : null;

    /// <summary>Описание Usedesk и перечень неперенесённого — чтобы разобрать правило по описанию в Relayo.</summary>
    private static string? Description(string? original, IReadOnlyList<string> missing)
    {
        var text = UsedeskMapping.StripHtml(original);
        if (missing.Count > 0)
            text = (text.Length > 0 ? text + "\n\n" : string.Empty) + "Not imported from Usedesk:\n" + string.Join("\n", missing.Select(m => "- " + m));
        text = text.Length <= Core.Automation.Rule.DescriptionMaxLength ? text : text[..(Core.Automation.Rule.DescriptionMaxLength - 1)] + "…";
        return text.Length == 0 ? null : text;
    }

    private static (RuleTrigger? Trigger, RuleCondition? Condition, string? Problem) Event(UsedeskTriggerTarget e,
        UsedeskRuleLookups lookups, List<string> notes)
    {
        var condition = e.Condition?.Trim() ?? string.Empty;
        string Unsupported(string why) => $"Event “{Describe(e)}”: {why}";

        switch (e.Target.Trim())
        {
            case "message_from_client" when condition.Length == 0:
                return (new RuleTrigger("client_message"), null, null);
            case "message_from_client" when condition == "datetime_working_time" && e.Value?.Trim() == "not_working_time":
                notes.Add("Out-of-hours event: set the working hours of the site in Relayo");
                return (new RuleTrigger("out_of_hours_message"), null, null);
            case "message_from_agent" when condition.Length == 0:
                return (new RuleTrigger("operator_replied"), null, null);
            case "comment_from_agent" when condition.Length == 0:
                notes.Add("Internal note event: only notes written by agents, notes added by rules do not start rules");
                return (new RuleTrigger(RuleCatalog.NoteAdded), null, null);
            case "ticket_created":
                return (new RuleTrigger("ticket_created"), null, null);

            case "ticket_changed" when condition == "status_id":
            {
                if (!IsAny(e.Value))
                    return (null, null, Unsupported("Relayo cannot check the previous status"));
                if (IsAny(e.NewValue))
                    return (new RuleTrigger("status_changed"), null, null);
                var (status, problem) = Status(e.NewValue, notes);
                if (status is null)
                    return (null, null, Unsupported(problem!));
                return status == TicketStatus.Closed
                    ? (new RuleTrigger("ticket_closed"), null, null)
                    : (new RuleTrigger("status_changed"), new RuleCondition("status", "eq", status.ToString()), null);
            }
            case "ticket_changed" when condition == "assignee_id":
            {
                if (!IsAny(e.Value))
                    return (null, null, Unsupported("Relayo cannot check the previous assignee"));
                if (IsAny(e.NewValue))
                    return (new RuleTrigger("ticket_assigned"), null, null);
                var (user, problem) = User(e.NewValue, lookups, allowNone: false);
                return user is null
                    ? (null, null, Unsupported(problem!))
                    : (new RuleTrigger("ticket_assigned"), new RuleCondition("assignee", "eq", user), null);
            }

            // Смена доп. поля: событие «изменилось поле» и, если задано, условие «поле = новое значение».
            case "ticket_changed" when condition.StartsWith(FieldPrefix, StringComparison.Ordinal):
            {
                var (field, problem) = Field(condition, lookups);
                if (field is null)
                    return (null, null, Unsupported(problem!));
                var trigger = new RuleTrigger(RuleCatalog.FieldChanged, FieldId: field.Id);
                if (!IsAny(e.Value))
                {
                    // «Было X» (и, если задано, «стало Y») — в самом событии: правило получает значения до и после.
                    if (field.Type != TicketFieldType.Checkbox)
                    {
                        var (from, fromProblem) = FieldValue(field, e.Value);
                        if (from is null)
                            return (null, null, Unsupported(fromProblem!));
                        string? to = null;
                        if (!IsAny(e.NewValue))
                        {
                            (to, var toProblem) = FieldValue(field, e.NewValue);
                            if (to is null)
                                return (null, null, Unsupported(toProblem!));
                        }
                        return (trigger with { From = from, To = to }, null, null);
                    }
                    // У флажка два состояния: «было снято → стало отмечено» — то же, что «изменилось и отмечено».
                    var (before, beforeProblem) = FieldValue(field, e.Value);
                    if (before is null)
                        return (null, null, Unsupported(beforeProblem!));
                    var after = before == "true" ? "false" : "true";
                    if (!IsAny(e.NewValue) && FieldValue(field, e.NewValue).Value != after)
                        return (null, null, Unsupported("the checkbox has the same value before and after"));
                    return (trigger, new RuleCondition("ticket_field", "eq", after, field.Id), null);
                }
                if (IsAny(e.NewValue))
                    return (trigger, null, null);
                var (value, valueProblem) = FieldValue(field, e.NewValue);
                return value is null
                    ? (null, null, Unsupported(valueProblem!))
                    : (trigger, new RuleCondition("ticket_field", "eq", value, field.Id), null);
            }
            // Сообщение с полем у события («сообщение клиента, ticket_field__134 → 1»): событие и условие «поле = значение».
            case "message_from_client" or "message_from_agent" when condition.StartsWith(FieldPrefix, StringComparison.Ordinal):
            {
                var (field, problem) = Field(condition, lookups);
                if (field is null)
                    return (null, null, Unsupported(problem!));
                var raw = IsAny(e.NewValue) ? e.Value : e.NewValue;
                if (IsAny(raw))
                    return (null, null, Unsupported("unknown field event"));
                var (value, valueProblem) = FieldValue(field, raw);
                if (value is null)
                    return (null, null, Unsupported(valueProblem!));
                notes.Add("Message event with a field: imported as the event and the condition “field = value”");
                return (new RuleTrigger(e.Target.Trim() == "message_from_client" ? "client_message" : "operator_replied"),
                    new RuleCondition("ticket_field", "eq", value, field.Id), null);
            }

            // Смена приоритета сотрудником: событие и, если задан, условие «приоритет = новый».
            case "ticket_changed" when condition == "priority":
            {
                if (!IsAny(e.Value))
                    return (null, null, Unsupported("Relayo cannot check the previous priority"));
                var trigger = new RuleTrigger(RuleCatalog.PriorityChanged);
                if (IsAny(e.NewValue))
                    return (trigger, null, null);
                var priority = Priority(e.NewValue);
                return priority is null
                    ? (null, null, Unsupported($"unknown priority “{Short(e.NewValue)}”"))
                    : (trigger, new RuleCondition("priority", "eq", priority.ToString()), null);
            }
            // Теги изменились: событие и, если задан, условие «тег есть» (или поле — у тега из доп. поля).
            case "ticket_changed" when condition == "tags":
            {
                if (!IsAny(e.Value))
                    return (null, null, Unsupported("Relayo cannot check the previous tags"));
                var trigger = new RuleTrigger(RuleCatalog.TagsChanged);
                if (IsAny(e.NewValue))
                    return (trigger, null, null);
                var names = TagList(e.NewValue);
                if (names.Count != 1)
                    return (null, null, Unsupported("only one tag can be checked"));
                var (tagCondition, problem) = TagCondition(names[0], "eq", lookups, notes);
                return tagCondition is null ? (null, null, Unsupported(problem!)) : (trigger, tagCondition, null);
            }
            // Тикет переоткрыт напоминанием.
            case "reminder_run" when condition.Length == 0 && IsAny(e.Value):
                return (new RuleTrigger(RuleCatalog.ReminderFired), null, null);
            // «Напоминание сработало» с «до напоминания меньше N»: в момент срабатывания времени до него не осталось —
            // условие выполнено всегда. «Больше N» — не выполняется никогда.
            case "reminder_run" when condition is "reminder_calendar_less" or "reminder_working_time_less":
                notes.Add("Event “reminder fired” with “less than N before the reminder”: always met when the reminder fires");
                return (new RuleTrigger(RuleCatalog.ReminderFired), null, null);
            case "reminder_run" when condition is "reminder_calendar_more" or "reminder_working_time_more":
                return (null, null, Unsupported("“more than N before the reminder” is never met when the reminder fires"));

            // По времени: «прошло больше N» с последнего сообщения клиента или сотрудника — наши таймеры.
            case "last_client_commented_at" or "last_user_commented_at" when condition is "datetime_more_than" or "datetime_passed":
            {
                var (minutes, problem) = Interval(e.Value, notes);
                if (minutes is null)
                    return (null, null, Unsupported(problem!));
                var client = e.Target.Trim() == "last_client_commented_at";
                notes.Add(client
                    ? "Timer: Relayo counts from the first unanswered client message and fires only if no agent replied"
                    : "Timer: Relayo counts from the last agent reply and fires only if the client has not answered");
                return (new RuleTrigger(client ? RuleEngine.NoOperatorReply : RuleEngine.NoClientReply, minutes), null, null);
            }

            // «Прошло N» с последнего изменения тикета / с его создания — таймеры от времени тикета.
            case "last_updated_at" or "published_at" when condition is "datetime_more_than" or "datetime_passed":
            {
                var (minutes, problem) = Interval(e.Value, notes);
                if (minutes is null)
                    return (null, null, Unsupported(problem!));
                var idle = e.Target.Trim() == "last_updated_at";
                notes.Add(idle
                    ? "Timer “no changes”: counted from the last message, note or change of the ticket; fires once per pause and only for open tickets"
                    : "Timer “since the ticket was created”: fires once and only if the ticket is still open");
                return (new RuleTrigger(idle ? RuleCatalog.NoTicketUpdate : RuleCatalog.TicketAge, minutes), null, null);
            }

            // SLA: «до нарушения меньше N» — за N до срока, «после нарушения больше N» — через N после срока. Обратные
            // пары («до нарушения больше N», «после нарушения меньше N») Usedesk не планирует вовсе: правило не срабатывало.
            case "sla_before_next_fail" or "sla_after_last_fail":
            {
                var before = e.Target.Trim() == "sla_before_next_fail";
                var working = condition.StartsWith("sla_working_time_", StringComparison.Ordinal);
                var direction = condition.Replace("sla_working_time_", "").Replace("sla_calendar_", "");
                if (!condition.StartsWith("sla_calendar_", StringComparison.Ordinal) && !working)
                    return (null, null, Unsupported("unknown SLA condition"));
                if (direction != (before ? "less" : "more"))
                    return (null, null, Unsupported(before
                        ? "“more than N before the deadline” never fires in Usedesk"
                        : "“less than N after the deadline” never fires in Usedesk"));
                var (minutes, problem) = Interval(e.Value, notes);
                if (minutes is null)
                    return (null, null, Unsupported(problem!));
                if (working)
                    notes.Add("SLA timer in working time: Relayo counts calendar minutes (the same with office hours around the clock)");
                notes.Add(before
                    ? "SLA timer: fires N minutes before any deadline of the ticket (at once if less is left)"
                    : "SLA timer: fires N minutes after a missed deadline, if it is still not met");
                return (new RuleTrigger(before ? RuleCatalog.SlaDueSoon : RuleCatalog.SlaBreached, minutes), null, null);
            }

            default:
                return (null, null, Unsupported(EventProblem(e.Target.Trim(), condition)));
        }
    }

    private static string EventProblem(string target, string condition) => target switch
    {
        "ticket_changed" => condition.StartsWith("ticket_field", StringComparison.Ordinal) ? "custom fields are not in Relayo yet"
            : condition == "priority" ? "unknown priority event"
            : "Relayo has no such event",
        "comment_from_agent" => "Relayo checks only the note event itself, without conditions of the event",
        "message_from_bot" => "Relayo has no event for bot messages",
        "trigger" => "Relayo has no “another rule ran” event (changes made by rules do start rules)",
        "always" => "Relayo has no “any change” event",
        "published_at" or "last_updated_at" => "only “more than N” timers are supported",
        "last_client_commented_at" or "last_user_commented_at" => "only “more than N” timers are supported",
        "message_from_client" or "message_from_agent" => "time conditions of events are not in Relayo yet",
        _ when target.Contains("reminder", StringComparison.Ordinal) => "Relayo has no event for the time left before a reminder",
        _ => "Relayo has no such event",
    };

    internal static (RuleCondition? Condition, string? Problem) Condition(UsedeskTriggerCondition c, UsedeskRuleLookups lookups,
        List<string> notes)
    {
        var target = c.Target.Trim();
        var op = c.Condition?.Trim() ?? string.Empty;
        string Unsupported(string why) => $"Condition “{target} {op} {Short(c.Value)}”: {why}";

        // Условие без значения («-», «__no_value__», пусто) Usedesk считает выполненным (TriggerCondition::check): оно
        // ничего не проверяет и пропускается. «0» — значение («без группы», «никому не назначен»). Флаги «да / нет»
        // и текст сообщения сюда не относятся.
        if (IsAny(c.Value) && op is not ("yes" or "no")
            && (target is "status" or "assignee" or "group" or "channel" or "ticket_priority" or "tag" or "sla_policy"
                || target.StartsWith(FieldPrefix, StringComparison.Ordinal)))
        {
            notes.Add($"Condition “{target} {op}” has no value: Usedesk treats it as always met, it is not imported");
            return (null, null);
        }

        var equality = op switch
        {
            "equals" or "group_equals" => "eq",
            "not_equals" or "group_not_equals" => "neq",
            _ => null,
        };

        switch (target)
        {
            case "status" when equality is not null:
            {
                var (status, problem) = Status(c.Value, notes);
                return status is null ? (null, Unsupported(problem!)) : (new RuleCondition("status", equality, status.ToString()), null);
            }
            case "assignee" when equality is not null:
            {
                var (user, problem) = User(c.Value, lookups, allowNone: true);
                return user is null ? (null, Unsupported(problem!)) : (new RuleCondition("assignee", equality, user), null);
            }
            case "group" when equality is not null:
            {
                if (IsNone(c.Value))
                    return (new RuleCondition("group", equality, "none"), null);
                if (!TryInt(c.Value, out var id))
                    return (null, Unsupported("unknown group format"));
                return lookups.Groups.TryGetValue(id, out var group)
                    ? (new RuleCondition("group", equality, group.ToString()), null)
                    : (null, Unsupported($"group #{id} is not imported yet"));
            }
            case "channel" when equality is not null:
            {
                if (!TryInt(c.Value, out var id))
                    return (null, Unsupported("unknown channel format"));
                if (lookups.Channels.TryGetValue(id, out var key))
                    return (new RuleCondition("channel", equality, key), null);
                if (lookups.EmailChannels.Contains(id))
                    return (null, Unsupported("rule conditions on email channels are not in Relayo yet"));
                if (lookups.UsedeskChannels?.TryGetValue(id, out var channel) == true)
                    return (null, Unsupported(channel.Platform.Trim().ToLowerInvariant() == "email"
                        ? $"channel #{id} “{channel.Name}” (email): rule conditions on email channels are not in Relayo yet"
                        : IsRelayoPlatform(channel.Platform)
                            ? $"channel #{id} “{channel.Name}” ({channel.Platform}) is not imported yet (import Channels first)"
                            : $"channel #{id} “{channel.Name}” ({channel.Platform}) is not available in Relayo"));
                return (null, Unsupported($"channel #{id} is not imported yet"));
            }
            // «Тег равен» — у тикета есть тег, «не равен» — нет.
            case "tag":
            {
                var tagOp = op switch
                {
                    "text_equals" or "equals" => "eq",
                    "text_not_equals" or "not_equals" => "neq",
                    _ => null,
                };
                if (op is "text_contains" or "text_not_contains")
                {
                    // «Тег содержит текст»: имя одного из тегов тикета содержит текст (без учёта регистра).
                    var part = c.Value!.Trim();
                    return part.Length > Core.Tags.Tag.NameMaxLength
                        ? (null, Unsupported("the text is longer than a tag name"))
                        : (new RuleCondition("tag_name", op == "text_contains" ? "contains" : "not_contains", part), null);
                }
                if (tagOp is null)
                    return (null, Unsupported("Relayo has no such check for tags"));
                var names = TagList(c.Value);
                if (names.Count != 1)
                    return (null, Unsupported("only one tag can be checked"));
                var (condition, problem) = TagCondition(names[0], tagOp, lookups, notes);
                return condition is null ? (null, Unsupported(problem!)) : (condition, null);
            }
            case "comment":
            {
                var text = c.Value?.Trim() ?? string.Empty;
                if (text.Length == 0)
                    return (null, Unsupported("empty text"));
                var mapped = op switch
                {
                    "text_contains" => "contains",
                    "text_not_contains" => "not_contains",
                    "text_equals" => "eq",
                    "text_not_equals" => "neq",
                    "text_contains_regexp" => "regex",
                    _ => null,
                };
                if (mapped is null)
                    return (null, Unsupported("Relayo has no such text check"));
                if (mapped == "regex")
                {
                    // Usedesk проверяет регулярки PHP (PCRE) без модификатора u: кириллицу там пишут как \x{0430}.
                    // В .NET это \u0430.
                    text = PcreCodePoint().Replace(text, m => "\\u" + m.Groups[1].Value.PadLeft(4, '0'));
                    if (!IsValidRegex(text))
                        return (null, Unsupported("the regular expression is not valid in Relayo"));
                    notes.Add("Regular expressions: check that the Usedesk (PHP) pattern works the same in Relayo");
                }
                return (new RuleCondition("message_text", mapped, text), null);
            }
            case var _ when target.StartsWith(FieldPrefix, StringComparison.Ordinal):
            {
                var (field, problem) = Field(target, lookups);
                if (field is null)
                    return (null, Unsupported(problem!));
                var fieldOp = op switch
                {
                    "ticket_field_equals" or "equals" or "text_equals" => "eq",
                    "ticket_field_is_not_equal" or "ticket_field_not_equals" or "not_equals" or "text_not_equals" => "neq",
                    "text_contains" => "contains",
                    "text_not_contains" => "not_contains",
                    _ => null,
                };
                if (fieldOp is null)
                    return (null, Unsupported("Relayo has no such check for fields"));
                if (fieldOp is "contains" or "not_contains" && field.Type != TicketFieldType.Text)
                    return (null, Unsupported("“contains” works only with text fields"));
                // «Заполнено» / «не заполнено»: у флажка «нет значения» — снят.
                if (fieldOp is "eq" or "neq" && c.Value?.Trim().ToLowerInvariant() is "exists" or "does_not_exist" or "not_exists")
                {
                    var filled = c.Value.Trim().Equals("exists", StringComparison.OrdinalIgnoreCase) == (fieldOp == "eq");
                    var empty = field.Type == TicketFieldType.Checkbox ? "false" : "none";
                    return (new RuleCondition("ticket_field", filled ? "neq" : "eq", empty, field.Id), null);
                }
                var (value, valueProblem) = FieldValue(field, c.Value);
                return value is null ? (null, Unsupported(valueProblem!)) : (new RuleCondition("ticket_field", fieldOp, value, field.Id), null);
            }
            case "ticket_priority":
            {
                var priorityOp = op switch
                {
                    "ticket_priority_equals" or "equals" => "eq",
                    "ticket_priority_not_equals" or "ticket_priority_is_not_equal" or "not_equals" => "neq",
                    _ => null,
                };
                if (priorityOp is null)
                    return (null, Unsupported("Relayo has no “higher / lower priority” check"));
                var priority = Priority(c.Value);
                return priority is null
                    ? (null, Unsupported($"unknown priority “{Short(c.Value)}”"))
                    : (new RuleCondition("priority", priorityOp, priority.ToString()), null);
            }
            // Кто написал последним: в Usedesk автор — в condition (client, trigger…), иногда в value.
            case "last_message_from":
            {
                var who = (op is "equals" or "not_equals" or "" ? c.Value : op)?.Trim().ToLowerInvariant();
                var author = who switch
                {
                    "client" => "client",
                    "trigger" or "bot" or "rule" => "rule",
                    "user" or "agent" or "operator" => "operator",
                    _ => null,
                };
                if (author is null)
                    return (null, Unsupported($"unknown author “{Short(who)}”"));
                notes.Add("“Last message from”: the last message the client sees; internal notes are not counted");
                return (new RuleCondition("last_message_from", op == "not_equals" ? "neq" : "eq", author), null);
            }
            // «Сотрудники в сети / не в сети» (online_in_* / offline_in_*): кто-то из групп и сотрудников в сети / никто.
            // В Relayo статус один — «в чатах» и «в тикетах» не различаются.
            case "agents_online_status" when op is "online_in_chats" or "online_in_tickets" or "offline_in_chats" or "offline_in_tickets":
            {
                var (pool, problem) = Distribution(c.Value, lookups, []);
                if (pool is null)
                    return (null, Unsupported(problem!.Replace("no agents to distribute to", "no agents").Replace("distribution", "agent list")));
                notes.Add("Agents online: Relayo has one status (Online), not separate ones for chats and tickets");
                return (new RuleCondition("agents_online", op.StartsWith("online", StringComparison.Ordinal) ? "eq" : "neq", pool.ToString()), null);
            }
            // «Исполнитель в сети / не в сети» (assignee_online_chat / _ticket, значение online / offline).
            case "assignee_online_status" when op is "assignee_online_chat" or "assignee_online_ticket":
            {
                var state = c.Value?.Trim().ToLowerInvariant();
                if (state is not ("online" or "offline"))
                    return (null, Unsupported($"unknown online status “{Short(c.Value)}”"));
                notes.Add("Assignee online: Relayo has one status (Online), not separate ones for chats and tickets");
                return (new RuleCondition("assignee_online", "eq", state == "online" ? "true" : "false"), null);
            }
            case "sla_policy" when equality is not null:
            {
                var (policy, problem) = SlaPolicy(c.Value, lookups, notes);
                return policy is null ? (null, Unsupported(problem!)) : (new RuleCondition("sla_policy", equality, policy), null);
            }
            // «Есть напоминание»: да / нет — в condition (yes / no), а иногда в value. Сколько осталось до напоминания
            // (reminder_calendar_*, reminder_working_time_*) — нет.
            case "reminder" or "ticket_reminder":
            {
                if (op.StartsWith("reminder_", StringComparison.Ordinal))
                    return (null, Unsupported("Relayo cannot check the time left before a reminder"));
                var answer = op is "yes" or "no" ? op : c.Value?.Trim().ToLowerInvariant();
                return answer switch
                {
                    "yes" or "1" or "true" => (new RuleCondition("has_reminder", "eq", "true"), null),
                    "no" or "0" or "false" => (new RuleCondition("has_reminder", "eq", "false"), null),
                    _ => (null, Unsupported("unknown reminder check")),
                };
            }
            default:
                return (null, Unsupported(ConditionProblem(target)));
        }
    }

    /// <summary>
    /// Условие «канал = N» / «канал ≠ N», где из канала N в Relayo тикетов не будет: он удалён в Usedesk (или его
    /// строки нет вовсе) и не перенесён, либо это канал вида, которого в Relayo нет (api, vk…). Почтовые каналы сюда
    /// не относятся: тикеты из них появятся. Без сведений о каналах Usedesk (<see cref="UsedeskRuleLookups.UsedeskChannels"/>) — null.
    /// </summary>
    internal static (int Id, string? Name, string Why)? NoTicketsChannel(UsedeskTriggerCondition c, UsedeskRuleLookups lookups)
    {
        if (c.Target.Trim() != "channel" || lookups.UsedeskChannels is not { } all || c.Condition?.Trim() is not ("equals" or "not_equals")
            || !TryInt(c.Value, out var id) || lookups.Channels.ContainsKey(id))
            return null;
        if (!all.TryGetValue(id, out var channel))
            return lookups.EmailChannels.Contains(id) ? (id, null, EmailNotYet) : (id, null, "the channel is deleted in Usedesk");
        if (channel.Deleted)
            return (id, channel.Name, "the channel is deleted in Usedesk");
        if (lookups.EmailChannels.Contains(id) || channel.Platform.Trim().Equals("email", StringComparison.OrdinalIgnoreCase))
            return (id, channel.Name, EmailNotYet);
        return IsRelayoPlatform(channel.Platform) ? null : (id, channel.Name, $"Relayo has no {channel.Platform} channels");
    }

    /// <summary>Почта: каналы переносятся, но письма Relayo пока не принимает — тикетов из почты нет.</summary>
    private const string EmailNotYet = "Relayo does not receive email yet (check the rule when email is enabled)";

    /// <summary>Виды каналов Usedesk, которые есть в Relayo (или переносятся): виджет, Telegram, WhatsApp, почта.</summary>
    private static bool IsRelayoPlatform(string platform) =>
        platform.Trim().ToLowerInvariant() is "telegram" or "widget" or "usedesk_chat" or "chat" or "whatsapp" or "pact" or "email";

    private static string ConditionProblem(string target) => target switch
    {
        _ when target.StartsWith("ticket_field", StringComparison.Ordinal) => "custom fields are not in Relayo yet",
        "sla_before_next_fail" or "sla_after_last_fail" => "Relayo has no conditions on the time left to an SLA deadline",
        "attach" => "Relayo cannot check attachments in rules yet",
        "subject" or "client_name" or "client_email" => "Relayo has no such condition yet",
        _ => "Relayo has no such condition",
    };

    private static (RuleAction? Action, string? Problem) Action(UsedeskTriggerAction a, UsedeskRuleLookups lookups, List<string> notes)
    {
        var type = a.Action.Trim();
        // У HTTP-запросов значение — адрес с токенами: в описание правила и в лог его не выводим.
        string Unsupported(string why) => type is "post_query" or "get_query"
            ? $"Action “{type}”: {why}"
            : $"Action “{type} {Short(a.Value)}”: {why}";

        switch (type)
        {
            case "create_comment" or "create_private_comment":
            {
                var text = HtmlToText(CommentText(a.Value, notes));
                if (text.Length == 0)
                    return (null, Unsupported("empty text"));
                if (text.Length > Message.TextMaxLength)
                    return (null, Unsupported($"the text is longer than {Message.TextMaxLength} characters"));
                // Кнопки чата ({{button:Текст;ссылка;blank}}) — меню бота: синтаксис тот же, Relayo понимает его сам.
                if (type == "create_comment" && ChatButton().IsMatch(text))
                    notes.Add("Chat buttons: buttons in the widget, a keyboard in Telegram, a list in WhatsApp");
                // Подстановок Usedesk Relayo не знает: клиент увидел бы их как есть.
                var unknown = Placeholders(text);
                if (unknown.Count > 0)
                    return (null, Unsupported($"replace the Usedesk variables {string.Join(", ", unknown)} with Relayo ones ({{client.name}}, {{operator.alias}}, {{ticket.number}})"));
                if (type == "create_comment")
                    notes.Add("Replies of the rule are sent as “Auto-reply”, at most 3 per ticket an hour");
                return (new RuleAction(type == "create_comment" ? "send_message" : "add_note", text), null);
            }
            case "update_status":
            {
                var (status, problem) = Status(a.Value, notes);
                if (status is null)
                    return (null, Unsupported(problem!));
                return status == TicketStatus.Closed ? (new RuleAction("close_ticket"), null) : (new RuleAction("set_status", status.ToString()), null);
            }
            case "update_assignee":
                return Assign(a.Value, lookups, notes);
            case "assign_free_agent_online" or "assign_next_agent_online":
            {
                var (pool, problem) = Distribution(a.Value, lookups, notes);
                return pool is null
                    ? (null, Unsupported(problem!))
                    : (new RuleAction(type == "assign_free_agent_online" ? "assign_least_busy" : "assign_round_robin", pool.ToString()), null);
            }
            case "post_query" or "get_query":
            {
                var (config, problem) = HttpRequest(type, a.Value, lookups, notes);
                return config is null ? (null, Unsupported(problem!)) : (new RuleAction("http_request", config.ToJson()), null);
            }
            case "update_subject":
            {
                var subject = HtmlToText(a.Value).ReplaceLineEndings(" ");
                if (subject.Length == 0)
                    return (null, Unsupported("empty subject"));
                if (subject.Length > Ticket.SubjectMaxLength)
                    return (null, Unsupported($"the subject is longer than {Ticket.SubjectMaxLength} characters"));
                var unknown = Placeholders(subject);
                if (unknown.Count > 0)
                    return (null, Unsupported($"replace the Usedesk variables {string.Join(", ", unknown)} with Relayo ones ({{client.name}}, {{operator.alias}}, {{ticket.number}})"));
                return (new RuleAction("set_subject", subject), null);
            }
            case var _ when type.StartsWith(FieldPrefix, StringComparison.Ordinal):
            {
                var (field, problem) = Field(type, lookups);
                if (field is null)
                    return (null, Unsupported(problem!));
                var (value, valueProblem) = FieldValue(field, a.Value);
                return value is null ? (null, Unsupported(valueProblem!)) : (new RuleAction("set_ticket_field", value, field.Id), null);
            }
            case "client_vip":
                return (new RuleAction("set_vip", IsNone(a.Value) || a.Value!.Trim() is "false" or "no" ? "false" : "true"), null);
            case "update_priority":
            {
                var priority = Priority(a.Value);
                return priority is null
                    ? (null, Unsupported("unknown priority"))
                    : (new RuleAction("set_priority", priority.ToString()), null);
            }
            case "reminders_add":
            {
                var (value, problem) = Reminder(a.Value, notes);
                return value is null ? (null, Unsupported(problem!)) : (new RuleAction("set_reminder", value), null);
            }
            case "reminders_clear":
                return (new RuleAction("clear_reminder"), null);
            case "user_message":
            {
                var (text, problem) = UserMessage(a.Value, lookups);
                if (text is null)
                    return (null, Unsupported(problem!));
                notes.Add("Notification to the assignee: in the Relayo bell (not sent anywhere else); skipped if the ticket has no assignee");
                return (new RuleAction("notify_assignee", text), null);
            }
            // Компания клиента: на проде значение — id компании (22, 431), в коде Usedesk бывает JSON {type, field, regexp}.
            case "update_company":
            {
                if (IsNone(a.Value))
                    return (new RuleAction("set_company", "none"), null);
                if (!TryInt(a.Value, out var companyId))
                    return (null, Unsupported("only a fixed company is supported, not one found by a client field"));
                return lookups.Companies?.TryGetValue(companyId, out var company) == true
                    ? (new RuleAction("set_company", company.ToString()), null)
                    : (null, Unsupported($"company #{companyId} is not imported yet (import Companies first)"));
            }
            case "update_sla_policy":
            {
                var (policy, problem) = SlaPolicy(SlaPolicyValue(a.Value), lookups, notes);
                return policy is null ? (null, Unsupported(problem!)) : (new RuleAction("set_sla_policy", policy), null);
            }
            default:
                return (null, Unsupported(ActionProblem(type)));
        }
    }

    private static string ActionProblem(string type) => type switch
    {
        _ when type.StartsWith("ticket_field", StringComparison.Ordinal) => "custom fields are not in Relayo yet",
        "assign_free_agent" or "assign_next_agent" => "Relayo distributes only among agents who are online",
        "update_type" => "Relayo has no such action",
        _ => "Relayo has no such action",
    };

    /// <summary>
    /// Значение update_sla_policy: на проде — id политики («8»), в коде Usedesk — JSON {"sla_policy_id": 8, "sla_slot_id": …}.
    /// </summary>
    internal static string? SlaPolicyValue(string? value)
    {
        var v = value?.Trim();
        if (v is null || !v.StartsWith('{'))
            return v;
        try
        {
            using var doc = JsonDocument.Parse(v);
            return doc.RootElement.TryGetProperty("sla_policy_id", out var id) ? id.ToString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Политика SLA Usedesk (sla.id) → id в Relayo; выключенная или удалённая — с оговоркой.</summary>
    internal static (string? Policy, string? Problem) SlaPolicy(string? value, UsedeskRuleLookups lookups, List<string> notes)
    {
        if (!TryInt(value, out var id))
            return (null, $"unknown SLA policy “{Short(value)}”");
        if (lookups.SlaPolicies?.TryGetValue(id, out var policy) != true)
            return (null, $"SLA policy #{id} is not imported yet (import SLA policies first)");
        if (!policy!.Active)
            notes.Add($"SLA policy “{policy.Name}” is disabled or deleted: tickets do not get it");
        return (policy.Id.ToString(), null);
    }

    /// <summary>
    /// Переменные Usedesk ({{ticket_id}}, {{user_name}}, {{ticket_field__N}}…) и ссылки на тикет Usedesk → переменные
    /// Relayo. Чего в Relayo нет — в <paramref name="unknown"/>, в тексте остаётся как есть.
    /// </summary>
    internal static string Variables(string s, UsedeskRuleLookups lookups, List<string> unknown)
    {
        var translated = TicketLink().Replace(s, "{ticket.url}");
        translated = UsedeskVariable().Replace(translated, m =>
        {
            var name = (m.Groups[1].Success ? m.Groups[1] : m.Groups[2]).Value.ToLowerInvariant();
            if (name.StartsWith(FieldPrefix, StringComparison.Ordinal))
                return Field(name, lookups).Field is { } f ? $"{{field:{f.Id}}}" : Unknown(m.Value);
            return name switch
            {
                "ticket_id" => "{ticket.number}",
                "ticket_subject" => "{ticket.subject}",
                "client_id" => "{client.id}",
                "client_name" => "{client.name}",
                "user_name" => "{operator.name}",
                "user_email" => "{operator.email}",
                "user_position" => "{operator.position}",
                _ => Unknown(m.Value),
            };
        });
        unknown.AddRange(Placeholders(translated));
        return translated;

        string Unknown(string v)
        {
            unknown.Add(v);
            return v;
        }
    }

    /// <summary>
    /// Уведомление Usedesk (user_message): {"users":["current_assignee"],"subject":…,"message":"&lt;p&gt;…"} — уведомление
    /// исполнителю в колокольчике Relayo. Тема — первой строкой, если это не просто тема тикета (её колокольчик и так
    /// показывает). Другим получателям (сотрудникам, группам) — нет.
    /// </summary>
    internal static (string? Text, string? Problem) UserMessage(string? json, UsedeskRuleLookups lookups)
    {
        string? subject, message;
        List<string> users;
        try
        {
            using var doc = JsonDocument.Parse(json ?? string.Empty);
            var root = doc.RootElement;
            string? Str(string name) => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            subject = Str("subject");
            message = Str("message");
            users = root.TryGetProperty("users", out var u) && u.ValueKind == JsonValueKind.Array
                ? u.EnumerateArray().Select(x => x.ToString()).ToList()
                : [];
        }
        catch (JsonException)
        {
            return (null, "unknown notification format");
        }
        if (users is not ["current_assignee"])
            return (null, $"Relayo notifies only the assignee, not {string.Join(", ", users.Select(Short))}");

        var text = HtmlToText(message);
        var title = HtmlToText(subject).ReplaceLineEndings(" ").Trim();
        if (title.Length > 0 && !TicketSubjectOnly().IsMatch(title))
            text = text.Length > 0 ? $"{title}\n{text}" : title;
        if (text.Length == 0)
            return (null, "empty notification");
        var unknown = new List<string>();
        text = Variables(text, lookups, unknown);
        if (unknown.Count > 0)
            return (null, $"no match in Relayo for {string.Join(", ", unknown.Distinct())}");
        return text.Length > Core.Notifications.AgentNotification.TextMaxLength
            ? (null, $"the text is longer than {Core.Notifications.AgentNotification.TextMaxLength} characters")
            : (text, null);
    }

    [GeneratedRegex(@"^\{\{\s*ticket_subject\s*\}\}$")]
    private static partial Regex TicketSubjectOnly();

    /// <summary>Статус Usedesk (ticket_statuses.id) → наш; несколько статусов Usedesk сходятся в один — с оговоркой.</summary>
    internal static (TicketStatus? Status, string? Problem) Status(string? value, List<string> notes)
    {
        if (!TryInt(value, out var id))
            return (null, $"unknown status “{Short(value)}”");
        var name = StatusNames.GetValueOrDefault(id, $"#{id}");
        switch (id)
        {
            case 8:
                return (TicketStatus.New, null);
            case 1:
                return (TicketStatus.Opened, null);
            case 6:
                return (TicketStatus.InProgress, null);
            case 5:
                return (TicketStatus.WaitingClient, null);
            case 3:
                return (TicketStatus.Closed, null);
            case 2 or 10:
                notes.Add($"Usedesk status {name} is Closed in Relayo");
                return (TicketStatus.Closed, null);
            default:
                return (null, $"Relayo has no status {name}");
        }
    }

    /// <summary>Сотрудник Usedesk → id в Relayo; «0» и пусто — «никому не назначен», если это допустимо.</summary>
    internal static (string? User, string? Problem) User(string? value, UsedeskRuleLookups lookups, bool allowNone)
    {
        if (IsNone(value))
            return allowNone ? ("none", null) : (null, "“unassigned” is not supported here");
        // «group-120» — назначить группу, а не сотрудника.
        if (value!.Trim().StartsWith("group-", StringComparison.Ordinal))
            return (null, "assigning a ticket to a group is not in Relayo rules yet");
        if (!TryInt(value, out var id))
            return (null, "unknown agent format");
        return lookups.Users.TryGetValue(id, out var user) ? (user.ToString(), null) : (null, $"agent #{id} is not imported yet");
    }

    /// <summary>Действие «назначить сотрудника»: сотрудник — по перенесённым, «0» и пусто — снять назначение.</summary>
    internal static (RuleAction? Action, string? Problem) Assign(string? value, UsedeskRuleLookups lookups, List<string> notes)
    {
        if (IsNone(value))
            return (new RuleAction("unassign"), null);
        // «group-110» — назначить тикет группе (так на проде устроены все правила с этим действием).
        if (value!.Trim().StartsWith("group-", StringComparison.Ordinal))
        {
            var text = value.Trim();
            if (!TryInt(text["group-".Length..], out var groupId))
                return (null, $"Action “update_assignee {Short(value)}”: unknown group format");
            if (!lookups.Groups.TryGetValue(groupId, out var group))
                return (null, $"Action “update_assignee {Short(value)}”: group #{groupId} is not imported yet");
            notes.Add("Assigning to a group: the ticket moves to the group queue, the assigned agent stays");
            return (new RuleAction("set_group", group.ToString()), null);
        }
        var (user, problem) = User(value, lookups, allowNone: false);
        return user is null ? (null, $"Action “update_assignee {Short(value)}”: {problem}") : (new RuleAction("assign", user), null);
    }

    /// <summary>
    /// Интервал событий по времени: «5м», «12ч», «1д», «2h», «1d», «0д 0ч 0м 5с» → минуты. Секунд у наших таймеров нет:
    /// меньше минуты — 1 минута, с оговоркой.
    /// </summary>
    /// <summary>Приоритет Usedesk (low, medium, urgent, extreme) → наш.</summary>
    internal static TicketPriority? Priority(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "low" => TicketPriority.Low,
        "medium" => TicketPriority.Medium,
        "urgent" => TicketPriority.Urgent,
        "extreme" => TicketPriority.Extreme,
        _ => null,
    };

    /// <summary>
    /// Напоминание Usedesk (ActionRemindersAdd): {"value":"delay","offset":"12ч"} — через интервал,
    /// {"value":"time","offset":"09:00"} — в ближайшие 09:00 по часовому поясу компании → значение действия set_reminder
    /// (<see cref="ReminderSchedule"/>). На конкретную дату (date), повторяющиеся (repeat), по дням недели (day_of_week)
    /// и «на следующий день» (next_day) в Relayo нет — правило выключенным; комментарий напоминания не переносится.
    /// </summary>
    internal static (string? Value, string? Problem) Reminder(string? json, List<string> notes)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json ?? string.Empty);
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
                foreach (var p in doc.RootElement.EnumerateObject())
                    props[p.Name] = p.Value.ValueKind switch
                    {
                        System.Text.Json.JsonValueKind.String => p.Value.GetString() ?? string.Empty,
                        System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.False => string.Empty,
                        System.Text.Json.JsonValueKind.Array => p.Value.GetArrayLength() == 0 ? string.Empty : p.Value.GetRawText(),
                        _ => p.Value.GetRawText(),
                    };
        }
        catch (System.Text.Json.JsonException)
        {
        }
        // Пустое, «0» и false — признак не задан.
        bool Set(string name) => props.TryGetValue(name, out var v) && v.Trim() is { Length: > 0 } t && t != "0" && t != "-";
        if (Set("repeat"))
            return (null, "repeating reminders are not in Relayo");
        if (Set("day_of_week"))
            return (null, "reminders on days of the week are not in Relayo");
        if (Set("next_day"))
            return (null, "reminders “on the next day” are not in Relayo");
        if (Set("comment"))
            notes.Add("Reminder comment: Relayo reminders have no comment, it is not imported");
        var offset = props.GetValueOrDefault("offset");
        switch (props.GetValueOrDefault("value"))
        {
            case "delay":
            {
                var (minutes, problem) = Interval(offset, notes, ReminderSchedule.MaxMinutes, "Reminder");
                return minutes is null ? (null, problem) : (ReminderSchedule.After(minutes.Value), null);
            }
            case "time":
            {
                var value = ReminderSchedule.Normalize("at:" + offset?.Trim());
                if (value is null)
                    return (null, $"unknown time “{Short(offset)}”");
                notes.Add($"Reminder at {offset!.Trim()}: the time of the company time zone (Settings → Company)");
                return (value, null);
            }
            case "date":
                return (null, "reminders on a date are not in Relayo");
            default:
                return (null, "unknown reminder format");
        }
    }

    internal static (int? Minutes, string? Problem) Interval(string? value, List<string> notes) =>
        Interval(value, notes, MaxMinutes, "Timer");

    private static (int? Minutes, string? Problem) Interval(string? value, List<string> notes, int maxMinutes, string what)
    {
        var text = value?.Trim().ToLowerInvariant() ?? string.Empty;
        var parts = IntervalPart().Matches(text);
        if (parts.Count == 0 || IntervalPart().Replace(text, string.Empty).Trim().Length > 0)
            return (null, $"unknown interval “{Short(value)}”");
        long seconds = 0;
        foreach (Match m in parts)
        {
            long? unit = m.Groups[2].Value switch
            {
                "с" or "s" or "sec" or "сек" => 1,
                "м" or "m" or "min" or "мин" => 60,
                "ч" or "h" or "hour" or "hours" => 3600,
                "д" or "d" or "day" or "days" => 86400,
                _ => null,
            };
            // Числа больше года всё равно отклоняются ниже: длиннее 7 дней таймеров нет.
            if (unit is null || !long.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var n) || n > 1_000_000)
                return (null, $"unknown interval “{Short(value)}”");
            seconds += n * unit.Value;
        }
        if (seconds <= 0)
            return (null, $"unknown interval “{Short(value)}”");
        if (seconds % 60 != 0)
            notes.Add($"{what} {value!.Trim()}: Relayo counts whole minutes");
        var minutes = (int)Math.Min(int.MaxValue, Math.Max(1, (seconds + 59) / 60));
        return minutes > maxMinutes
            ? (null, $"{what.ToLowerInvariant()}s longer than {maxMinutes / 60 / 24} days are not supported")
            : (minutes, null);
    }

    /// <summary>
    /// Текст ответа правила: бывает HTML, а бывает JSON {"message": "…", …} — тогда текст в message, остальные
    /// непустые настройки ответа не переносятся (пометка).
    /// </summary>
    internal static string? CommentText(string? value, List<string> notes)
    {
        var v = value?.Trim();
        if (v is null || !v.StartsWith('{'))
            return value;
        try
        {
            using var doc = JsonDocument.Parse(v);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.String)
                return value;
            var other = doc.RootElement.EnumerateObject()
                // «nothing» у add_attachments_from — без вложений, как и false у send_copy_emails.
                .Where(p => p.Name != "message" && p.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.False)
                            && !(p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == "nothing")
                            && !(p.Value.ValueKind == JsonValueKind.String && p.Value.GetString()!.Length == 0)
                            && !(p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 0))
                .Select(p => p.Name).ToList();
            if (other.Count > 0)
                notes.Add($"Reply settings of Usedesk are not imported: {string.Join(", ", other)}");
            return message.GetString();
        }
        catch (JsonException)
        {
            return value;
        }
    }

    /// <summary>HTML ответа Usedesk → текст: переносы строк сохраняются, теги и сущности — нет.</summary>
    internal static string HtmlToText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return string.Empty;
        // Ссылка: адрес не должен пропасть вместе с тегом — «текст (адрес)», если текст не сам адрес.
        html = Link().Replace(html, m =>
        {
            var href = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
            var label = WebUtility.HtmlDecode(Tag().Replace(m.Groups[2].Value, string.Empty)).Trim();
            return label.Length == 0 || label == href || href.Length == 0 ? (label.Length > 0 ? label : href) : $"{label} ({href})";
        });
        var text = BlockEnd().Replace(html.Replace("\r\n", "\n"), "\n");
        text = WebUtility.HtmlDecode(Tag().Replace(text, string.Empty)).Replace(' ', ' ');
        var lines = text.Split('\n').Select(l => Spaces().Replace(l, " ").Trim());
        return ManyBreaks().Replace(string.Join("\n", lines), "\n\n").Trim();
    }

    /// <summary>Подстановки в тексте, которых Relayo не знает: {{client_name}}, {client_name}, [client_name], %name%.</summary>
    internal static IReadOnlyList<string> Placeholders(string text) =>
        Placeholder().Matches(text).Select(m => m.Value)
            // Кнопки чата — не переменная: их разметку Relayo понимает (ChatButtons).
            .Where(v => !v.StartsWith("{{button:", StringComparison.OrdinalIgnoreCase))
            .Where(v => !(v.StartsWith('{') && !v.StartsWith("{{") && RuleMatcher.Variables.Contains(v[1..^1])))
            // %D0% — кусок URL-кодирования (кириллица в адресе запроса), а не переменная.
            .Where(v => !(v.Length == 4 && v[0] == '%' && Uri.IsHexDigit(v[1]) && Uri.IsHexDigit(v[2])))
            .Distinct().ToList();

    private const string FieldPrefix = "ticket_field__";

    /// <summary>
    /// Теги, которые нужны правилу в Relayo: из действий, условий и событий. Создаются до сопоставления, чтобы у правила
    /// были их id. Теги доп. полей (<see cref="UsedeskRuleLookups.FieldTags"/>) в условиях становятся условиями на поле — их нет.
    /// </summary>
    public static IReadOnlyList<string> TagNames(UsedeskTrigger t, UsedeskRuleLookups lookups)
    {
        bool FromField(string name) => FieldTag(name, lookups) is not null;
        var names = t.Actions.Where(a => a.Action.Trim() is "add_tags" or "delete_tags").SelectMany(a => TagList(a.Value))
            .Concat(t.Conditions.Where(c => c.Target.Trim() == "tag").Select(c => TagList(c.Value)).Where(n => n.Count == 1)
                .Select(n => n[0]).Where(n => !FromField(n)))
            .Concat(t.Targets.Where(e => e.Target.Trim() == "ticket_changed" && e.Condition?.Trim() == "tags")
                .Select(e => TagList(e.NewValue)).Where(n => n.Count == 1).Select(n => n[0]).Where(n => !FromField(n)));
        return names.Where(n => n.Length <= Core.Tags.Tag.NameMaxLength).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Теги в значении Usedesk: имя, несколько через запятую или JSON-массив имён. Пробелы внутри имени схлопываются,
    /// как у тегов Relayo.
    /// </summary>
    internal static IReadOnlyList<string> TagList(string? value)
    {
        if (IsAny(value))
            return [];
        var v = WebUtility.HtmlDecode(value!.Trim());
        IEnumerable<string> parts;
        if (v.StartsWith('['))
        {
            try
            {
                parts = JsonSerializer.Deserialize<List<JsonElement>>(v)?.Select(e => e.ToString()) ?? [];
            }
            catch (JsonException)
            {
                parts = v.Split(',');
            }
        }
        else
        {
            parts = v.Split(',');
        }
        return parts.Select(p => string.Join(' ', p.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
            .Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Тег, который ставит доп. поле с add_tag (<see cref="UsedeskFieldMapping.FieldTags"/>), или null.</summary>
    internal static UsedeskFieldTag? FieldTag(string name, UsedeskRuleLookups lookups)
    {
        if (lookups.FieldTags is not { } tags)
            return null;
        if (tags.TryGetValue(name, out var tag) && !tag.Text)
            return tag;
        var colon = name.IndexOf(':');
        return colon > 0 && colon < name.Length - 1 && tags.TryGetValue(name[..(colon + 1)], out var text) && text.Text
            ? text with { Value = text.FieldId is null ? null : name[(colon + 1)..].Trim() }
            : null;
    }

    /// <summary>Условие «тег есть / нет». Тег доп. поля — условие «поле = вариант» (в Relayo значения полей не ставят теги).</summary>
    private static (RuleCondition? Condition, string? Problem) TagCondition(string name, string op, UsedeskRuleLookups lookups,
        List<string> notes)
    {
        if (FieldTag(name, lookups) is { } field)
        {
            if (field.FieldId is not { } fieldId || field.Value is not { } value)
                return (null, $"tag “{Short(name)}” is set by the field “{field.FieldName}”: import Ticket fields first");
            notes.Add($"Tag “{name}” is set by the field “{field.FieldName}” in Usedesk: imported as a condition on the field");
            return (new RuleCondition("ticket_field", op, value, fieldId), null);
        }
        if (name.Length > Core.Tags.Tag.NameMaxLength)
            return (null, $"the tag is longer than {Core.Tags.Tag.NameMaxLength} characters");
        return lookups.Tags?.TryGetValue(name, out var id) == true
            ? (new RuleCondition("tag", op, id.ToString()), null)
            : (null, $"tag “{Short(name)}” is not in Relayo");
    }

    /// <summary>add_tags / delete_tags: по действию Relayo на каждый тег.</summary>
    private static (IReadOnlyList<RuleAction> Actions, string? Problem) TagActions(UsedeskTriggerAction a, UsedeskRuleLookups lookups)
    {
        var type = a.Action.Trim();
        string Unsupported(string why) => $"Action “{type} {Short(a.Value)}”: {why}";
        var names = TagList(a.Value);
        if (names.Count == 0)
            return ([], Unsupported("no tags"));
        var actions = new List<RuleAction>();
        foreach (var name in names)
        {
            if (name.Length > Core.Tags.Tag.NameMaxLength)
                return ([], Unsupported($"the tag is longer than {Core.Tags.Tag.NameMaxLength} characters"));
            if (lookups.Tags?.TryGetValue(name, out var id) != true)
                return ([], Unsupported($"tag “{Short(name)}” is not in Relayo"));
            actions.Add(new RuleAction(type == "add_tags" ? "add_tag" : "remove_tag", id.ToString()));
        }
        return (actions, null);
    }

    /// <summary>
    /// HTTP-запрос Usedesk → наш: get_query — адрес целиком, post_query — JSON {"url", "data", "headers"}. Переменные
    /// Usedesk переводятся в наши, ссылка на тикет в Usedesk — в ссылку на Relayo. Запросы в API самого Usedesk
    /// не переносятся: после переключения они перестанут работать.
    /// </summary>
    internal static (HttpRequestConfig? Config, string? Problem) HttpRequest(string type, string? value, UsedeskRuleLookups lookups,
        List<string> notes)
    {
        var text = value?.Trim() ?? string.Empty;
        string url;
        List<string>? headers = null;
        Dictionary<string, string>? body = null;
        if (type == "get_query")
            url = text;
        else
        {
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(text);
                var root = json.RootElement;
                url = root.TryGetProperty("url", out var u) && u.ValueKind == System.Text.Json.JsonValueKind.String ? u.GetString()!.Trim() : string.Empty;
                if (root.TryGetProperty("data", out var data) && data.ValueKind == System.Text.Json.JsonValueKind.Object)
                    body = data.EnumerateObject().ToDictionary(p => p.Name,
                        p => p.Value.ValueKind == System.Text.Json.JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText());
                if (root.TryGetProperty("headers", out var h) && h.ValueKind == System.Text.Json.JsonValueKind.Array)
                    headers = h.EnumerateArray().Where(x => x.ValueKind == System.Text.Json.JsonValueKind.String)
                        .Select(x => x.GetString()!.Trim()).Where(x => x.Length > 0).ToList();
            }
            catch (System.Text.Json.JsonException)
            {
                return (null, "unknown request format");
            }
        }
        // Адрес — только сервер: остальное бывает токеном.
        var host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : "?";
        if (url.Contains("/uapi/", StringComparison.OrdinalIgnoreCase) || body?.ContainsKey("api_token") == true)
            return (null, $"calls the Usedesk API ({host}), which stops working after the move: do it with Relayo actions");

        var unknown = new List<string>();
        string Translate(string s) => Variables(s, lookups, unknown);

        var config = new HttpRequestConfig(Guid.NewGuid(), type == "get_query" ? "GET" : "POST", Translate(url),
            headers?.Select(Translate).ToList(), body?.ToDictionary(p => p.Key, p => Translate(p.Value)));
        if (unknown.Count > 0)
            return (null, $"request to {host}: no match in Relayo for {string.Join(", ", unknown.Distinct())}");
        if (config.Problem() is { } problem)
            return (null, $"request to {host}: {problem}");
        notes.Add("HTTP request: the URL and headers are stored encrypted; check the request in the rule after the import");
        if (config.ToJson().Contains("{client.id}", StringComparison.Ordinal))
            notes.Add("{{client_id}} becomes the Relayo clientId (not the Usedesk client id)");
        if (config.ToJson().Contains("{ticket.url}", StringComparison.Ordinal))
            notes.Add("Ticket links point to Relayo: set ADMIN_BASE_URL");
        return (config, null);
    }

    /// <summary>
    /// Кому распределять: «group-40», «group-25,group-41», «group-138_user-208,…» (сотрудник группы) или JSON
    /// {"value": …, "distribution_queue_enabled": …}. Всё должно быть уже перенесено.
    /// </summary>
    internal static (AgentPool? Pool, string? Problem) Distribution(string? value, UsedeskRuleLookups lookups, List<string> notes)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.StartsWith('{'))
        {
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(text);
                var root = json.RootElement;
                text = root.TryGetProperty("value", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString()! : string.Empty;
                if (root.TryGetProperty("distribution_queue_enabled", out var queue) && queue.ValueKind == System.Text.Json.JsonValueKind.True)
                    notes.Add("Distribution queue: when nobody is online, Relayo leaves the ticket unassigned instead of waiting for an agent");
            }
            catch (System.Text.Json.JsonException)
            {
                return (null, "unknown distribution format");
            }
        }
        var groups = new List<Guid>();
        var users = new List<Guid>();
        foreach (var token in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = AgentToken().Match(token);
            if (!m.Success)
                return (null, $"unknown distribution target “{Short(token)}”");
            var groupId = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (m.Groups[2].Success)
            {
                var userId = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                if (!lookups.Users.TryGetValue(userId, out var user))
                    return (null, $"agent #{userId} is not imported yet");
                users.Add(user);
            }
            else if (lookups.Groups.TryGetValue(groupId, out var group))
                groups.Add(group);
            else
                return (null, $"group #{groupId} is not imported yet");
        }
        if (groups.Count + users.Count == 0)
            return (null, "no agents to distribute to");
        notes.Add("Distribution: only agents who are online; when nobody is online the ticket stays in the queue");
        return (new AgentPool(groups.Distinct().ToList(), users.Distinct().ToList()), null);
    }

    /// <summary>«ticket_field__55» → перенесённое поле 55.</summary>
    internal static (UsedeskFieldLink? Field, string? Problem) Field(string target, UsedeskRuleLookups lookups)
    {
        if (!target.StartsWith(FieldPrefix, StringComparison.Ordinal) || !TryInt(target[FieldPrefix.Length..], out var id))
            return (null, "unknown field format");
        return lookups.Fields is { } fields && fields.TryGetValue(id, out var field)
            ? (field, null)
            : (null, $"ticket field #{id} is not imported yet (import Ticket fields first)");
    }

    /// <summary>
    /// Значение поля Usedesk → значение правила Relayo: у списка — id варианта (0 и пусто — «нет значения»),
    /// у флажка — true / false, у текста — сам текст.
    /// </summary>
    internal static (string? Value, string? Problem) FieldValue(UsedeskFieldLink field, string? value)
    {
        var v = value?.Trim() ?? string.Empty;
        switch (field.Type)
        {
            case TicketFieldType.Checkbox:
                if (v.ToLowerInvariant() is "1" or "true" or "yes" or "on")
                    return ("true", null);
                return IsNone(value) || v.ToLowerInvariant() is "false" or "no" or "off"
                    ? ("false", null)
                    : (null, $"unknown checkbox value “{Short(value)}”");
            case TicketFieldType.Text:
                if (IsAny(value))
                    return ("none", null);
                return v.Length > TicketFieldValue.TextMaxLength
                    ? (null, $"the text is longer than {TicketFieldValue.TextMaxLength} characters")
                    : (v, null);
            default:
                if (IsNone(value))
                    return ("none", null);
                if (!TryInt(v, out var id))
                    return (null, $"unknown option “{Short(value)}”");
                return field.Options.TryGetValue(id, out var option)
                    ? (option.ToString(), null)
                    : (null, $"option #{id} is not in Relayo (deleted in Usedesk or not imported)");
        }
    }

    private static bool IsOr(string boolean) => boolean.Trim().Equals("or", StringComparison.OrdinalIgnoreCase);

    /// <summary>«Было что угодно» / «стало что угодно».</summary>
    private static bool IsAny(string? value) => string.IsNullOrWhiteSpace(value) || value.Trim() is "__no_value__" or "-";

    private static bool IsNone(string? value) => IsAny(value) || value!.Trim() is "0" or "null";

    private static bool TryInt(string? value, out int id) =>
        int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    [GeneratedRegex(@"\\x\{([0-9A-Fa-f]{1,4})\}")]
    private static partial Regex PcreCodePoint();

    private static bool IsValidRegex(string pattern)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.None, TimeSpan.FromMilliseconds(100));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string Describe(UsedeskTriggerTarget e) =>
        string.Join(" ", new[] { e.Target, e.Condition, IsAny(e.Value) ? null : Short(e.Value), IsAny(e.NewValue) ? null : "→ " + Short(e.NewValue) }
            .Where(x => !string.IsNullOrWhiteSpace(x)));

    private static string Short(string? value)
    {
        var v = UsedeskMapping.StripHtml(value);
        return v.Length <= 60 ? v : v[..57] + "…";
    }

    /// <summary>Переменная Usedesk: {{ticket_id}} и (в двух правилах на проде) {ticket_id}.</summary>
    [GeneratedRegex(@"\{\{\s*([a-z_]+\d*)\s*\}\}|\{([a-z]+_[a-z_]+\d*)\}", RegexOptions.IgnoreCase)]
    private static partial Regex UsedeskVariable();

    /// <summary>Ссылка на тикет в Usedesk: …/tickets/{{ticket_id}}.</summary>
    [GeneratedRegex(@"https?://[^\s""'<>]+?/tickets?/(?:\{\{\s*ticket_id\s*\}\}|\{ticket_id\})", RegexOptions.IgnoreCase)]
    private static partial Regex TicketLink();

    [GeneratedRegex(@"^group-(\d+)(?:_user-(\d+))?$")]
    private static partial Regex AgentToken();

    [GeneratedRegex(@"(\d+)\s*([a-zа-я]+)")]
    private static partial Regex IntervalPart();

    [GeneratedRegex(@"<br\s*/?>|</p>|</div>|</li>|</h\d>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"<a\b[^>]*?href\s*=\s*[""']([^""']*)[""'][^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Link();

    /// <summary>Кнопка чата Usedesk: {{button:Текст;ссылка;blank}}.</summary>
    [GeneratedRegex(@"\{\{button:[^}]*\}\}", RegexOptions.IgnoreCase)]
    private static partial Regex ChatButton();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyBreaks();

    [GeneratedRegex(@"\{\{[^{}\n]{1,60}\}\}|\{[A-Za-z_][\w.]{0,59}\}|\[[A-Za-z_][\w.]{0,59}\]|%[A-Za-z_]\w{0,59}%")]
    private static partial Regex Placeholder();
}
