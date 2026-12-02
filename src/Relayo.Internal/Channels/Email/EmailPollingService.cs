using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using Microsoft.EntityFrameworkCore;
using MimeKit;
using Relayo.Core;
using Relayo.Core.Channels;
using Relayo.Core.Conversations;
using Relayo.Core.Data;
using Relayo.Core.Files;
using Relayo.Internal.Configuration;
using Relayo.Internal.Messaging;
using Relayo.ServiceDefaults.Redis;
using StackExchange.Redis;

namespace Relayo.Internal.Channels.Email;

/// <summary>
/// Приём писем: раз в <see cref="InternalSettings.EmailPollInterval"/> читает «Входящие» каждого включённого почтового
/// канала и превращает новые письма в тикеты (<see cref="EmailConversationService"/>). Ящик не меняется: Relayo не ставит
/// «прочитано» и не переносит письма, а помнит UID последнего прочитанного (решение пользователя: до переключения ящик
/// читает и Usedesk). Старые письма не забираются — только пришедшие после включения канала.
/// При нескольких экземплярах ящики читает тот, кто держит аренду в Redis; повтор письма отсекает Message-ID.
/// </summary>
internal sealed class EmailPollingService(
    IServiceScopeFactory scopes,
    InternalSettings settings,
    TimeProvider time,
    ILogger<EmailPollingService> logger,
    IConnectionMultiplexer? redis = null) : BackgroundService
{
    /// <summary>Сколько писем забирать за один опрос ящика: остальные — в следующий.</summary>
    internal const int BatchSize = 50;

    /// <summary>Письмо больше этого не скачивается целиком: в тикет попадает пометка (читать в почте).</summary>
    internal const long MaxMessageBytes = 30L * 1024 * 1024;

    private static readonly TimeSpan LeaseTtl = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var interval = settings.EmailPollInterval ?? TimeSpan.FromSeconds(30);
        var lease = redis is null ? null : new RedisLease(redis, "email-polling", LeaseTtl);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    if (lease is null || await lease.TryAcquireOrRenewAsync())
                        await PollAllAsync(stop);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning("Email polling failed: {Error}", ex.Message);
                }
                await Task.Delay(interval, time, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // остановка сервиса
        }
        finally
        {
            if (lease is not null)
                await lease.ReleaseAsync();
        }
    }

    private async Task PollAllAsync(CancellationToken ct)
    {
        List<Guid> channels;
        await using (var scope = scopes.CreateAsyncScope())
            channels = await scope.ServiceProvider.GetRequiredService<RelayoDbContext>().EmailChannels.AsNoTracking()
                .Where(c => c.IsEnabled).Select(c => c.Id).ToListAsync(ct);
        foreach (var id in channels)
            await PollChannelAsync(id, ct);
    }

    /// <summary>Один ящик: новые письма по порядку UID. Итог (или ошибка подключения) — на странице канала.</summary>
    internal async Task PollChannelAsync(Guid channelId, CancellationToken ct)
    {
        string? error = null;
        MailServerCredentials? imap = null;
        try
        {
            await using (var scope = scopes.CreateAsyncScope())
                (imap, _) = await scope.ServiceProvider.GetRequiredService<EmailChannelService>().GetCredentialsAsync(channelId, ct);

            using var client = new ImapClient { Timeout = (int)EmailChannelChecker.Timeout.TotalMilliseconds };
            await client.ConnectAsync(imap.Host, imap.Port, EmailChannelChecker.SocketOptions(imap.Security), ct);
            await client.AuthenticateAsync(imap.Login, imap.Password, ct);
            var inbox = client.Inbox;
            await inbox.OpenAsync(FolderAccess.ReadOnly, ct);

            var uidNext = inbox.UidNext?.Id ?? 1;
            var after = await UpdateChannelAsync(channelId, c => c.StartReading(inbox.UidValidity, uidNext), ct);
            if (after is null)
                return;
            if (uidNext - 1 > after)
            {
                var uids = (await inbox.SearchAsync(SearchQuery.Uids(new UniqueIdRange(new UniqueId((uint)after + 1), UniqueId.MaxValue)), ct))
                    .Where(u => u.Id > after).OrderBy(u => u.Id).Take(BatchSize).ToList();
                if (uids.Count > 0)
                {
                    var sizes = (await inbox.FetchAsync(uids, MessageSummaryItems.UniqueId | MessageSummaryItems.Size, ct))
                        .ToDictionary(s => s.UniqueId, s => (long)(s.Size ?? 0));
                    foreach (var uid in uids)
                    {
                        if (!await ReceiveOneAsync(channelId, inbox, uid, sizes.GetValueOrDefault(uid), ct))
                            break;
                    }
                }
            }
            await client.DisconnectAsync(true, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            error = ex is DomainException || imap is null ? ex.Message : EmailChannelChecker.Describe(ex, imap);
            logger.LogWarning("Email channel {ChannelId}: could not read the mailbox: {Error}", channelId, ex.Message);
        }
        await UpdateChannelAsync(channelId, c =>
        {
            c.RecordPoll(error, time.GetUtcNow());
            return 0;
        }, ct);
    }

    /// <summary>
    /// Письмо в тикет. false — остановить опрос ящика (сбой БД или хранилища: письмо возьмём в следующий раз);
    /// письмо, которое не разобрать, пропускается с записью в лог, чтобы не застрять на нём.
    /// </summary>
    private async Task<bool> ReceiveOneAsync(Guid channelId, IMailFolder inbox, UniqueId uid, long size, CancellationToken ct)
    {
        EmailIncoming? mail = null;
        try
        {
            if (size > MaxMessageBytes)
            {
                var headers = await inbox.GetHeadersAsync(uid, ct);
                mail = EmailParser.FromHeaders(headers, uid, inbox.UidValidity,
                    $"[The email is {size / 1024 / 1024} MB: too large to show here, open it in the mailbox]");
            }
            else
                mail = EmailParser.Parse(await inbox.GetMessageAsync(uid, ct), uid, inbox.UidValidity);
        }
        catch (Exception ex) when (ex is FormatException or ParseException or InvalidOperationException)
        {
            logger.LogWarning("Email channel {ChannelId}: email UID {Uid} could not be read and is skipped: {Error}", channelId, uid.Id, ex.Message);
        }

        try
        {
            if (mail is not null)
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<RelayoDbContext>();
                var channel = await db.EmailChannels.AsNoTracking().SingleOrDefaultAsync(c => c.Id == channelId && c.IsEnabled, ct);
                if (channel is null)
                    return false;
                var posted = await scope.ServiceProvider.GetRequiredService<EmailConversationService>().ReceiveAsync(channel, mail, ct);
                if (posted is not null)
                {
                    await scope.ServiceProvider.GetRequiredService<ConversationEvents>().ClientMessagePostedAsync(posted, Channel.Email, ct);
                    logger.LogInformation("Email channel {ChannelId}: email UID {Uid} from {From} → ticket {TicketId}{Created}",
                        channelId, uid.Id, mail.FromAddress, posted.TicketId, posted.TicketCreated ? " (new)" : "");
                }
            }
            await UpdateChannelAsync(channelId, c =>
            {
                c.Advance(uid.Id);
                return 0;
            }, ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError("Email channel {ChannelId}: email UID {Uid} was not saved, will retry: {Error}", channelId, uid.Id, ex.ToString());
            return false;
        }
    }

    /// <summary>Меняет состояние канала и сохраняет; null — канал выключили или удалили.</summary>
    private async Task<long?> UpdateChannelAsync(Guid channelId, Func<EmailChannel, long> change, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RelayoDbContext>();
        var channel = await db.EmailChannels.SingleOrDefaultAsync(c => c.Id == channelId, ct);
        if (channel is null)
            return null;
        var result = change(channel);
        await db.SaveChangesAsync(ct);
        return channel.IsEnabled ? result : null;
    }
}
