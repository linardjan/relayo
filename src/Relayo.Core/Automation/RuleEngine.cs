using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Relayo.Core.Clients;
using Relayo.Core.Conversations;
using Relayo.Core.Data;
using Relayo.Core.Fields;

namespace Relayo.Core.Automation;

/// <summary>
/// Событие для правил. Kind: client_message, operator_replied, ticket_assigned, ticket_closed, status_changed,
/// ticket_field_changed (<paramref name="FieldId"/> — какое поле).
/// </summary>
public sealed record RuleEventInput(Guid TicketId, string Kind, Guid? MessageId = null, bool TicketCreated = false,
    Guid? FieldId = null);

/// <summary>
/// Сообщение правила: его нужно показать операторам, а автоответ — ещё и доставить в виджет и, если нужно, в мессенджер.
/// У внутренней заметки <paramref name="Widget"/> и <paramref name="Recipients"/> пустые: клиент её не видит.
/// </summary>
public sealed record AutomatedMessage(
    MessageView? Widget,
    OperatorMessageView Operator,
    WidgetRecipients? Recipients,
    TelegramDelivery? Telegram,
    WhatsAppDelivery? WhatsApp = null);

/// <summary>Таймер «не ответил N минут»: проверить правило через Minutes после сообщения MessageId.</summary>
public sealed record RuleTimer(Guid RuleId, string Type, int Minutes, Guid MessageId);

/// <summary>HTTP-запрос правила к отправке: подставленный и зашифрованный (в адресе и заголовках бывают токены).</summary>
public sealed record RuleHttpRequest(string RuleName, long TicketNumber, string ProtectedRequest);

/// <summary>Адрес админки для {ticket.url}: ссылка на страницу запроса. Не задан — переменная пустая.</summary>
public sealed record AdminLinks(string? BaseUrl)
{
    public string TicketUrl(Guid ticketId) => BaseUrl is { Length: > 0 } b ? $"{b.TrimEnd('/')}/requests/{ticketId}" : string.Empty;
}

/// <param name="ReminderAt">Правило поставило напоминание: в это время его нужно проверить (отложенное сообщение).</param>
public sealed record RuleRunResult(Guid TicketId, bool TicketChanged, IReadOnlyList<AutomatedMessage> Messages,
    IReadOnlyList<RuleTimer> Timers, IReadOnlyList<RuleHttpRequest>? Requests = null, DateTimeOffset? ReminderAt = null)
{
    public static RuleRunResult Nothing(Guid ticketId) => new(ticketId, false, [], []);
}

/// <summary>
/// Движок правил (п. 3.6 ТЗ): на событие проверяет включённые правила по порядку, выполняет действия
/// подходящих и пишет журнал. Изменения, которые сделали действия правил (статус, закрытие, назначение, приоритет,
/// доп. поле, теги), — тоже события: после прохода по ним проверяются остальные правила (цепочка, как в Usedesk).
/// Зациклиться цепочка не может: за один запуск каждое правило срабатывает не больше одного раза. Правила
/// с <see cref="Rule.IgnoreRuleChanges"/> на изменения других правил не запускаются.
/// Автоответов подряд, без сообщения клиента между ними, не больше <see cref="MaxAutoRepliesInARow"/>: меню бота
/// (каждое нажатие — сообщение клиента) работает сколько угодно долго, а правила без участия клиента
/// (таймеры, цепочки) не засыпают его сообщениями.
/// </summary>
public sealed class RuleEngine(
    RelayoDbContext db,
    WidgetConversationService widgets,
    TicketService tickets,
    RuleContextLoader contexts,
    TicketFieldService fields,
    Security.SecretProtector protector,
    AdminLinks links,
    Company.CompanySettingsService company,
    Tags.TagService tags,
    TimeProvider time,
    ILogger<RuleEngine> logger)
{
    public const int MaxAutoRepliesInARow = 3;
    public const string NoOperatorReply = "no_operator_reply";
    public const string NoClientReply = "no_client_reply";

    /// <summary>Сколько изменений от правил разбирается за один запуск: страховка, правила и так не повторяются.</summary>
    public const int MaxChainedChanges = 50;

    public async Task<RuleRunResult> RunAsync(RuleEventInput evt, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var ticket = await LockTicketAsync(evt.TicketId, ct);
        if (ticket is null)
            return RuleRunResult.Nothing(evt.TicketId);

        // Одно событие может означать несколько: первое сообщение клиента — это ещё и новый тикет.
        var events = new List<string> { evt.Kind };
        if (evt.Kind == "client_message" && evt.TicketCreated)
        {
            events.Add("ticket_created");
            if (await db.Tickets.AnyAsync(t => t.ClientId == ticket.ClientId && t.Id != ticket.Id && t.MergedIntoId == null, ct))
                events.Add("returning_client");
        }

        var rules = await ActiveRulesAsync(ct);
        var timers = TimersFor(rules, evt);

        var context = await contexts.LoadAsync(ticket, evt.MessageId, ct);
        var run = new Run(ticket, context);
        var stopped = false;
        foreach (var rule in rules)
        {
            var trigger = events.FirstOrDefault(e => Triggered(rule, e, evt.FieldId));
            if (trigger is null || !RuleMatcher.Matches(rule, context.Conditions))
                continue;
            await ApplyAsync(rule, trigger, run, ct);
            if (rule.StopProcessing)
            {
                stopped = true;
                break;
            }
        }
        if (!stopped)
            await RunChainAsync(rules, run, evt.MessageId, ct);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new RuleRunResult(ticket.Id, run.TicketChanged, run.Messages, timers, run.Requests, run.ReminderAt);
    }

    /// <summary>
    /// Таймер сработал. Правило применяется, только если ответа так и не было и этот таймер — первый
    /// для текущего ожидания (клиент мог написать несколько сообщений подряд).
    /// </summary>
    public async Task<RuleRunResult> RunTimerAsync(RuleTimer timer, Guid ticketId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var ticket = await LockTicketAsync(ticketId, ct);
        var rule = await db.Rules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == timer.RuleId, ct);
        if (ticket is null || !ticket.IsOpen || rule is not { IsEnabled: true, IsManual: false }
            || !rule.Definition.WhenAll.Concat(rule.Definition.WhenAny).Any(t => t.Type == timer.Type && t.Minutes == timer.Minutes))
            return RuleRunResult.Nothing(ticketId);

        var chatIds = ticket.Chats.Select(c => c.Id).ToList();
        // Внутренние заметки клиенту не видны: ответом они не считаются.
        var messages = db.Messages.AsNoTracking()
            .Where(m => chatIds.Contains(m.ChatId) && m.Visibility == MessageVisibility.Public);
        var lastOperatorAt = await messages.Where(m => m.Author == MessageAuthor.Operator && m.OperatorId != null)
            .MaxAsync(m => (DateTimeOffset?)m.CreatedAt, ct);

        bool due;
        if (timer.Type == NoOperatorReply)
        {
            // Первое сообщение клиента после последнего ответа оператора — то, от которого отсчитан таймер.
            var firstUnanswered = await messages
                .Where(m => m.Author == MessageAuthor.Client && (lastOperatorAt == null || m.CreatedAt > lastOperatorAt))
                .OrderBy(m => m.CreatedAt).Select(m => (Guid?)m.Id).FirstOrDefaultAsync(ct);
            due = firstUnanswered == timer.MessageId;
        }
        else
        {
            var lastOperator = await messages.Where(m => m.Author == MessageAuthor.Operator && m.OperatorId != null)
                .OrderByDescending(m => m.CreatedAt).Select(m => new { m.Id, m.CreatedAt }).FirstOrDefaultAsync(ct);
            due = lastOperator?.Id == timer.MessageId
                  && !await messages.AnyAsync(m => m.Author == MessageAuthor.Client && m.CreatedAt > lastOperator.CreatedAt, ct);
        }
        if (!due)
            return RuleRunResult.Nothing(ticketId);

        var context = await contexts.LoadAsync(ticket, null, ct);
        var run = new Run(ticket, context);
        if (RuleMatcher.Matches(rule, context.Conditions))
        {
            await ApplyAsync(rule, $"{timer.Type} {timer.Minutes} min", run, ct);
            if (!rule.StopProcessing)
                await RunChainAsync(await ActiveRulesAsync(ct), run, null, ct);
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new RuleRunResult(ticket.Id, run.TicketChanged, run.Messages, [], run.Requests, run.ReminderAt);
    }

    /// <summary>
    /// Срабатывает ли правило на событие. У «изменилось доп. поле» может быть указано поле: тогда только на него.
    /// </summary>
    private static bool Triggered(Rule rule, string kind, Guid? fieldId) =>
        rule.Definition.WhenAll.Concat(rule.Definition.WhenAny).Any(t => t.Type == kind
            && (kind != RuleCatalog.FieldChanged || t.FieldId is null || t.FieldId == fieldId));

    /// <summary>
    /// Цепочка: изменения, которые сделали действия правил, по очереди проверяются как события. Подходят правила, которые
    /// в этом запуске ещё не срабатывали и не помечены «не запускать от изменений других правил». Условия проверяются
    /// по тикету после изменений; текст сообщения — по-прежнему сообщения исходного события.
    /// </summary>
    private async Task RunChainAsync(IReadOnlyList<Rule> rules, Run run, Guid? messageId, CancellationToken ct)
    {
        for (var handled = 0; run.Changes.Count > 0; handled++)
        {
            var change = run.Changes.Dequeue();
            if (handled >= MaxChainedChanges)
            {
                logger.LogWarning("Rule chain on ticket #{Ticket} stopped after {Count} changes", run.Ticket.Number, handled);
                return;
            }
            var candidates = rules.Where(r => !r.IgnoreRuleChanges && !run.Executed.Contains(r.Id)
                                              && Triggered(r, change.Kind, change.FieldId)).ToList();
            if (candidates.Count == 0)
                continue;
            // Условия — по тикету после изменений: сохранить их и перечитать контекст (доп. поля читаются из БД).
            await db.SaveChangesAsync(ct);
            run.Context = await contexts.LoadAsync(run.Ticket, messageId, ct);
            run.Variables = null;
            foreach (var rule in candidates)
            {
                // Правило могло сработать раньше в этом же проходе, на предыдущем изменении.
                if (run.Executed.Contains(rule.Id) || !RuleMatcher.Matches(rule, run.Context.Conditions))
                    continue;
                await ApplyAsync(rule, $"{change.Kind} (by rule “{change.RuleName}”)", run, ct);
                if (rule.StopProcessing)
                    return;
            }
        }
    }

    private async Task ApplyAsync(Rule rule, string trigger, Run run, CancellationToken ct)
    {
        var done = new List<string>();
        var skipped = new List<string>();
        var now = time.GetUtcNow();
        var ticket = run.Ticket;
        run.Executed.Add(rule.Id);
        // Что было до действий: изменения станут событиями для других правил.
        var (statusBefore, assigneeBefore, priorityBefore) = (ticket.Status, ticket.AssigneeId, ticket.Priority);
        var changedFields = new List<Guid>();
        var tagsChanged = false;

        foreach (var action in rule.Definition.Actions)
        {
            switch (action.Type)
            {
                case "send_message":
                    if (await AutoRepliesInARowAsync(ticket, ct) >= MaxAutoRepliesInARow)
                    {
                        skipped.Add($"send_message: limit of {MaxAutoRepliesInARow} auto-replies in a row without a client message");
                        break;
                    }
                    var text = RuleMatcher.Render(action.Value ?? string.Empty, await VariablesAsync(run, ct));
                    if (text.Length == 0)
                    {
                        skipped.Add("send_message: empty text");
                        break;
                    }
                    run.Messages.Add(await SendAsync(ticket, run.Context.ChatId, text, now, ct));
                    done.Add("send_message");
                    break;

                case "set_status" when Enum.TryParse<TicketStatus>(action.Value, out var status):
                    ticket.SetStatus(status, now);
                    run.TicketChanged = true;
                    done.Add($"set_status {status}");
                    break;

                case "assign" when Guid.TryParse(action.Value, out var userId):
                    if (await db.Users.AnyAsync(u => u.Id == userId && !u.IsBlocked, ct) && ticket.IsOpen)
                    {
                        ticket.Assign(userId, now);
                        run.TicketChanged = true;
                        done.Add("assign");
                    }
                    else
                        skipped.Add("assign: agent is blocked or removed, or the ticket is closed");
                    break;

                case "unassign":
                    ticket.Unassign(now);
                    run.TicketChanged = true;
                    done.Add("unassign");
                    break;

                case "close_ticket":
                    if (ticket.IsOpen)
                    {
                        ticket.Close(now);
                        run.TicketChanged = true;
                        done.Add("close_ticket");
                    }
                    break;

                case "add_note":
                    var note = RuleMatcher.Render(action.Value ?? string.Empty, await VariablesAsync(run, ct));
                    if (note.Length == 0)
                    {
                        skipped.Add("add_note: empty text");
                        break;
                    }
                    run.Messages.Add(await AddNoteAsync(ticket, run.Context.ChatId, note, now, ct));
                    done.Add("add_note");
                    break;

                case "set_vip":
                    var vip = action.Value == "true";
                    var client = await db.Clients.SingleAsync(c => c.Id == ticket.ClientId, ct);
                    if (client.IsVip != vip)
                    {
                        client.SetVip(vip);
                        run.TicketChanged = true;
                    }
                    done.Add(vip ? "set_vip" : "set_vip off");
                    break;

                case "assign_least_busy" or "assign_round_robin":
                    if (!ticket.IsOpen)
                    {
                        skipped.Add($"{action.Type}: the ticket is closed");
                        break;
                    }
                    var (agent, why) = await PickAgentAsync(rule.Id, action, ticket, now, ct);
                    if (agent is not { } agentId)
                    {
                        skipped.Add($"{action.Type}: {why}");
                        break;
                    }
                    if (ticket.AssigneeId != agentId)
                    {
                        ticket.Assign(agentId, now);
                        run.TicketChanged = true;
                    }
                    done.Add(why is null ? action.Type : $"{action.Type} ({why})");
                    break;

                case "set_group":
                    Guid? groupId = Guid.TryParse(action.Value, out var g) ? g : null;
                    if (groupId is { } id && !await db.AgentGroups.AnyAsync(x => x.Id == id, ct))
                        skipped.Add("set_group: the group was deleted");
                    else
                    {
                        if (ticket.GroupId != groupId)
                        {
                            ticket.SetGroup(groupId, now);
                            run.TicketChanged = true;
                        }
                        done.Add(groupId is null ? "set_group none" : "set_group");
                    }
                    break;

                case "set_subject":
                    var subject = RuleMatcher.Render(action.Value ?? string.Empty, await VariablesAsync(run, ct));
                    // Переменные могут удлинить тему: обрезаем, а не отказываемся.
                    subject = subject.Length <= Ticket.SubjectMaxLength ? subject : subject[..Ticket.SubjectMaxLength];
                    if (subject != (ticket.Subject ?? string.Empty))
                    {
                        ticket.SetSubject(subject, now);
                        run.TicketChanged = true;
                    }
                    done.Add("set_subject");
                    break;

                case "http_request":
                    if (HttpRequestConfig.Unprotect(action.Value, protector) is not { } config)
                    {
                        skipped.Add("http_request: the request cannot be read");
                        break;
                    }
                    var vars = await VariablesAsync(run, ct);
                    // Значения в адресе кодируются: в get_query Usedesk имя клиента уходило в параметре text=.
                    var rendered = config with
                    {
                        Url = RuleMatcher.Render(config.Url, vars, Uri.EscapeDataString),
                        Headers = config.Headers?.Select(h => RuleMatcher.Render(h, vars)).ToList(),
                        Body = config.Body?.ToDictionary(p => p.Key, p => RuleMatcher.Render(p.Value, vars)),
                    };
                    run.Requests.Add(new RuleHttpRequest(rule.Name, ticket.Number, rendered.Protect(protector)));
                    done.Add($"http_request {config.Method} {(Uri.TryCreate(config.Url, UriKind.Absolute, out var u) ? u.Host : "?")}");
                    break;

                case "set_ticket_field" when action.FieldId is { } fieldId:
                    var (changed, problem) = await fields.ApplyAsync(ticket.Id, fieldId, action.Value, ct);
                    if (problem is not null)
                        skipped.Add($"set_ticket_field: {problem}");
                    else
                    {
                        run.TicketChanged |= changed;
                        if (changed)
                            changedFields.Add(fieldId);
                        done.Add(changed ? "set_ticket_field" : "set_ticket_field (unchanged)");
                    }
                    break;

                case "set_priority" when Enum.TryParse<TicketPriority>(action.Value, out var priority):
                    if (ticket.Priority != priority)
                    {
                        ticket.SetPriority(priority, now);
                        run.TicketChanged = true;
                    }
                    done.Add($"set_priority {priority}");
                    break;

                case "set_reminder":
                    if (!ticket.IsOpen)
                    {
                        skipped.Add("set_reminder: the ticket is closed");
                        break;
                    }
                    if (ReminderSchedule.Next(action.Value, now, await company.TimeZoneAsync(ct)) is not { } remindAt)
                    {
                        skipped.Add("set_reminder: unknown time");
                        break;
                    }
                    ticket.SetReminder(remindAt, now);
                    run.ReminderAt = remindAt;
                    run.TicketChanged = true;
                    done.Add($"set_reminder {remindAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC");
                    break;

                case "clear_reminder":
                    if (ticket.ReminderAt is not null)
                    {
                        ticket.SetReminder(null, now);
                        run.ReminderAt = null;
                        run.TicketChanged = true;
                    }
                    done.Add("clear_reminder");
                    break;

                case "add_tag":
                {
                    var (added, tagProblem) = await tags.AddAsync(ticket.Id, action.Value, ct);
                    if (tagProblem is not null)
                    {
                        skipped.Add($"add_tag: {tagProblem}");
                        break;
                    }
                    tagsChanged |= added;
                    run.TicketChanged |= added;
                    done.Add(added ? "add_tag" : "add_tag (already there)");
                    break;
                }

                case "remove_tag":
                {
                    var removed = await tags.RemoveAsync(ticket.Id, action.Value, ct);
                    tagsChanged |= removed;
                    run.TicketChanged |= removed;
                    done.Add(removed ? "remove_tag" : "remove_tag (not there)");
                    break;
                }

                default:
                    skipped.Add($"{action.Type}: not supported");
                    break;
            }
        }

        if (ticket.Status != statusBefore)
        {
            run.Changes.Enqueue(new RuleChange("status_changed", null, rule.Name));
            if (ticket.Status == TicketStatus.Closed)
                run.Changes.Enqueue(new RuleChange("ticket_closed", null, rule.Name));
        }
        if (ticket.AssigneeId is not null && ticket.AssigneeId != assigneeBefore)
            run.Changes.Enqueue(new RuleChange("ticket_assigned", null, rule.Name));
        if (ticket.Priority != priorityBefore)
            run.Changes.Enqueue(new RuleChange(RuleCatalog.PriorityChanged, null, rule.Name));
        foreach (var fieldId in changedFields.Distinct())
            run.Changes.Enqueue(new RuleChange(RuleCatalog.FieldChanged, fieldId, rule.Name));
        if (tagsChanged)
            run.Changes.Enqueue(new RuleChange(RuleCatalog.TagsChanged, null, rule.Name));

        var details = (done.Count > 0 ? "Done: " + string.Join(", ", done) : "Nothing done")
                      + (skipped.Count > 0 ? ". Skipped: " + string.Join("; ", skipped) : string.Empty);
        db.RuleExecutions.Add(new RuleExecution(rule.Id, rule.Name, ticket.Id, ticket.Number, trigger, done.Count > 0, details, now));
        logger.LogInformation("Rule {Rule} on ticket #{Ticket} ({Trigger}): {Details}", rule.Name, ticket.Number, trigger, details);
    }

    /// <summary>
    /// Переменные текстов правил: тикет, клиент, исполнитель и доп. поля (значение — подпись варианта, «Yes» у флажка).
    /// Считаются один раз за срабатывание.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> VariablesAsync(Run run, CancellationToken ct)
    {
        if (run.Variables is { } ready)
            return ready;
        var ticket = run.Ticket;
        var client = await db.Clients.AsNoTracking().Where(c => c.Id == ticket.ClientId)
            .Select(c => new { c.ExternalClientId }).SingleAsync(ct);
        var agent = ticket.AssigneeId is { } assignee
            ? await db.Users.AsNoTracking().Where(u => u.Id == assignee)
                .Select(u => new { u.FullName, u.Alias, u.Email, u.Position }).SingleOrDefaultAsync(ct)
            : null;
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ticket.number"] = ticket.Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["ticket.url"] = links.TicketUrl(ticket.Id),
            ["client.name"] = run.Context.ClientName ?? string.Empty,
            ["client.id"] = client.ExternalClientId ?? string.Empty,
            ["operator.alias"] = agent?.Alias ?? string.Empty,
            ["operator.name"] = agent?.FullName ?? string.Empty,
            ["operator.email"] = agent?.Email ?? string.Empty,
            ["operator.position"] = agent?.Position ?? string.Empty,
        };
        var values = run.Context.Conditions.Fields ?? new Dictionary<Guid, string>();
        if (values.Count > 0)
        {
            var fieldIds = values.Keys.ToList();
            var defs = await db.TicketFields.AsNoTracking().Include(f => f.Options).Where(f => fieldIds.Contains(f.Id)).ToListAsync(ct);
            foreach (var f in defs)
            {
                var raw = values[f.Id];
                vars[$"field:{f.Id}"] = f.Type switch
                {
                    TicketFieldType.Checkbox => raw == TicketFieldValue.Checked ? "Yes" : string.Empty,
                    TicketFieldType.List => f.Options.FirstOrDefault(o => o.Id.ToString() == raw)?.Name ?? string.Empty,
                    _ => raw,
                };
            }
        }
        run.Variables = vars;
        return vars;
    }

    /// <summary>
    /// Распределение среди тех, кто в сети и не заблокирован: наименее загруженному (меньше открытых тикетов, при равенстве —
    /// по порядку id) или следующему по кругу после последнего назначенного этим правилом. Если исполнитель тикета сам из
    /// пула и в сети — тикет остаётся у него. Блокировка по правилу: два тикета одновременно не достанутся одному
    /// «следующему», а нагрузка считается с учётом только что назначенного. Никого в сети — тикет остаётся в очереди.
    /// </summary>
    private async Task<(Guid? Agent, string? Why)> PickAgentAsync(Guid ruleId, RuleAction action, Ticket ticket,
        DateTimeOffset now, CancellationToken ct)
    {
        if (AgentPool.Parse(action.Value) is not { } pool)
            return (null, "no agents to distribute to");
        await db.LockAsync("distribution:" + ruleId, ct);
        // Сотрудников немного: группы проверяем в памяти, а не JSON-запросом.
        var online = await db.Users.AsNoTracking()
            .Where(u => !u.IsBlocked && u.Status == Users.OperatorStatus.Online)
            .Select(u => new { u.Id, u.GroupIds }).ToListAsync(ct);
        var candidates = online.Where(u => pool.Contains(u.Id, u.GroupIds)).Select(u => u.Id).Order().ToList();
        if (candidates.Count == 0)
            return (null, "nobody of the agents is online, the ticket stays in the queue");
        if (ticket.AssigneeId is { } current && candidates.Contains(current))
            return (current, "already assigned");

        if (action.Type == "assign_least_busy")
        {
            var load = await db.Tickets.AsNoTracking()
                .Where(t => t.Status != TicketStatus.Closed && t.AssigneeId != null && candidates.Contains(t.AssigneeId.Value))
                .GroupBy(t => t.AssigneeId!.Value).Select(g => new { Id = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Id, x => x.Count, ct);
            return (candidates.OrderBy(id => load.GetValueOrDefault(id)).First(), null);
        }

        var cursor = await db.RuleDistributionCursors.SingleOrDefaultAsync(c => c.RuleId == ruleId, ct);
        if (cursor is null)
        {
            cursor = new RuleDistributionCursor(ruleId);
            db.RuleDistributionCursors.Add(cursor);
        }
        var next = RuleDistributionCursor.Next(candidates, cursor.LastUserId);
        cursor.Advance(next, now);
        return (next, null);
    }

    /// <summary>Автоответ уходит в тот же канал, что и ответ оператора: откуда клиент написал последним.</summary>
    private async Task<AutomatedMessage> SendAsync(Ticket ticket, Guid? chatId, string text, DateTimeOffset now,
        CancellationToken ct)
    {
        var chat = ticket.Chats.FirstOrDefault(c => c.Id == chatId) ?? ticket.Chats.MaxBy(c => c.LastMessageAt)!;
        var route = await tickets.ReplyRouteAsync(chat.Id, ct);
        // Кнопки ({{button:…}}, как в Usedesk) — отдельно от текста.
        var (body, buttons) = ChatButtons.Extract(text);
        var message = Message.FromAutomation(chat, body, route.Channel, now, buttons);
        db.Messages.Add(message);
        chat.OnMessage(now);
        await db.SaveChangesAsync(ct);

        return new AutomatedMessage(
            WidgetConversationService.ToView(message, null),
            new OperatorMessageView(message.Id, chat.Id, message.Author, TicketService.AutoReplyName, message.Text,
                message.CreatedAt, message.Channel, Automated: true, Buttons: message.Buttons),
            await widgets.GetRecipientsAsync(chat, ct),
            route.Telegram is { } t ? new TelegramDelivery(t.BotId, t.ChatId, null, body, Buttons: buttons) : null,
            // В WhatsApp кнопок нет: пункты меню — списком под текстом.
            route.WhatsApp is { } w ? new WhatsAppDelivery(w.ChannelId, w.ChatJid, null, ChatButtons.AsText(body, buttons)) : null);
    }

    /// <summary>Внутренняя заметка правила: в чате, куда писал клиент, без автора-сотрудника, клиенту не видна.</summary>
    private async Task<AutomatedMessage> AddNoteAsync(Ticket ticket, Guid? chatId, string text, DateTimeOffset now,
        CancellationToken ct)
    {
        var chat = ticket.Chats.FirstOrDefault(c => c.Id == chatId) ?? ticket.Chats.MaxBy(c => c.LastMessageAt)!;
        var message = Message.AutomationNote(chat, text, now);
        db.Messages.Add(message);
        await db.SaveChangesAsync(ct);
        return new AutomatedMessage(null,
            new OperatorMessageView(message.Id, chat.Id, message.Author, TicketService.AutoReplyName, message.Text,
                message.CreatedAt, message.Channel, Automated: true, Visibility: message.Visibility),
            null, null);
    }

    /// <summary>
    /// Автоответы после последнего сообщения клиента, включая отправленные в этом запуске (они уже сохранены).
    /// Ответы сотрудников и заметки не считаются.
    /// </summary>
    private async Task<int> AutoRepliesInARowAsync(Ticket ticket, CancellationToken ct)
    {
        var chatIds = ticket.Chats.Select(c => c.Id).ToList();
        var lastClient = await db.Messages.Where(m => chatIds.Contains(m.ChatId) && m.Author == MessageAuthor.Client)
            .MaxAsync(m => (DateTimeOffset?)m.CreatedAt, ct);
        return await db.Messages.CountAsync(m => chatIds.Contains(m.ChatId) && (lastClient == null || m.CreatedAt > lastClient)
                                                 && m.Author == MessageAuthor.Operator && m.OperatorId == null
                                                 && m.Visibility == MessageVisibility.Public, ct);
    }

    private async Task<Ticket?> LockTicketAsync(Guid ticketId, CancellationToken ct)
    {
        // Правила одного тикета выполняются по очереди: иначе два события подряд могли бы оба отправить автоответ.
        await db.LockAsync("rules:" + ticketId, ct);
        return await db.Tickets.Include(t => t.Chats).SingleOrDefaultAsync(t => t.Id == ticketId, ct);
    }

    private async Task<List<Rule>> ActiveRulesAsync(CancellationToken ct) =>
        await db.Rules.AsNoTracking().Where(r => r.IsEnabled && !r.IsManual)
            .OrderBy(r => r.Position).ThenBy(r => r.CreatedAt).ToListAsync(ct);

    /// <summary>Таймеры заводятся на сообщение клиента (ждём оператора) и на ответ оператора (ждём клиента).</summary>
    private static List<RuleTimer> TimersFor(IEnumerable<Rule> rules, RuleEventInput evt)
    {
        var type = evt.Kind switch
        {
            "client_message" => NoOperatorReply,
            "operator_replied" => NoClientReply,
            _ => null,
        };
        if (type is null || evt.MessageId is not { } messageId)
            return [];
        return rules
            .SelectMany(r => r.Definition.WhenAll.Concat(r.Definition.WhenAny)
                .Where(t => t.Type == type && t.Minutes > 0)
                .Select(t => new RuleTimer(r.Id, type, t.Minutes!.Value, messageId)))
            .Distinct()
            .ToList();
    }

    /// <summary>Изменение тикета, которое сделало правило: событие для цепочки.</summary>
    private sealed record RuleChange(string Kind, Guid? FieldId, string RuleName);

    private sealed class Run(Ticket ticket, TicketRuleContext context)
    {
        public Ticket Ticket { get; } = ticket;

        public TicketRuleContext Context { get; set; } = context;

        /// <summary>Правила, сработавшие в этом запуске: второй раз за запуск правило не срабатывает.</summary>
        public HashSet<Guid> Executed { get; } = [];

        /// <summary>Изменения от действий правил, которые ещё не проверены как события.</summary>
        public Queue<RuleChange> Changes { get; } = new();

        public bool TicketChanged { get; set; }

        public List<AutomatedMessage> Messages { get; } = [];

        public List<RuleHttpRequest> Requests { get; } = [];

        public IReadOnlyDictionary<string, string>? Variables { get; set; }

        /// <summary>Последнее поставленное правилами напоминание (если потом его сняли — null).</summary>
        public DateTimeOffset? ReminderAt { get; set; }
    }
}
