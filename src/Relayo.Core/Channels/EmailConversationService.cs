using Microsoft.EntityFrameworkCore;
using Relayo.Core.Clients;
using Relayo.Core.Conversations;
using Relayo.Core.Data;
using Relayo.Core.Files;

namespace Relayo.Core.Channels;

/// <summary>Письмо клиента, как его прочитал внутренний сервис из ящика.</summary>
/// <param name="MessageId">Message-ID без скобок (у письма без него — придуманный из UID и даты).</param>
/// <param name="ThreadIds">In-Reply-To и References: Message-ID писем цепочки.</param>
/// <param name="Text">Текстовая часть письма (или текст из HTML).</param>
/// <param name="Automatic">Письмо автоответчика или рассылки (Auto-Submitted, Precedence, no-reply): правила на него не отвечают.</param>
public sealed record EmailIncoming(
    string MessageId,
    string? InReplyTo,
    IReadOnlyList<string> ThreadIds,
    string FromAddress,
    string? FromName,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    string? Subject,
    string Text,
    string? Html,
    IReadOnlyList<FileUpload> Files,
    DateTimeOffset Date,
    bool Automatic = false);

/// <summary>
/// Приём писем в тикеты, как в Usedesk (решение пользователя): новое письмо — новый тикет с темой письма; ответ клиента
/// на письмо тикета (In-Reply-To / References или «[#номер]» в теме) — в тот же тикет; ответ на закрытый тикет — новый
/// тикет (закрытый не переоткрывается). Пересланное письмо («Fwd:») с <see cref="EmailChannel.ForwardCreatesTicket"/> —
/// всегда новый тикет. Клиент — по адресу отправителя на сайте канала.
/// </summary>
public sealed class EmailConversationService(
    RelayoDbContext db,
    WidgetConversationService conversations,
    AttachmentService attachments,
    TimeProvider time)
{
    /// <summary>
    /// ClientMessageId письма автоответчика или рассылки: по нему правила не отвечают автоответом (иначе два автоответчика
    /// переписывались бы бесконечно). У обычного письма — «mail:».
    /// </summary>
    public const string AutomaticPrefix = "mail-auto:";

    /// <summary>
    /// null — письмо уже принято (повтор) или пропущено (письмо самого ящика). Файлы кладутся в S3 до транзакции;
    /// неподходящий файл не теряет письмо — оператор видит пометку.
    /// </summary>
    public async Task<PostedVisitorMessage?> ReceiveAsync(EmailChannel channel, EmailIncoming mail, CancellationToken ct)
    {
        var hash = EmailMessage.Hash(mail.MessageId);
        if (await db.EmailMessages.AnyAsync(m => m.ChannelId == channel.Id && m.HeaderHash == hash, ct))
            return null;
        // Письмо, отправленное с этого же ящика (ответ оператора в «Входящих» или петля автоответов), — не от клиента.
        if (string.Equals(mail.FromAddress, channel.Imap.Email, StringComparison.OrdinalIgnoreCase)
            || string.Equals(mail.FromAddress, channel.Smtp.Email, StringComparison.OrdinalIgnoreCase))
            return null;

        var notes = new List<string>();
        var files = new List<StoredFile>();
        foreach (var file in mail.Files)
        {
            try
            {
                files.AddRange(await attachments.StoreAsync([file], ct));
            }
            catch (DomainException ex)
            {
                notes.Add($"[Attachment {file.FileName}: {ex.Message}]");
            }
        }
        var body = EmailText.StripQuoted(mail.Text);
        var text = string.Join("\n\n", new[] { body }.Concat(notes).Where(t => t.Length > 0));
        if (text.Length == 0 && files.Count == 0)
            text = "[Empty email]";
        if (text.Length > Message.TextMaxLength)
            text = text[..(Message.TextMaxLength - 1)] + "…";

        var now = time.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var identity = await GetOrCreateIdentityAsync(channel, mail, now, ct);
        var clientId = identity.ClientId!.Value;
        await conversations.LockClientAsync(clientId, ct);
        // Повтор под блокировкой: два экземпляра могли прочитать одно письмо одновременно.
        if (await db.EmailMessages.AnyAsync(m => m.ChannelId == channel.Id && m.HeaderHash == hash, ct))
            return null;

        var ticket = await ThreadTicketAsync(channel, mail, clientId, ct);
        var ticketCreated = false;
        Chat chat;
        if (ticket is null)
        {
            ticket = Ticket.Open(clientId, now);
            ticket.SetSubject(Subject(mail.Subject), now);
            db.Tickets.Add(ticket);
            chat = Chat.Start(ticket, verified: false, now);
            ticketCreated = true;
        }
        else
        {
            // У почтового тикета одна переписка: письма идут в его первый чат.
            chat = ticket.Chats.OrderBy(c => c.CreatedAt).First();
        }

        var message = Message.FromClient(chat, identity.Id, Channel.Email, text, $"{(mail.Automatic ? AutomaticPrefix : "mail:")}{hash[..32]}", now);
        db.Messages.Add(message);
        var views = attachments.Attach(message, files);
        chat.OnMessage(now);
        ticket.OnClientMessage(AttachmentService.Preview(text, files), Channel.Email, now);
        identity.Touch(now);
        db.EmailMessages.Add(new EmailMessage(channel.Id, ticket.Id, message.Id, EmailDirection.Incoming, mail.MessageId,
            mail.InReplyTo, mail.ThreadIds, Address(mail.FromName, mail.FromAddress), mail.To, mail.Cc, mail.Subject, mail.Html, now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new PostedVisitorMessage(WidgetConversationService.ToView(message, null, views), ticket.Id, ticketCreated,
            await conversations.GetRecipientsAsync(chat, ct));
    }

    /// <summary>
    /// Тикет цепочки: письмо, на которое отвечает клиент (In-Reply-To, References), или «[#номер]» в теме — если этот
    /// тикет того же клиента. Закрытый не продолжается (новый тикет), пересланное — по настройке канала.
    /// </summary>
    private async Task<Ticket?> ThreadTicketAsync(EmailChannel channel, EmailIncoming mail, Guid clientId, CancellationToken ct)
    {
        if (channel.ForwardCreatesTicket && EmailText.IsForward(mail.Subject))
            return null;
        Guid? ticketId = null;
        var hashes = mail.ThreadIds.Append(mail.InReplyTo).OfType<string>().Where(id => id.Length > 0)
            .Select(EmailMessage.Hash).Distinct().ToList();
        if (hashes.Count > 0)
            ticketId = await db.EmailMessages.Where(m => hashes.Contains(m.HeaderHash))
                .OrderByDescending(m => m.CreatedAt).Select(m => (Guid?)m.TicketId).FirstOrDefaultAsync(ct);
        if (ticketId is null && EmailText.TicketNumber(mail.Subject) is { } number)
            ticketId = await db.Tickets.Where(t => t.Number == number && t.ClientId == clientId).Select(t => (Guid?)t.Id)
                .FirstOrDefaultAsync(ct);
        if (ticketId is not { } id)
            return null;
        var ticket = await db.Tickets.Include(t => t.Chats).SingleOrDefaultAsync(t => t.Id == id, ct);
        // Объединённый тикет продолжается в том, куда его влили.
        while (ticket?.MergedIntoId is { } into)
            ticket = await db.Tickets.Include(t => t.Chats).SingleOrDefaultAsync(t => t.Id == into, ct);
        return ticket is { IsOpen: true, Chats.Count: > 0 } ? ticket : null;
    }

    private async Task<ClientIdentity> GetOrCreateIdentityAsync(EmailChannel channel, EmailIncoming mail, DateTimeOffset now,
        CancellationToken ct)
    {
        var externalId = ClientIdentity.EmailExternalId(channel.SiteId, mail.FromAddress);
        var identity = await FindIdentityAsync(externalId, ct);
        if (identity is null)
        {
            // Два первых письма подряд не должны создать двух клиентов.
            await db.LockAsync("email:" + externalId, ct);
            identity = await FindIdentityAsync(externalId, ct);
        }
        if (identity is null)
        {
            identity = ClientIdentity.CreateEmail(channel.SiteId, channel.Id, mail.FromAddress, now);
            db.ClientIdentities.Add(identity);
        }
        identity.UseChannel(channel.Id);
        identity.SetDisplayName(Address(mail.FromName, mail.FromAddress));
        if (identity.Client is null)
        {
            var client = Client.CreateAnonymous(identity.SiteId, now);
            db.Clients.Add(client);
            identity.AttachTo(client, verified: false);
        }
        identity.Client!.SetDisplayNameIfEmpty(string.IsNullOrWhiteSpace(mail.FromName) ? mail.FromAddress : mail.FromName.Trim());
        await db.SaveChangesAsync(ct);
        return identity;
    }

    private Task<ClientIdentity?> FindIdentityAsync(string externalId, CancellationToken ct) =>
        db.ClientIdentities.Include(i => i.Client)
            .SingleOrDefaultAsync(i => i.Type == IdentityType.Email && i.ExternalId == externalId, ct);

    /// <summary>«Иван Петров &lt;ivan@example.com&gt;» или просто адрес.</summary>
    internal static string Address(string? name, string address) =>
        string.IsNullOrWhiteSpace(name) || name.Trim() == address ? address : $"{name.Trim()} <{address}>";

    private static string? Subject(string? subject)
    {
        var clean = EmailText.CleanSubject(subject) ?? subject?.Trim();
        if (string.IsNullOrEmpty(clean))
            return null;
        return clean.Length <= Ticket.SubjectMaxLength ? clean : clean[..(Ticket.SubjectMaxLength - 1)] + "…";
    }
}
