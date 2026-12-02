using System.Security.Claims;
using Relayo.Core.Auth;
using Relayo.Core.Notifications;

namespace Relayo.Internal.Api;

/// <summary>Колокольчик сотрудника: свои уведомления и «прочитано». Новые приходят по OperatorHub («notification»).</summary>
internal static class NotificationEndpoints
{
    public static RouteGroupBuilder MapNotificationEndpoints(this RouteGroupBuilder api)
    {
        var notifications = api.MapGroup("/me/notifications").RequireAuthorization();

        notifications.MapGet("/", (ClaimsPrincipal user, AgentNotificationService service, CancellationToken ct) =>
            service.ListAsync(UserId(user), ct));
        notifications.MapPost("/{id:guid}/read", (Guid id, ClaimsPrincipal user, AgentNotificationService service, CancellationToken ct) =>
            service.MarkReadAsync(UserId(user), id, ct));
        notifications.MapPost("/read", (ClaimsPrincipal user, AgentNotificationService service, CancellationToken ct) =>
            service.MarkReadAsync(UserId(user), null, ct));
        return api;
    }

    private static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(TokenService.SubjectClaim)!);
}
