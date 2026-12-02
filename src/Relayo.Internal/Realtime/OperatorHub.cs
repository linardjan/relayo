using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Relayo.Core.Auth;
using Relayo.Core.Conversations;
using Relayo.Core.Notifications;

namespace Relayo.Internal.Realtime;

/// <summary>
/// Realtime для админки: новые сообщения и изменения тикетов.
/// Пока все события получают все операторы; разделение по отделам появится вместе с отделами.
/// При нескольких экземплярах события между ними передаёт Redis backplane (REDIS_HOST).
/// </summary>
[Authorize]
public sealed class OperatorHub : Hub
{
    public const string Path = "/hubs/operators";
}

public sealed class OperatorNotifier(IHubContext<OperatorHub> hub)
{
    public Task TicketChangedAsync(TicketSummary ticket) =>
        hub.Clients.All.SendAsync("ticketChanged", ticket);

    public Task MessageCreatedAsync(Guid ticketId, OperatorMessageView message) =>
        hub.Clients.All.SendAsync("messageCreated", new { ticketId, message });

    /// <summary>Уведомление в колокольчик — только адресату (во все его вкладки и на все экземпляры через backplane).</summary>
    public Task NotificationAsync(Guid userId, AgentNotificationView notification) =>
        hub.Clients.User(userId.ToString()).SendAsync("notification", notification);
}

/// <summary>
/// Пользователь подключения SignalR — claim «sub» токена (входящие claim'ы не переименовываются: MapInboundClaims = false,
/// поэтому стандартный поиск по NameIdentifier его не нашёл бы).
/// </summary>
public sealed class SubjectUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) =>
        connection.User?.FindFirst(TokenService.SubjectClaim)?.Value;
}
