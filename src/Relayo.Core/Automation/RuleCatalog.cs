namespace Relayo.Core.Automation;

/// <summary>Какое значение ждёт условие или действие. По нему админка выбирает поле ввода.</summary>
public enum RuleValueKind
{
    None,
    Text,
    ChannelType,
    Channel,
    Site,
    Status,
    User,
    Boolean,
    Group,
    /// <summary>Значение доп. поля: вид зависит от поля (вариант списка, флажок, текст).</summary>
    TicketField,
    /// <summary>Группы и сотрудники, между которыми распределять тикеты (<see cref="AgentPool"/>).</summary>
    Agents,
    /// <summary>HTTP-запрос (<see cref="HttpRequestConfig"/>): хранится зашифрованным.</summary>
    Http,
    /// <summary>Приоритет тикета (<see cref="Conversations.TicketPriority"/>).</summary>
    Priority,
    /// <summary>Когда напомнить (<see cref="Conversations.ReminderSchedule"/>): «after:минуты» или «at:ЧЧ:ММ».</summary>
    Reminder,
    /// <summary>Тег (<see cref="Tags.Tag"/>): id.</summary>
    Tag,
    /// <summary>Кто написал последнее сообщение: <see cref="RuleCatalog.MessageAuthors"/>.</summary>
    MessageAuthor,
    /// <summary>Политика SLA (<see cref="Sla.SlaPolicy"/>): id.</summary>
    SlaPolicy,
    /// <summary>Компания клиента (<see cref="Clients.ClientCompany"/>): id или «none» — без компании.</summary>
    Company,
}

public sealed record RuleTriggerType(string Type, bool HasMinutes);

public sealed record RuleConditionField(string Field, IReadOnlyList<string> Operators, RuleValueKind Value);

public sealed record RuleActionType(string Type, RuleValueKind Value);

/// <summary>
/// Справочник событий, условий и действий. Сервер принимает только то, что здесь есть;
/// подписи для людей живут в файлах локализации админки.
/// </summary>
public static class RuleCatalog
{
    /// <summary>Изменилось доп. поле (сотрудник поменял значение): у события можно указать поле.</summary>
    public const string FieldChanged = "ticket_field_changed";

    /// <summary>Сотрудник поменял приоритет.</summary>
    public const string PriorityChanged = "priority_changed";

    /// <summary>Пришло время напоминания: тикет вернулся в работу.</summary>
    public const string ReminderFired = "reminder_fired";

    /// <summary>Сотрудник или правило добавили или убрали теги тикета.</summary>
    public const string TagsChanged = "tags_changed";

    /// <summary>Сотрудник добавил внутреннюю заметку (comment_from_agent в Usedesk). Заметки правил — не событие.</summary>
    public const string NoteAdded = "note_added";

    /// <summary>Таймер: тикет не менялся N минут (last_updated_at в Usedesk) — ни сообщений, ни заметок, ни изменений.</summary>
    public const string NoTicketUpdate = "no_ticket_update";

    /// <summary>Таймер: с создания тикета прошло N минут (published_at в Usedesk).</summary>
    public const string TicketAge = "ticket_age";

    /// <summary>Таймер: до срока SLA (любой метрики) осталось N минут (sla_before_next_fail в Usedesk).</summary>
    public const string SlaDueSoon = "sla_due_soon";

    /// <summary>Таймер: срок SLA нарушен N минут назад (sla_after_last_fail в Usedesk).</summary>
    public const string SlaBreached = "sla_breached";

    /// <summary>Автор последнего сообщения, видного клиенту: клиент, сотрудник или правило (автоответ).</summary>
    public static readonly IReadOnlyList<string> MessageAuthors = ["client", "operator", "rule"];

    public static readonly IReadOnlyList<RuleTriggerType> Triggers =
    [
        new("client_message", false),
        new("ticket_created", false),
        new("status_changed", false),
        new("operator_replied", false),
        new("ticket_assigned", false),
        new("ticket_closed", false),
        new("out_of_hours_message", false),
        new("returning_client", false),
        new(FieldChanged, false),
        new(PriorityChanged, false),
        new(ReminderFired, false),
        new(TagsChanged, false),
        new(NoteAdded, false),
        // Таймеры: «оператор не ответил за N минут» (п. 2.1 ТЗ, отложенные сообщения Wolverine).
        new("no_operator_reply", true),
        new("no_client_reply", true),
        new(NoTicketUpdate, true),
        new(TicketAge, true),
        new(SlaDueSoon, true),
        new(SlaBreached, true),
    ];

    private static readonly string[] Equality = ["eq", "neq"];

    public static readonly IReadOnlyList<RuleConditionField> Conditions =
    [
        new("channel_type", Equality, RuleValueKind.ChannelType),
        new("channel", Equality, RuleValueKind.Channel),
        new("site", Equality, RuleValueKind.Site),
        new("status", Equality, RuleValueKind.Status),
        new("assignee", Equality, RuleValueKind.User),
        new("group", Equality, RuleValueKind.Group),
        new("priority", Equality, RuleValueKind.Priority),
        new("has_reminder", ["eq"], RuleValueKind.Boolean),
        // Статус «в сети» (как у распределения): исполнитель тикета; кто-то из групп и сотрудников (eq) или никто (neq).
        new("assignee_online", ["eq"], RuleValueKind.Boolean),
        new("agents_online", Equality, RuleValueKind.Agents),
        // «eq» — тег у тикета есть, «neq» — нет.
        new("tag", Equality, RuleValueKind.Tag),
        // Имя одного из тегов тикета содержит текст / ни одно не содержит.
        new("tag_name", ["contains", "not_contains"], RuleValueKind.Text),
        new("last_message_from", Equality, RuleValueKind.MessageAuthor),
        // Политика SLA тикета (поставленная правилом или по умолчанию).
        new("sla_policy", Equality, RuleValueKind.SlaPolicy),
        new("client_verified", ["eq"], RuleValueKind.Boolean),
        new("message_text", ["contains", "not_contains", "eq", "neq", "regex"], RuleValueKind.Text),
        new("client_locale", Equality, RuleValueKind.Text),
        // Доп. поле: какое — RuleCondition.FieldId; «содержит» — только у текстовых.
        new("ticket_field", ["eq", "neq", "contains", "not_contains"], RuleValueKind.TicketField),
    ];

    public static readonly IReadOnlyList<RuleActionType> Actions =
    [
        new("send_message", RuleValueKind.Text),
        new("set_status", RuleValueKind.Status),
        new("assign", RuleValueKind.User),
        new("unassign", RuleValueKind.None),
        new("close_ticket", RuleValueKind.None),
        // Внутренняя заметка в тикете: видят только сотрудники.
        new("add_note", RuleValueKind.Text),
        // Уведомление исполнителю в админке (колокольчик), user_message в Usedesk. Нет исполнителя — не отправляется.
        new("notify_assignee", RuleValueKind.Text),
        // Компания клиента тикета (update_company в Usedesk); «none» — убрать из компании.
        new("set_company", RuleValueKind.Company),
        new("set_vip", RuleValueKind.Boolean),
        // Распределение среди тех, кто в сети: наименее загруженному (меньше открытых тикетов) или следующему по кругу.
        new("assign_least_busy", RuleValueKind.Agents),
        new("assign_round_robin", RuleValueKind.Agents),
        // Перевести тикет в очередь группы; «none» — убрать группу. Исполнитель не меняется.
        new("set_group", RuleValueKind.Group),
        // Тема тикета с переменными, как у автоответа.
        new("set_subject", RuleValueKind.Text),
        // HTTP-запрос во внешнюю систему: уходит через очередь после срабатывания правила.
        new("http_request", RuleValueKind.Http),
        // Установить доп. поле (RuleAction.FieldId); «none» — стереть значение.
        new("set_ticket_field", RuleValueKind.TicketField),
        new("set_priority", RuleValueKind.Priority),
        // Напоминание: заменяет прежнее; когда время придёт, тикет вернётся в работу (событие reminder_fired).
        new("set_reminder", RuleValueKind.Reminder),
        new("clear_reminder", RuleValueKind.None),
        new("add_tag", RuleValueKind.Tag),
        new("remove_tag", RuleValueKind.Tag),
        // Политика SLA тикета (update_sla_policy в Usedesk): сроки считаются заново от этого момента.
        new("set_sla_policy", RuleValueKind.SlaPolicy),
    ];
}
