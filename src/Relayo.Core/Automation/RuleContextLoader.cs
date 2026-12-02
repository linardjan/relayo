using Microsoft.EntityFrameworkCore;
using Relayo.Core.Clients;
using Relayo.Core.Conversations;
using Relayo.Core.Data;

namespace Relayo.Core.Automation;

/// <summary>
/// Контекст тикета для условий и действий: условия (<see cref="RuleContext"/>), чат события, имя клиента и псевдоним
/// исполнителя для переменных автоответа.
/// </summary>
public sealed record TicketRuleContext(RuleContext Conditions, Guid? ChatId, string? ClientName, string? AssigneeAlias);

/// <summary>
/// Собирает то, что известно о тикете: по этим данным проверяются условия правил и условия показа доп. полей.
/// </summary>
public sealed class RuleContextLoader(RelayoDbContext db)
{
    /// <param name="ticket">Тикет с загруженными чатами.</param>
    /// <param name="eventMessageId">Сообщение события: его текст проверяют условия на текст.</param>
    public async Task<TicketRuleContext> LoadAsync(Ticket ticket, Guid? eventMessageId, CancellationToken ct)
    {
        var chatIds = ticket.Chats.Select(c => c.Id).ToList();
        var eventMessage = eventMessageId is { } id
            ? await db.Messages.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id, ct)
            : null;
        // Канал клиента — по его последнему сообщению; текст — сообщение события или последнее сообщение клиента.
        var lastClient = eventMessage?.Author == MessageAuthor.Client
            ? eventMessage
            : await db.Messages.AsNoTracking()
                .Where(m => chatIds.Contains(m.ChatId) && m.Author == MessageAuthor.Client)
                .OrderByDescending(m => m.CreatedAt).FirstOrDefaultAsync(ct);

        var identity = lastClient?.VisitorIdentityId is { } identityId
            ? await db.ClientIdentities.AsNoTracking().SingleOrDefaultAsync(i => i.Id == identityId, ct)
            : null;
        var channelKey = identity switch
        {
            { Type: IdentityType.Visitor, WidgetId: { } widgetId } => $"widget:{widgetId}",
            { Type: IdentityType.Telegram, ChannelId: { } botId } => $"telegram:{botId}",
            { Type: IdentityType.WhatsApp, ChannelId: { } whatsAppId } => $"whatsapp:{whatsAppId}",
            // Ящик, на который пришло последнее письмо клиента.
            { Type: IdentityType.Email, ChannelId: { } emailId } => $"email:{emailId}",
            _ => null,
        };

        var client = await db.Clients.AsNoTracking().SingleAsync(c => c.Id == ticket.ClientId, ct);
        var alias = ticket.AssigneeId is { } assignee
            ? await db.Users.Where(u => u.Id == assignee).Select(u => u.Alias).SingleOrDefaultAsync(ct)
            : null;
        var fields = await FieldValuesAsync(ticket.Id, ct);
        // Кто в сети — как у распределения; сотрудников немного, группы — в памяти.
        var online = (await db.Users.AsNoTracking()
                .Where(u => !u.IsBlocked && u.Status == Users.OperatorStatus.Online)
                .Select(u => new { u.Id, u.GroupIds }).ToListAsync(ct))
            .Select(u => new OnlineAgent(u.Id, u.GroupIds)).ToList();
        var tagRows = await db.TicketTags.AsNoTracking().Where(t => t.TicketId == ticket.Id)
            .Join(db.Tags, tt => tt.TagId, t => t.Id, (tt, t) => new { t.Id, t.Name }).ToListAsync(ct);
        // Последнее сообщение, видное клиенту: заметки — переписка сотрудников, служебные — не диалог.
        var last = await db.Messages.AsNoTracking()
            .Where(m => chatIds.Contains(m.ChatId) && m.Visibility == MessageVisibility.Public && m.Author != MessageAuthor.System)
            .OrderByDescending(m => m.CreatedAt).Select(m => new { m.Author, m.OperatorId }).FirstOrDefaultAsync(ct);
        var lastFrom = last switch
        {
            null => null,
            { Author: MessageAuthor.Client } => "client",
            { OperatorId: not null } => "operator",
            _ => "rule",
        };

        return new TicketRuleContext(
            new RuleContext(lastClient?.Channel, channelKey, client.SiteId, ticket.Status, ticket.AssigneeId,
                client.IsVerified, (eventMessage ?? lastClient)?.Text, client.Locale, ticket.GroupId, fields,
                ticket.Priority, ticket.ReminderAt is not null, tagRows.Select(t => t.Id).ToHashSet(),
                tagRows.Select(t => t.Name).ToList(), lastFrom,
                (await Sla.SlaTracker.PolicyForAsync(db, ticket.SlaPolicyId, ct))?.Id, online),
            (eventMessage ?? lastClient)?.ChatId,
            client.DisplayName ?? client.ExternalClientId,
            alias);
    }

    /// <summary>Значения доп. полей тикета: id поля → id варианта, текст или «true» у флажка.</summary>
    public async Task<Dictionary<Guid, string>> FieldValuesAsync(Guid ticketId, CancellationToken ct) =>
        (await db.TicketFieldValues.AsNoTracking().Where(v => v.TicketId == ticketId).ToListAsync(ct))
        .ToDictionary(v => v.FieldId, v => v.AsString);
}
