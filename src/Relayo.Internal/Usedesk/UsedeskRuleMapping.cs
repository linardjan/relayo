using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Relayo.Core.Automation;
using Relayo.Core.Conversations;

namespace Relayo.Internal.Usedesk;

/// <summary>
/// Что уже перенесено в Relayo: на это ссылаются условия и действия правил.
/// <paramref name="Channels"/> — company_email_channels.id → ключ канала правил (widget:…, telegram:…, whatsapp:…);
/// <paramref name="EmailChannels"/> — перенесённые почтовые каналы: условий по ним в правилах пока нет.
/// </summary>
public sealed record UsedeskRuleLookups(
    IReadOnlyDictionary<int, Guid> Users,
    IReadOnlyDictionary<int, Guid> Groups,
    IReadOnlyDictionary<int, string> Channels,
    IReadOnlySet<int> EmailChannels)
{
    public static readonly UsedeskRuleLookups Empty = new(new Dictionary<int, Guid>(), new Dictionary<int, Guid>(),
        new Dictionary<int, string>(), new HashSet<int>());
}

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

        // События. Условие, которое следует из события («статус стал X»), добавляется к «всем условиям» — только когда
        // событие у правила одно: иначе оно сузило бы и остальные события.
        var whenAll = new List<RuleTrigger>();
        var whenAny = new List<RuleTrigger>();
        var derived = new List<RuleCondition>();
        foreach (var target in t.Targets)
        {
            var (trigger, condition, problem) = Event(target, lookups, notes);
            if (problem is not null)
            {
                missing.Add(problem);
                continue;
            }
            (IsOr(target.Boolean) ? whenAny : whenAll).Add(trigger!);
            if (condition is null)
                continue;
            if (t.Targets.Count == 1)
                derived.Add(condition);
            else
                missing.Add($"Event “{Describe(target)}”: the value it changes to can be checked only when it is the only event");
        }

        var whatAll = new List<RuleCondition>(derived);
        var whatAny = new List<RuleCondition>();
        foreach (var c in t.Conditions)
        {
            var (condition, problem) = Condition(c, lookups, notes);
            if (condition is null)
                missing.Add(problem!);
            else
                (IsOr(c.Boolean) ? whatAny : whatAll).Add(condition);
        }

        var actions = new List<RuleAction>();
        foreach (var a in t.Actions.OrderBy(a => a.Id))
        {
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
        if (missing.Count > 0 && t.Enabled)
            notes.Insert(0, "Imported disabled: some parts have no match in Relayo");
        else if (!t.Enabled)
            notes.Insert(0, "Disabled in Usedesk: imported disabled");

        var input = new RuleInput(
            name,
            Description(t.Description, missing),
            IsEnabled: t.Enabled && missing.Count == 0,
            IsManual: t.Manual,
            UseWordForms: t.UseWordForms,
            IgnoreHtml: t.IgnoreHtml,
            // В Usedesk нет ни признака, ни действия «остановить обработку».
            StopProcessing: false,
            new RuleDefinition(whenAll, whenAny, whatAll, whatAny, actions));
        return new RuleMapping(input, missing, notes.Distinct().ToList());
    }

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

            default:
                return (null, null, Unsupported(EventProblem(e.Target.Trim(), condition)));
        }
    }

    private static string EventProblem(string target, string condition) => target switch
    {
        "ticket_changed" => condition.StartsWith("ticket_field", StringComparison.Ordinal) ? "custom fields are not in Relayo yet"
            : condition == "tags" ? "tags are not in Relayo yet"
            : condition == "priority" ? "ticket priority is not in Relayo"
            : "Relayo has no such event",
        "comment_from_agent" => "Relayo has no event for internal notes yet",
        "message_from_bot" => "Relayo has no event for bot messages",
        "trigger" => "Relayo rules do not start other rules",
        "always" => "Relayo has no “any change” event",
        "published_at" or "last_updated_at" => "Relayo has no timer from ticket creation or last change yet",
        "last_client_commented_at" or "last_user_commented_at" => "only “more than N” timers are supported",
        "message_from_client" or "message_from_agent" => "time conditions of events are not in Relayo yet",
        _ when target.StartsWith("sla", StringComparison.Ordinal) => "SLA is not in Relayo",
        _ when target.Contains("reminder", StringComparison.Ordinal) => "reminders are not in Relayo",
        _ => "Relayo has no such event",
    };

    private static (RuleCondition? Condition, string? Problem) Condition(UsedeskTriggerCondition c, UsedeskRuleLookups lookups,
        List<string> notes)
    {
        var target = c.Target.Trim();
        var op = c.Condition?.Trim() ?? string.Empty;
        string Unsupported(string why) => $"Condition “{target} {op} {Short(c.Value)}”: {why}";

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
                return (null, Unsupported(lookups.EmailChannels.Contains(id)
                    ? "rule conditions on email channels are not in Relayo yet"
                    : $"channel #{id} is not imported yet"));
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
                    if (!IsValidRegex(text))
                        return (null, Unsupported("the regular expression is not valid in Relayo"));
                    notes.Add("Regular expressions: check that the MySQL pattern works the same in Relayo");
                }
                return (new RuleCondition("message_text", mapped, text), null);
            }
            default:
                return (null, Unsupported(ConditionProblem(target)));
        }
    }

    private static string ConditionProblem(string target) => target switch
    {
        _ when target.StartsWith("ticket_field", StringComparison.Ordinal) => "custom fields are not in Relayo yet",
        "tag" => "tags are not in Relayo yet",
        "ticket_priority" => "ticket priority is not in Relayo",
        "sla_policy" => "SLA is not in Relayo",
        "reminder" => "reminders are not in Relayo",
        "assignee_online_status" or "agents_online_status" => "agent online status is not in Relayo yet",
        "last_message_from" => "Relayo cannot check who wrote the last message yet",
        "attach" => "Relayo cannot check attachments in rules yet",
        "subject" or "client_name" or "client_email" => "Relayo has no such condition yet",
        _ => "Relayo has no such condition",
    };

    private static (RuleAction? Action, string? Problem) Action(UsedeskTriggerAction a, UsedeskRuleLookups lookups, List<string> notes)
    {
        var type = a.Action.Trim();
        string Unsupported(string why) => $"Action “{type} {Short(a.Value)}”: {why}";

        switch (type)
        {
            case "create_comment" or "create_private_comment":
            {
                var text = HtmlToText(a.Value);
                if (text.Length == 0)
                    return (null, Unsupported("empty text"));
                if (text.Length > Message.TextMaxLength)
                    return (null, Unsupported($"the text is longer than {Message.TextMaxLength} characters"));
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
                return Assign(a.Value, lookups);
            case "client_vip":
                return (new RuleAction("set_vip", IsNone(a.Value) || a.Value!.Trim() is "false" or "no" ? "false" : "true"), null);
            default:
                return (null, Unsupported(ActionProblem(type)));
        }
    }

    private static string ActionProblem(string type) => type switch
    {
        _ when type.StartsWith("ticket_field", StringComparison.Ordinal) => "custom fields are not in Relayo yet",
        "add_tags" or "delete_tags" => "tags are not in Relayo yet",
        "assign_free_agent" or "assign_free_agent_online" or "assign_next_agent_online" => "automatic distribution to agents is not in Relayo yet",
        "user_message" => "notifications to agents are not in Relayo yet",
        "get_query" or "post_query" => "HTTP requests from rules are not in Relayo yet",
        "update_priority" => "ticket priority is not in Relayo",
        "update_sla_policy" => "SLA is not in Relayo",
        "reminders_add" or "reminders_clear" => "reminders are not in Relayo",
        "update_subject" or "update_type" or "update_company" => "Relayo has no such action",
        _ => "Relayo has no such action",
    };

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
                notes.Add("Usedesk status Opened is New in Relayo");
                return (TicketStatus.New, null);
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
        if (!TryInt(value, out var id))
            return (null, "unknown agent format");
        return lookups.Users.TryGetValue(id, out var user) ? (user.ToString(), null) : (null, $"agent #{id} is not imported yet");
    }

    /// <summary>Действие «назначить сотрудника»: сотрудник — по перенесённым, «0» и пусто — снять назначение.</summary>
    internal static (RuleAction? Action, string? Problem) Assign(string? value, UsedeskRuleLookups lookups)
    {
        if (IsNone(value))
            return (new RuleAction("unassign"), null);
        var (user, problem) = User(value, lookups, allowNone: false);
        return user is null ? (null, $"Action “update_assignee {Short(value)}”: {problem}") : (new RuleAction("assign", user), null);
    }

    /// <summary>
    /// Интервал событий по времени: «5м», «12ч», «1д», «2h», «1d», «0д 0ч 0м 5с» → минуты. Секунд у наших таймеров нет:
    /// меньше минуты — 1 минута, с оговоркой.
    /// </summary>
    internal static (int? Minutes, string? Problem) Interval(string? value, List<string> notes)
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
            notes.Add($"Timer {value!.Trim()}: Relayo timers count whole minutes");
        var minutes = (int)Math.Min(int.MaxValue, Math.Max(1, (seconds + 59) / 60));
        return minutes > MaxMinutes ? (null, "timers longer than 7 days are not supported") : (minutes, null);
    }

    /// <summary>HTML ответа Usedesk → текст: переносы строк сохраняются, теги и сущности — нет.</summary>
    internal static string HtmlToText(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return string.Empty;
        var text = BlockEnd().Replace(html.Replace("\r\n", "\n"), "\n");
        text = WebUtility.HtmlDecode(Tag().Replace(text, string.Empty)).Replace(' ', ' ');
        var lines = text.Split('\n').Select(l => Spaces().Replace(l, " ").Trim());
        return ManyBreaks().Replace(string.Join("\n", lines), "\n\n").Trim();
    }

    /// <summary>Подстановки в тексте, которых Relayo не знает: {{client_name}}, {client_name}, [client_name], %name%.</summary>
    internal static IReadOnlyList<string> Placeholders(string text) =>
        Placeholder().Matches(text).Select(m => m.Value)
            .Where(v => v is not ("{client.name}" or "{operator.alias}" or "{ticket.number}"))
            .Distinct().ToList();

    private static bool IsOr(string boolean) => boolean.Trim().Equals("or", StringComparison.OrdinalIgnoreCase);

    /// <summary>«Было что угодно» / «стало что угодно».</summary>
    private static bool IsAny(string? value) => string.IsNullOrWhiteSpace(value) || value.Trim() is "__no_value__" or "-";

    private static bool IsNone(string? value) => IsAny(value) || value!.Trim() is "0" or "null";

    private static bool TryInt(string? value, out int id) =>
        int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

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

    [GeneratedRegex(@"(\d+)\s*([a-zа-я]+)")]
    private static partial Regex IntervalPart();

    [GeneratedRegex(@"<br\s*/?>|</p>|</div>|</li>|</h\d>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"[ \t]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyBreaks();

    [GeneratedRegex(@"\{\{[^{}\n]{1,60}\}\}|\{[A-Za-z_][\w.]{0,59}\}|\[[A-Za-z_][\w.]{0,59}\]|%[A-Za-z_]\w{0,59}%")]
    private static partial Regex Placeholder();
}
