using Relayo.Core.Automation;
using Relayo.Core.Conversations;
using Relayo.Internal.Channels.Telegram;
using Relayo.Internal.Channels.WhatsApp;
using Relayo.Internal.Messaging;
using Relayo.Internal.Realtime;
using Wolverine;

namespace Relayo.Internal.Automation;

/// <summary>Событие для правил. Идёт через durable-очередь «rules»: не теряется при перезапуске.</summary>
public sealed record RuleEventOccurred(Guid TicketId, string Kind, Guid? MessageId = null, bool TicketCreated = false,
    Guid? FieldId = null, Relayo.Core.Fields.FieldChange? Field = null);

/// <summary>
/// Сработал таймер правила (отложенное сообщение Wolverine, хранится в БД): «не ответил N минут» — от MessageId,
/// «тикет не менялся» и «с создания тикета» — от Since.
/// </summary>
public sealed record RuleTimerElapsed(Guid TicketId, Guid RuleId, string Type, int Minutes, Guid MessageId,
    DateTimeOffset? Since = null, DateTimeOffset? Anchor = null);


/// <summary>
/// Пора проверить напоминание тикета (отложенное сообщение Wolverine, хранится в БД). Срабатывает, только если
/// напоминание всё ещё стоит и его время пришло: снятое или перенесённое на потом пропускается.
/// </summary>
public sealed record TicketReminderDue(Guid TicketId, DateTimeOffset At);

/// <summary>Публикует события для правил из обработчиков API и каналов.</summary>
public sealed class AutomationEvents(IMessageBus bus)
{
    public const string QueueName = "rules";

    public ValueTask ClientMessageAsync(PostedVisitorMessage posted) =>
        bus.PublishAsync(new RuleEventOccurred(posted.TicketId, "client_message", posted.Message.Id, posted.TicketCreated));

    /// <summary>Действие оператора; если оно поменяло статус, правила получают ещё и status_changed.</summary>
    public async Task OperatorActionAsync(Guid ticketId, string kind, TicketStatus? before, TicketStatus after, Guid? messageId = null)
    {
        await bus.PublishAsync(new RuleEventOccurred(ticketId, kind, messageId));
        if (before is not null && before != after)
            await bus.PublishAsync(new RuleEventOccurred(ticketId, "status_changed"));
    }

    /// <summary>Сотрудник поменял приоритет.</summary>
    public ValueTask PriorityChangedAsync(Guid ticketId) =>
        bus.PublishAsync(new RuleEventOccurred(ticketId, RuleCatalog.PriorityChanged));

    /// <summary>Напоминание поставлено: проверить его, когда придёт время.</summary>
    public ValueTask ScheduleReminderAsync(Guid ticketId, DateTimeOffset at) =>
        bus.ScheduleAsync(new TicketReminderDue(ticketId, at), at);

    /// <summary>Сотрудник добавил внутреннюю заметку: условия на текст проверяют её текст.</summary>
    public ValueTask NoteAddedAsync(Guid ticketId, Guid messageId) =>
        bus.PublishAsync(new RuleEventOccurred(ticketId, RuleCatalog.NoteAdded, messageId));

    /// <summary>
    /// Тикет изменился так, что правила на это не запускаются (группа, тема, напоминание): событие нужно только для
    /// таймера «тикет не менялся N минут» — отсчёт начинается заново.
    /// </summary>
    public ValueTask TicketUpdatedAsync(Guid ticketId) =>
        bus.PublishAsync(new RuleEventOccurred(ticketId, TicketUpdated));

    /// <summary>Событие без правил (<see cref="TicketUpdatedAsync"/>): в справочнике событий его нет.</summary>
    public const string TicketUpdated = "ticket_updated";

    /// <summary>Сотрудник поменял теги тикета.</summary>
    public ValueTask TagsChangedAsync(Guid ticketId) =>
        bus.PublishAsync(new RuleEventOccurred(ticketId, RuleCatalog.TagsChanged));

    /// <summary>Сотрудник поменял доп. поле. Изменения от правил движок разбирает сам, внутри запуска (цепочка).</summary>
    public ValueTask FieldChangedAsync(Guid ticketId, Guid fieldId, Relayo.Core.Fields.FieldChange change) =>
        bus.PublishAsync(new RuleEventOccurred(ticketId, RuleCatalog.FieldChanged, FieldId: fieldId, Field: change));
}

/// <summary>
/// Выполняет правила и доводит результат до людей: автоответы — в виджет и Telegram,
/// изменения тикета — операторам. Свой scope на каждый запуск: обработчик Wolverine не держит DbContext.
/// </summary>
public sealed class RuleRunner(IServiceScopeFactory scopes)
{
    public async Task<RuleRunResult> RunAsync(RuleEventOccurred evt, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<RuleEngine>()
            .RunAsync(new RuleEventInput(evt.TicketId, evt.Kind, evt.MessageId, evt.TicketCreated, evt.FieldId, evt.Field), ct);
        await DeliverAsync(scope.ServiceProvider, result, ct);
        return result;
    }

    public async Task<RuleRunResult> RunTimerAsync(RuleTimerElapsed timer, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<RuleEngine>()
            .RunTimerAsync(new RuleTimer(timer.RuleId, timer.Type, timer.Minutes, timer.MessageId, timer.Since, timer.Anchor),
                timer.TicketId, ct);
        await DeliverAsync(scope.ServiceProvider, result, ct);
        return result;
    }

    /// <summary>
    /// Время напоминания: тикет возвращается в работу, операторы видят изменение, правила получают reminder_fired
    /// (и status_changed, если статус сменился). Возвращает false, если напоминание уже сняли или перенесли.
    /// </summary>
    public async Task<bool> FireReminderAsync(TicketReminderDue due, IMessageBus bus, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var fired = await scope.ServiceProvider.GetRequiredService<TicketService>().FireReminderAsync(due.TicketId, ct);
        if (fired is not { } result)
            return false;
        var (summary, before) = result;
        await scope.ServiceProvider.GetRequiredService<OperatorNotifier>().TicketChangedAsync(summary);
        await bus.PublishAsync(new RuleEventOccurred(due.TicketId, RuleCatalog.ReminderFired));
        if (before != summary.Status)
            await bus.PublishAsync(new RuleEventOccurred(due.TicketId, "status_changed"));
        return true;
    }

    private static async Task DeliverAsync(IServiceProvider services, RuleRunResult result, CancellationToken ct)
    {
        // HTTP-запросы — после того, как правила отработали и сохранены: в durable-очередь.
        if (result.Requests is { Count: > 0 } requests)
        {
            var bus = services.GetRequiredService<IMessageBus>();
            foreach (var r in requests)
                await bus.PublishAsync(new SendRuleHttpRequest(r.RuleName, r.TicketNumber, r.ProtectedRequest));
        }
        // Уведомления сотрудникам — в колокольчик адресату (уже сохранены вместе с остальным).
        if (result.Notifications is { Count: > 0 } notifications)
        {
            var notifier = services.GetRequiredService<OperatorNotifier>();
            var service = services.GetRequiredService<Relayo.Core.Notifications.AgentNotificationService>();
            foreach (var n in notifications)
                if (await service.GetAsync(n.Id, ct) is { } view)
                    await notifier.NotificationAsync(n.UserId, view);
        }
        if (!result.TicketChanged && result.Messages.Count == 0)
            return;
        var widgets = services.GetRequiredService<WidgetEvents>();
        var operators = services.GetRequiredService<OperatorNotifier>();
        var telegram = services.GetRequiredService<TelegramOutbox>();
        var whatsApp = services.GetRequiredService<WhatsAppOutbox>();
        foreach (var message in result.Messages)
        {
            if (message.Telegram is { } delivery)
                await telegram.SendTextAsync(delivery.BotId, delivery.ChatId, delivery.Text, delivery.Buttons);
            if (message.WhatsApp is { } waDelivery)
                await whatsApp.SendTextAsync(waDelivery.ChannelId, waDelivery.ChatJid, waDelivery.Text);
            if (message.Email is { } email)
                await services.GetRequiredService<Channels.Email.EmailOutbox>().SendAsync(email);
            // У внутренней заметки нет адресатов в виджете.
            if (message is { Widget: { } view, Recipients: { } recipients })
                await widgets.PublishAsync(view, recipients);
            await operators.MessageCreatedAsync(result.TicketId, message.Operator);
        }
        await operators.TicketChangedAsync(await services.GetRequiredService<TicketService>().GetSummaryAsync(result.TicketId, ct));
    }
}

/// <summary>Обработчик очереди правил (Wolverine).</summary>
public sealed class RuleEventHandler(RuleRunner runner)
{
    public async Task Handle(RuleEventOccurred evt, IMessageContext context, CancellationToken ct)
    {
        var result = await runner.RunAsync(evt, ct);
        await ScheduleTimersAsync(result, context);
        await ScheduleReminderAsync(result, context);
    }

    public async Task Handle(RuleTimerElapsed timer, IMessageContext context, CancellationToken ct)
    {
        var result = await runner.RunTimerAsync(timer, ct);
        await ScheduleTimersAsync(result, context);
        await ScheduleReminderAsync(result, context);
    }

    /// <summary>Таймеры: через N минут проверим, был ли ответ или менялся ли тикет.</summary>
    private static async Task ScheduleTimersAsync(RuleRunResult result, IMessageContext context)
    {
        foreach (var timer in result.Timers)
        {
            var message = new RuleTimerElapsed(result.TicketId, timer.RuleId, timer.Type, timer.Minutes, timer.MessageId,
                timer.Since, timer.Anchor);
            // Таймеры SLA — к моменту относительно срока, остальные — через N минут.
            if (timer.At is { } at)
                await context.ScheduleAsync(message, at);
            else
                await context.ScheduleAsync(message, TimeSpan.FromMinutes(timer.Minutes));
        }
    }

    public Task Handle(TicketReminderDue due, IMessageContext context, CancellationToken ct) =>
        runner.FireReminderAsync(due, context, ct);

    /// <summary>Правило поставило напоминание: проверим его, когда придёт время.</summary>
    private static async Task ScheduleReminderAsync(RuleRunResult result, IMessageContext context)
    {
        if (result.ReminderAt is { } at)
            await context.ScheduleAsync(new TicketReminderDue(result.TicketId, at), at);
    }
}
