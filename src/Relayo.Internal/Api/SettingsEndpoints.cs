using System.Security.Claims;
using Relayo.Core;
using Relayo.Core.Auth;
using Relayo.Core.Channels;
using Relayo.Core.Directory;
using Relayo.Core.Fields;
using Relayo.Core.Sites;
using Relayo.Core.Users;
using Relayo.Internal.Channels.Email;
using Relayo.Internal.Channels.Telegram;
using Relayo.Internal.Channels.WhatsApp;
using Relayo.Internal.Configuration;

namespace Relayo.Internal.Api;

public sealed record CreateSiteRequest(string Code, string Name, IReadOnlyList<string> AllowedOrigins);

public sealed record CreateWidgetRequest(
    Guid SiteId,
    string Name,
    IdentificationMode IdentificationMode,
    string Title,
    string Greeting,
    string AccentColor,
    WidgetPosition Position,
    string DefaultLocale,
    Guid? TelegramBotId,
    WidgetOptions? Options = null,
    Guid? WhatsAppChannelId = null);

public sealed record SetPasswordRequest(string Password);

public sealed record SetStatusRequest(OperatorStatus Status);

public sealed record GroupRequest(string Name);

public sealed record TagRequest(string Name);

/// <summary>
/// Виджет с кодом вставки. FileUrl — адрес опубликованного файла в S3 (если хранилище настроено),
/// ButtonIconUrl — адрес своей картинки кнопки для предпросмотра.
/// </summary>
public sealed record WidgetSettingsDto(WidgetView Widget, string EmbedCode, string? FileUrl, string? ButtonIconUrl);

/// <summary>Раздел «Настройки»: только администратор (п. 3.1 ТЗ).</summary>
internal static class SettingsEndpoints
{
    public const string AdminPolicy = "admin";

    public static RouteGroupBuilder MapSettingsEndpoints(this RouteGroupBuilder api)
    {
        var settings = api.MapGroup("/settings").RequireAuthorization(AdminPolicy);

        // Сайты и ключи
        settings.MapGet("/sites", (SiteSettingsService service, CancellationToken ct) => service.ListSitesAsync(ct));
        settings.MapPost("/sites", (CreateSiteRequest r, SiteSettingsService service, CancellationToken ct) =>
            service.CreateSiteAsync(r.Code ?? string.Empty, new SiteInput(r.Name, r.AllowedOrigins), ct));
        settings.MapPut("/sites/{id:guid}", (Guid id, SiteInput input, SiteSettingsService service, CancellationToken ct) =>
            service.UpdateSiteAsync(id, input, ct));
        settings.MapPost("/sites/{id:guid}/keys", (Guid id, SiteSettingsService service, CancellationToken ct) =>
            service.CreateKeyAsync(id, ct));
        settings.MapPost("/sites/{id:guid}/keys/{keyId:guid}/revoke",
            (Guid id, Guid keyId, SiteSettingsService service, CancellationToken ct) => service.RevokeKeyAsync(id, keyId, ct));

        // Виджеты
        settings.MapGet("/widgets", async (SiteSettingsService service, InternalSettings config, WidgetPublisher publisher,
            CancellationToken ct) => (await service.ListWidgetsAsync(ct)).Select(w => WithEmbed(w, config, publisher)));
        settings.MapPost("/widgets", async (CreateWidgetRequest r, SiteSettingsService service, InternalSettings config,
            WidgetPublisher publisher, CancellationToken ct) => WithEmbed(await service.CreateWidgetAsync(r.SiteId,
            new WidgetInput(r.Name, r.IdentificationMode, r.Title, r.Greeting, r.AccentColor, r.Position, r.DefaultLocale,
                r.TelegramBotId, r.Options, r.WhatsAppChannelId), ct), config, publisher));
        settings.MapPut("/widgets/{id:guid}", async (Guid id, WidgetInput input, SiteSettingsService service,
            InternalSettings config, WidgetPublisher publisher, CancellationToken ct) =>
            WithEmbed(await service.UpdateWidgetAsync(id, input, ct), config, publisher));
        settings.MapDelete("/widgets/{id:guid}", async (Guid id, SiteSettingsService service, CancellationToken ct) =>
        {
            await service.DeleteWidgetAsync(id, ct);
            return Results.NoContent();
        });
        // Своя картинка кнопки чата: multipart, поле file.
        settings.MapPost("/widgets/{id:guid}/button-icon", async (Guid id, HttpRequest request, SiteSettingsService service,
            InternalSettings config, WidgetPublisher publisher, CancellationToken ct) =>
        {
            if (!request.HasFormContentType)
                throw new DomainException(ErrorCodes.InvalidInput, "Send the image as multipart/form-data");
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file") ?? throw new DomainException(ErrorCodes.InvalidInput, "Choose an image");
            var upload = (await FormFiles.ReadAsync(new FormFileCollection { file }, SiteSettingsService.ButtonIconMaxBytes, ct))[0];
            return WithEmbed(await service.SetButtonIconAsync(id, upload, ct), config, publisher);
        });

        // Публикация виджета в S3: новая версия, история версий, откат
        settings.MapPost("/widgets/{id:guid}/publish", async (Guid id, ClaimsPrincipal user, WidgetPublisher publisher,
            SiteSettingsService service, InternalSettings config, CancellationToken ct) =>
        {
            await publisher.PublishAsync(id, UserId(user), ct);
            return WithEmbed((await service.ListWidgetsAsync(ct)).Single(w => w.Id == id), config, publisher);
        });
        settings.MapGet("/widgets/{id:guid}/versions", (Guid id, WidgetPublisher publisher, CancellationToken ct) =>
            publisher.VersionsAsync(id, ct));
        settings.MapPost("/widgets/{id:guid}/versions/{version:int}/rollback", async (Guid id, int version,
            ClaimsPrincipal user, WidgetPublisher publisher, SiteSettingsService service, InternalSettings config,
            CancellationToken ct) =>
        {
            await publisher.RollbackAsync(id, version, UserId(user), ct);
            return WithEmbed((await service.ListWidgetsAsync(ct)).Single(w => w.Id == id), config, publisher);
        });

        settings.MapGet("/channels/counts", (SiteSettingsService service, CancellationToken ct) =>
            service.CountOpenTicketsAsync(ct));

        // Компания: часовой пояс (напоминания «в 09:00», потом рабочее время и SLA)
        settings.MapGet("/company", (Relayo.Core.Company.CompanySettingsService service, CancellationToken ct) =>
            service.GetAsync(ct));
        settings.MapPut("/company", (Relayo.Core.Company.CompanySettingsInput input,
            Relayo.Core.Company.CompanySettingsService service, CancellationToken ct) => service.UpdateAsync(input, ct));

        // Active Directory (LDAP)
        settings.MapGet("/ldap", (DirectoryService service, CancellationToken ct) => service.GetAsync(ct));
        settings.MapPut("/ldap", (LdapSettingsInput input, DirectoryService service, CancellationToken ct) =>
            service.SaveAsync(input, ct));
        settings.MapPost("/ldap/check", (DirectoryService service, CancellationToken ct) => service.CheckAsync(ct));
        settings.MapPost("/ldap/sync", (DirectoryService service, CancellationToken ct) => service.SyncAsync(ct));

        // Telegram-боты
        settings.MapGet("/telegram-bots", (TelegramBotSettingsService service, CancellationToken ct) =>
            service.ListAsync(ct));
        settings.MapPost("/telegram-bots", (TelegramBotInput input, TelegramBotSettingsService service,
            CancellationToken ct) => service.CreateAsync(input, ct));
        settings.MapPut("/telegram-bots/{id:guid}", (Guid id, TelegramBotInput input, TelegramBotSettingsService service,
            CancellationToken ct) => service.UpdateAsync(id, input, ct));
        settings.MapDelete("/telegram-bots/{id:guid}", async (Guid id, TelegramBotSettingsService service,
            CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return Results.NoContent();
        });

        // Каналы WhatsApp
        settings.MapGet("/whatsapp-channels", (WhatsAppChannelService service, CancellationToken ct) =>
            service.ListAsync(ct));
        settings.MapPost("/whatsapp-channels", (WhatsAppChannelInput input, WhatsAppChannelService service,
            CancellationToken ct) => service.CreateAsync(input, ct));
        settings.MapPut("/whatsapp-channels/{id:guid}", (Guid id, WhatsAppChannelInput input, WhatsAppChannelService service,
            CancellationToken ct) => service.UpdateAsync(id, input, ct));
        settings.MapDelete("/whatsapp-channels/{id:guid}", async (Guid id, WhatsAppChannelService service,
            WhatsAppGateway gateway, ILogger<WhatsAppGateway> logger, CancellationToken ct) =>
        {
            var channel = await service.FindAsync(id, ct);
            // Номер выходит из WhatsApp. Если шлюз недоступен — канал всё равно удаляется: шлюз сам выйдет,
            // когда при следующем сообщении узнает, что канала нет.
            if (channel.Mode == WhatsAppMode.Gateway && gateway.IsConfigured)
            {
                try
                {
                    await gateway.LogoutAsync(id, ct);
                }
                catch (DomainException ex) when (ex.Code == ErrorCodes.WhatsAppGatewayUnavailable)
                {
                    logger.LogWarning("Could not log out WhatsApp channel {ChannelId}: {Error}", id, ex.Message);
                }
            }
            await service.DeleteAsync(id, ct);
            return Results.NoContent();
        });
        settings.MapWhatsAppConnectionEndpoints();
        settings.MapUsedeskEndpoints();

        // Почтовые каналы. Сохранение сразу проверяет подключение: результат виден на той же странице. Не настроенный канал
        // (нет сервера или пароля) сохраняется без проверки.
        settings.MapGet("/email-channels", (EmailChannelService service, CancellationToken ct) => service.ListAsync(ct));
        settings.MapPost("/email-channels", async (EmailChannelInput input, EmailChannelService service,
            EmailChannelChecker checker, CancellationToken ct) =>
        {
            var view = await service.CreateAsync(input, ct);
            return view.IsConfigured ? await checker.CheckAsync(view.Id, ct) : view;
        });
        settings.MapPut("/email-channels/{id:guid}", async (Guid id, EmailChannelInput input, EmailChannelService service,
            EmailChannelChecker checker, CancellationToken ct) =>
        {
            var view = await service.UpdateAsync(id, input, ct);
            return view.IsConfigured ? await checker.CheckAsync(id, ct) : view;
        });
        settings.MapPost("/email-channels/{id:guid}/check", (Guid id, EmailChannelChecker checker, CancellationToken ct) =>
            checker.CheckAsync(id, ct));
        settings.MapDelete("/email-channels/{id:guid}", async (Guid id, EmailChannelService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return Results.NoContent();
        });

        // Пользователи
        settings.MapGet("/users", (UserAdminService service, CancellationToken ct) => service.ListAsync(ct));
        settings.MapPost("/users", (NewUserInput input, UserAdminService service, CancellationToken ct) =>
            service.CreateLocalAsync(input, ct));
        settings.MapPut("/users/{id:guid}", (Guid id, UserUpdateInput input, ClaimsPrincipal user,
            UserAdminService service, CancellationToken ct) => service.UpdateAsync(id, UserId(user), input, ct));
        settings.MapPut("/users/{id:guid}/status", (Guid id, SetStatusRequest r, UserAdminService service, CancellationToken ct) =>
            service.SetStatusAsync(id, r.Status, ct));
        settings.MapDelete("/users/{id:guid}", async (Guid id, ClaimsPrincipal user, UserAdminService service,
            CancellationToken ct) =>
        {
            await service.DeleteAsync(id, UserId(user), ct);
            return Results.NoContent();
        });

        // Группы агентов (отделы)
        settings.MapGet("/groups", (UserAdminService service, CancellationToken ct) => service.ListGroupsAsync(ct));
        settings.MapPost("/groups", (GroupRequest r, UserAdminService service, CancellationToken ct) =>
            service.CreateGroupAsync(r.Name, ct));
        settings.MapPut("/groups/{id:guid}", (Guid id, GroupRequest r, UserAdminService service, CancellationToken ct) =>
            service.RenameGroupAsync(id, r.Name, ct));
        settings.MapDelete("/groups/{id:guid}", async (Guid id, UserAdminService service, CancellationToken ct) =>
        {
            await service.DeleteGroupAsync(id, ct);
            return Results.NoContent();
        });

        // Теги: справочник. Ставят теги тикетам сотрудники (карточка) и правила.
        settings.MapGet("/tags", (Relayo.Core.Tags.TagService service, CancellationToken ct) => service.ListAsync(ct));
        settings.MapPost("/tags", (TagRequest r, Relayo.Core.Tags.TagService service, CancellationToken ct) =>
            service.CreateAsync(r.Name, ct));
        settings.MapPut("/tags/{id:guid}", (Guid id, TagRequest r, Relayo.Core.Tags.TagService service, CancellationToken ct) =>
            service.RenameAsync(id, r.Name, ct));
        settings.MapDelete("/tags/{id:guid}", async (Guid id, Relayo.Core.Tags.TagService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return Results.NoContent();
        });

        // Политики SLA: по умолчанию одна, остальные ставят правила.
        settings.MapGet("/sla", (Relayo.Core.Sla.SlaService service, CancellationToken ct) => service.ListAsync(ct));
        settings.MapGet("/sla/{id:guid}", (Guid id, Relayo.Core.Sla.SlaService service, CancellationToken ct) => service.GetAsync(id, ct));
        settings.MapPost("/sla", (Relayo.Core.Sla.SlaPolicyInput input, Relayo.Core.Sla.SlaService service, CancellationToken ct) =>
            service.CreateAsync(input, ct));
        settings.MapPut("/sla/order", (IReadOnlyList<Guid> order, Relayo.Core.Sla.SlaService service, CancellationToken ct) =>
            service.ReorderAsync(order, ct));
        settings.MapPut("/sla/{id:guid}", (Guid id, Relayo.Core.Sla.SlaPolicyInput input, Relayo.Core.Sla.SlaService service,
            CancellationToken ct) => service.UpdateAsync(id, input, ct));
        settings.MapDelete("/sla/{id:guid}", async (Guid id, Relayo.Core.Sla.SlaService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return Results.NoContent();
        });

        settings.MapPost("/users/{id:guid}/password", async (Guid id, SetPasswordRequest r, UserAdminService service,
            CancellationToken ct) =>
        {
            await service.SetPasswordAsync(id, r.Password, ct);
            return Results.NoContent();
        });

        // Доп. поля тикета
        settings.MapGet("/ticket-fields", (TicketFieldService service, CancellationToken ct) => service.ListAsync(ct));
        settings.MapGet("/ticket-fields/{id:guid}", (Guid id, TicketFieldService service, CancellationToken ct) =>
            service.GetAsync(id, ct));
        settings.MapPost("/ticket-fields", (TicketFieldInput input, TicketFieldService service, CancellationToken ct) =>
            service.CreateAsync(input, ct));
        settings.MapPut("/ticket-fields/{id:guid}", (Guid id, TicketFieldInput input, TicketFieldService service,
            CancellationToken ct) => service.UpdateAsync(id, input, ct));
        settings.MapPut("/ticket-fields/order", (IReadOnlyList<Guid> order, TicketFieldService service, CancellationToken ct) =>
            service.ReorderAsync(order, ct));
        settings.MapDelete("/ticket-fields/{id:guid}", async (Guid id, TicketFieldService service, CancellationToken ct) =>
        {
            await service.DeleteAsync(id, ct);
            return Results.NoContent();
        });

        return api;
    }

    /// <summary>
    /// Код вставки — одна строка на опубликованный файл widget_&lt;ключ&gt;.js в S3 (п. 3.5 ТЗ).
    /// Без S3 — прямое подключение ядра с публичного сервиса: виджет тогда берёт настройки по API.
    /// </summary>
    private static WidgetSettingsDto WithEmbed(WidgetView widget, InternalSettings config, WidgetPublisher publisher)
    {
        var fileUrl = publisher.FileUrl(widget.PublicKey);
        var embed = fileUrl is not null
            ? $"""<script async src="{fileUrl}"></script>"""
            : $"""<script async src="{config.PublicBaseUrl.TrimEnd('/')}/widget/core.js" data-relayo-widget="{widget.Id}"></script>""";
        return new(widget, embed, fileUrl, widget.Options.ButtonIcon is { } icon ? publisher.WidgetFileUrl(icon) : null);
    }

    private static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(TokenService.SubjectClaim)!);
}
