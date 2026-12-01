using Microsoft.EntityFrameworkCore;
using Relayo.Core.Conversations;
using Relayo.Core.Data;

namespace Relayo.Core.Sla;

/// <summary>Срок, который появился или сдвинулся: по нему правила «до срока / после срока» заводят таймеры.</summary>
public sealed record SlaDue(SlaMetric Metric, DateTimeOffset DueAt);

/// <summary>Итог приведения сроков тикета: изменилось ли что-то, видное сотрудникам, и новые сроки.</summary>
public sealed record SlaUpdate(bool Changed, IReadOnlyList<SlaDue> Due)
{
    public static readonly SlaUpdate None = new(false, []);
}

/// <summary>
/// SLA тикета как в Usedesk (docs/usedesk-migration.md, 2.16), но считается по состоянию тикета, а не по отдельным
/// событиям — поэтому одинаково после любого изменения (сообщение, статус, приоритет, политика, закрытие):
/// <list type="bullet">
/// <item>первый ответ — от первого сообщения клиента, пока сотрудник не ответил; следующий — от первого сообщения
/// клиента после ответа сотрудника; ответы правил и ботов не считаются, заметки — если так задано в политике;</item>
/// <item>решение — от создания тикета (или переоткрытия, или смены политики) до закрытия;</item>
/// <item>пауза — пока тикет ждёт клиента или «в работе»: срок сдвигается на время паузы;</item>
/// <item>смена политики — отсчёт «от сейчас»; выполненная метрика уходит в историю (<see cref="TicketSlaResult"/>).</item>
/// </list>
/// Вызывается под блокировкой тикета (движок правил), сохраняет вызывающий.
/// </summary>
public sealed class SlaTracker(RelayoDbContext db, Company.CompanySettingsService company, TimeProvider time)
{
    public async Task<SlaUpdate> ActualizeAsync(Ticket ticket, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var timers = await db.TicketSlaTimers.Where(t => t.TicketId == ticket.Id).ToListAsync(ct);
        var before = timers.ToDictionary(t => t.Id, t => (t.DueAt, t.PausedAt));
        var policy = await PolicyForAsync(db, ticket.SlaPolicyId, ct);
        if (policy is null)
        {
            db.TicketSlaTimers.RemoveRange(timers);
            return timers.Count > 0 ? new SlaUpdate(true, []) : SlaUpdate.None;
        }
        var clock = await ClockAsync(policy, ct);

        var chatIds = ticket.Chats.Count > 0
            ? ticket.Chats.Select(c => c.Id).ToList()
            : await db.Chats.Where(c => c.TicketId == ticket.Id).Select(c => c.Id).ToListAsync(ct);
        var messages = await db.Messages.AsNoTracking()
            .Where(m => chatIds.Contains(m.ChatId) && m.Author != MessageAuthor.System)
            .Select(m => new Msg(m.Id, m.Author, m.OperatorId, m.Visibility, m.CreatedAt))
            .ToListAsync(ct);
        bool IsReply(Msg m) => m.Author == MessageAuthor.Operator && m.OperatorId != null
                               && (m.Visibility == MessageVisibility.Public || policy.CountNotes);
        bool IsClient(Msg m) => m.Author == MessageAuthor.Client && m.Visibility == MessageVisibility.Public;

        // 1. Ответ: кого ждёт клиент сейчас.
        (SlaMetric Metric, Guid MessageId, DateTimeOffset Start)? waiting = null;
        if (ticket.IsOpen)
        {
            var lastReply = messages.Where(IsReply).Max(m => (DateTimeOffset?)m.CreatedAt);
            var first = messages.Where(m => IsClient(m) && (lastReply == null || m.CreatedAt > lastReply))
                .OrderBy(m => m.CreatedAt).FirstOrDefault();
            if (first is not null)
                waiting = (lastReply == null ? SlaMetric.FirstReply : SlaMetric.NextReply, first.Id,
                    ticket.SlaStartedAt is { } s && s > first.CreatedAt ? s : first.CreatedAt);
        }
        var reply = timers.FirstOrDefault(t => t.Metric is SlaMetric.FirstReply or SlaMetric.NextReply);
        if (reply is not null && (waiting is null || waiting.Value.Metric != reply.Metric || waiting.Value.MessageId != reply.MessageId
                                  || waiting.Value.Start != reply.StartedAt))
        {
            // Срок закрыл первый ответ сотрудника после начала отсчёта; нет ответа (сменили политику) — без результата.
            var answer = messages.Where(m => IsReply(m) && m.CreatedAt >= reply.StartedAt).MinBy(m => m.CreatedAt);
            if (answer is not null)
                AddResult(reply, answer.CreatedAt, policy.ByAssignee ? ticket.AssigneeId : answer.OperatorId, ticket, answer.Id, clock);
            Remove(reply);
            reply = null;
        }
        if (waiting is { } w && reply is null && policy.TargetSeconds(w.Metric, ticket.Priority) is { } replyTarget)
            Add(new TicketSlaTimer(ticket.Id, w.Metric, policy.Id, replyTarget, w.Start, w.MessageId));

        // 2. Решение: с создания (переоткрытия, смены политики) до закрытия.
        var resolution = timers.FirstOrDefault(t => t.Metric == SlaMetric.Resolution);
        if (!ticket.IsOpen)
        {
            if (resolution is not null)
            {
                AddResult(resolution, ticket.ClosedAt ?? now, ticket.AssigneeId, ticket, null, clock);
                Remove(resolution);
            }
        }
        else if (resolution is null && policy.TargetSeconds(SlaMetric.Resolution, ticket.Priority) is { } closeTarget)
        {
            var start = ticket.SlaStartedAt is { } s && s > ticket.CreatedAt ? s : ticket.CreatedAt;
            Add(new TicketSlaTimer(ticket.Id, SlaMetric.Resolution, policy.Id, closeTarget, start, null));
        }

        // 3. Цели (приоритет и политика могли смениться), пауза и сроки.
        var paused = ticket.Status is TicketStatus.WaitingClient or TicketStatus.InProgress;
        foreach (var t in timers.ToList())
        {
            if (policy.TargetSeconds(t.Metric, ticket.Priority) is not { } target)
            {
                Remove(t);
                continue;
            }
            t.SetTarget(policy.Id, target);
            if (paused)
                t.Pause(now);
            else if (t.PausedAt is { } pausedAt)
                t.Resume((int)clock.Between(pausedAt, now).TotalSeconds);
            var dueAt = clock.Add(t.StartedAt, t.TargetSeconds + t.PausedSeconds);
            if (t.DueAt != dueAt)
                t.SetDue(dueAt);
        }

        var changed = timers.Count != before.Count
                      || timers.Any(t => !before.TryGetValue(t.Id, out var b) || b.DueAt != t.DueAt || b.PausedAt != t.PausedAt);
        var due = timers.Where(t => t.PausedAt == null && (!before.TryGetValue(t.Id, out var b) || b.DueAt != t.DueAt || b.PausedAt != null))
            .Select(t => new SlaDue(t.Metric, t.DueAt)).ToList();
        return new SlaUpdate(changed, due);

        void Add(TicketSlaTimer timer)
        {
            db.TicketSlaTimers.Add(timer);
            timers.Add(timer);
        }

        void Remove(TicketSlaTimer timer)
        {
            db.TicketSlaTimers.Remove(timer);
            timers.Remove(timer);
        }
    }

    /// <summary>
    /// Цели политики поменялись: сроки открытых тикетов с этой политикой пересчитываются (как recountData в Usedesk).
    /// Метрики, у которых цели больше нет, перестают измеряться.
    /// </summary>
    public async Task RecountAsync(SlaPolicy policy, CancellationToken ct)
    {
        var timers = await db.TicketSlaTimers.Where(t => t.PolicyId == policy.Id).ToListAsync(ct);
        if (timers.Count == 0)
            return;
        var ticketIds = timers.Select(t => t.TicketId).Distinct().ToList();
        var priorities = await db.Tickets.AsNoTracking().Where(t => ticketIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.Priority, ct);
        var clock = await ClockAsync(policy, ct);
        foreach (var t in timers)
        {
            if (!policy.IsActive || !priorities.TryGetValue(t.TicketId, out var priority)
                || policy.TargetSeconds(t.Metric, priority) is not { } target)
            {
                db.TicketSlaTimers.Remove(t);
                continue;
            }
            t.SetTarget(policy.Id, target);
            t.SetDue(clock.Add(t.StartedAt, t.TargetSeconds + t.PausedSeconds));
        }
    }

    /// <summary>
    /// Политика тикета: поставленная правилом, если она действует, иначе политика по умолчанию. null — SLA не считается
    /// (политики по умолчанию нет — как в Usedesk без default).
    /// </summary>
    public static async Task<SlaPolicy?> PolicyForAsync(RelayoDbContext db, Guid? policyId, CancellationToken ct)
    {
        if (policyId is { } id && await db.SlaPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is { IsActive: true } chosen)
            return chosen;
        return await db.SlaPolicies.AsNoTracking()
            .Where(p => p.IsDefault && p.IsEnabled && !p.IsDeleted)
            .OrderBy(p => p.Position).FirstOrDefaultAsync(ct);
    }

    private void AddResult(TicketSlaTimer timer, DateTimeOffset completedAt, Guid? operatorId, Ticket ticket, Guid? messageId, Clock clock)
    {
        var paused = timer.PausedSeconds + (timer.PausedAt is { } p ? (int)clock.Between(p, completedAt).TotalSeconds : 0);
        var elapsed = (int)clock.Between(timer.StartedAt, completedAt).TotalSeconds - paused;
        db.TicketSlaResults.Add(new TicketSlaResult(ticket.Id, timer.Metric, timer.PolicyId, timer.TargetSeconds, timer.StartedAt,
            completedAt, elapsed, operatorId, ticket.GroupId, messageId));
    }

    private async Task<Clock> ClockAsync(SlaPolicy policy, CancellationToken ct) =>
        new(policy.UseWorkingHours ? await company.CalendarAsync(ct) : null);

    /// <summary>Календарное или рабочее время.</summary>
    private sealed class Clock(Company.WorkingCalendar? calendar)
    {
        public DateTimeOffset Add(DateTimeOffset start, int seconds) =>
            calendar?.Add(start, TimeSpan.FromSeconds(seconds)) ?? start.AddSeconds(seconds);

        public TimeSpan Between(DateTimeOffset from, DateTimeOffset to) =>
            calendar?.Between(from, to) ?? (to > from ? to - from : TimeSpan.Zero);
    }

    private sealed record Msg(Guid Id, MessageAuthor Author, Guid? OperatorId, MessageVisibility Visibility, DateTimeOffset CreatedAt);
}
