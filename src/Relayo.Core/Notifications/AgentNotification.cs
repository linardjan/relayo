using Microsoft.EntityFrameworkCore;
using Relayo.Core.Data;

namespace Relayo.Core.Notifications;

/// <summary>
/// Уведомление сотруднику внутри админки (колокольчик): его ставит правило («уведомить исполнителя», user_message
/// в Usedesk). Наружу (почта, мессенджеры) не уходит — для этого у правил есть HTTP-запрос.
/// </summary>
public sealed class AgentNotification
{
    public const int TextMaxLength = 4000;
    public const int SourceMaxLength = 255;

    private AgentNotification()
    {
    }

    public AgentNotification(Guid userId, Guid? ticketId, string text, string? source, DateTimeOffset now)
    {
        text = text.Trim();
        UserId = userId;
        TicketId = ticketId;
        Text = text.Length <= TextMaxLength ? text : text[..(TextMaxLength - 1)] + "…";
        Source = source is { Length: > SourceMaxLength } ? source[..SourceMaxLength] : source;
        CreatedAt = now;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid UserId { get; private set; }

    public Guid? TicketId { get; private set; }

    public string Text { get; private set; } = string.Empty;

    /// <summary>Откуда: имя правила.</summary>
    public string? Source { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? ReadAt { get; private set; }

    public void MarkRead(DateTimeOffset now) => ReadAt ??= now;
}

/// <summary>Уведомление для колокольчика: с номером и темой тикета.</summary>
public sealed record AgentNotificationView(Guid Id, Guid? TicketId, long? TicketNumber, string? TicketSubject, string Text,
    string? Source, DateTimeOffset CreatedAt, bool IsRead);

public sealed record AgentNotificationList(IReadOnlyList<AgentNotificationView> Items, int UnreadCount);

/// <summary>Колокольчик сотрудника: последние уведомления, сколько непрочитанных, «прочитано».</summary>
public sealed class AgentNotificationService(RelayoDbContext db, TimeProvider time)
{
    /// <summary>Сколько последних уведомлений показывать.</summary>
    public const int ListSize = 50;

    public async Task<AgentNotificationList> ListAsync(Guid userId, CancellationToken ct)
    {
        // Сначала последние, потом тикеты к ним: сортировку после соединения EF в SQL не переводит.
        var items = (await Views(db.AgentNotifications.AsNoTracking().Where(n => n.UserId == userId)
                .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).Take(ListSize)).ToListAsync(ct))
            .OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id).ToList();
        var unread = await db.AgentNotifications.CountAsync(n => n.UserId == userId && n.ReadAt == null, ct);
        return new AgentNotificationList(items, unread);
    }

    public async Task<AgentNotificationView?> GetAsync(Guid id, CancellationToken ct) =>
        await Views(db.AgentNotifications.AsNoTracking().Where(n => n.Id == id)).SingleOrDefaultAsync(ct);

    /// <summary>Прочитано: одно (id) или все сразу (null). Чужие уведомления не трогаются.</summary>
    public async Task<AgentNotificationList> MarkReadAsync(Guid userId, Guid? id, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var unread = await db.AgentNotifications
            .Where(n => n.UserId == userId && n.ReadAt == null && (id == null || n.Id == id))
            .ToListAsync(ct);
        foreach (var n in unread)
            n.MarkRead(now);
        await db.SaveChangesAsync(ct);
        return await ListAsync(userId, ct);
    }

    private IQueryable<AgentNotificationView> Views(IQueryable<AgentNotification> query) =>
        from n in query
        join t in db.Tickets on n.TicketId equals t.Id into tickets
        from t in tickets.DefaultIfEmpty()
        select new AgentNotificationView(n.Id, n.TicketId, t == null ? null : t.Number, t == null ? null : t.Subject, n.Text,
            n.Source, n.CreatedAt, n.ReadAt != null);
}
