using System.Net;
using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Relayo.Core.Conversations;
using Relayo.Core.Data;
using Relayo.Core.Files;

namespace Relayo.Core.Channels;

/// <summary>
/// Письмо для отправки по SMTP, собранное в момент ответа: адреса, тема, цепочка, текст и HTML. Отправляет внутренний
/// сервис из очереди; файлы — по ключам в S3.
/// </summary>
/// <param name="MessageId">Сообщение тикета с этим ответом.</param>
/// <param name="HeaderMessageId">Message-ID письма (без скобок): по нему ответ клиента найдёт тикет.</param>
/// <param name="FromName">Имя отправителя: псевдоним оператора или имя канала у автоответа.</param>
/// <param name="Automatic">Автоответ правила: заголовок Auto-Submitted, чтобы автоответчик клиента не отвечал.</param>
public sealed record OutgoingEmail(
    Guid ChannelId,
    Guid TicketId,
    Guid MessageId,
    string HeaderMessageId,
    string FromName,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    string Subject,
    string? InReplyTo,
    IReadOnlyList<string> References,
    string Text,
    string Html,
    IReadOnlyList<StoredFile> Files,
    bool Automatic);

/// <summary>
/// Ответ письмом (п. 3.4 ТЗ): кому — отправителю последнего письма клиента, копия — остальным его адресатам (кроме
/// ящиков канала), тема — «Re: [#номер] тема тикета», цепочка — In-Reply-To / References на это письмо. С настройкой
/// канала «отправлять цитату» под ответом — процитированное письмо клиента. Письмо сохраняется в <see cref="EmailMessage"/>
/// (исходящее): ответ клиента на него находит тикет по Message-ID.
/// </summary>
public sealed class EmailReplyService(RelayoDbContext db, TimeProvider time)
{
    public const int MaxReferences = 20;

    /// <summary>
    /// Ящик, через который отвечать: тот, на который пришло последнее письмо клиента в тикете. null — писем в тикете нет.
    /// Выключенный или удалённый ящик — ошибка: ответ иначе пропал бы.
    /// </summary>
    public async Task<EmailChannel?> ReplyChannelAsync(Guid ticketId, CancellationToken ct)
    {
        var channelId = await LastIncoming(ticketId).Select(m => (Guid?)m.ChannelId).FirstOrDefaultAsync(ct);
        if (channelId is null)
            return null;
        var channel = await db.EmailChannels.AsNoTracking().SingleOrDefaultAsync(c => c.Id == channelId, ct);
        if (channel is not { IsEnabled: true })
            throw new DomainException(ErrorCodes.InvalidInput,
                $"The mailbox {(channel?.Imap.Email ?? "of this request")} is disabled: enable it to reply by email");
        return channel;
    }

    /// <summary>
    /// Собирает письмо-ответ на сообщение оператора (или автоответ) и добавляет исходящее <see cref="EmailMessage"/>.
    /// Сохраняет вызывающий вместе с сообщением.
    /// </summary>
    /// <param name="messageId">Сообщение тикета с ответом.</param>
    /// <param name="body">Текст письма (у автоответа — с пунктами меню списком).</param>
    public async Task<OutgoingEmail> ComposeAsync(EmailChannel channel, Ticket ticket, Guid messageId, string body, string? operatorAlias,
        IReadOnlyList<StoredFile> files, CancellationToken ct)
    {
        var incoming = await LastIncoming(ticket.Id).FirstAsync(ct);
        var ours = new HashSet<string>([channel.Imap.Email, channel.Smtp.Email], StringComparer.OrdinalIgnoreCase);
        var client = Parse(incoming.From).FirstOrDefault()
                     ?? throw new DomainException(ErrorCodes.InvalidInput, "The client's email address is unknown: reply from the mailbox");
        // Остальные адресаты письма клиента (кроме ящиков канала и самого клиента) — в копию, как «ответить всем».
        var cc = Parse(incoming.To).Concat(Parse(incoming.Cc))
            .Where(a => !ours.Contains(a.Address) && !a.Address.Equals(client.Address, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(a => a.Address.ToLowerInvariant()).Select(a => a.ToString()).ToList();

        var subjectBase = ticket.Subject ?? EmailText.CleanSubject(incoming.Subject) ?? $"Request #{ticket.Number}";
        var subject = $"Re: [#{ticket.Number}] {subjectBase}";
        var references = (incoming.References ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Append(incoming.HeaderMessageId).Distinct().TakeLast(MaxReferences).ToList();
        var domain = channel.Smtp.Email[(channel.Smtp.Email.IndexOf('@') + 1)..];
        var headerId = $"relayo.{messageId:N}@{domain}";

        var text = body;
        var html = Html(body);
        if (channel.Quoting == EmailQuoting.SendToClient && incoming.MessageId is { } quotedId
            && await db.Messages.AsNoTracking().Where(m => m.Id == quotedId).Select(m => new { m.Text, m.CreatedAt }).FirstOrDefaultAsync(ct) is { } quoted)
        {
            var header = $"{quoted.CreatedAt:dd.MM.yyyy HH:mm} UTC, {incoming.From}:";
            text += $"\n\n{header}\n" + string.Join('\n', quoted.Text.Split('\n').Select(l => "> " + l));
            html += $"<br><div>{WebUtility.HtmlEncode(header)}</div><blockquote style=\"margin:0 0 0 .8ex;border-left:1px solid #ccc;padding-left:1ex\">{Html(quoted.Text)}</blockquote>";
        }

        var fromName = operatorAlias ?? channel.Name;
        db.EmailMessages.Add(new EmailMessage(channel.Id, ticket.Id, messageId, EmailDirection.Outgoing, headerId,
            incoming.HeaderMessageId, references, EmailConversationService.Address(fromName, channel.Smtp.Email), [client.ToString()], cc,
            subject, html, time.GetUtcNow()));
        return new OutgoingEmail(channel.Id, ticket.Id, messageId, headerId, fromName, [client.ToString()], cc, subject,
            incoming.HeaderMessageId, references, text, html, files, Automatic: operatorAlias is null);
    }

    /// <summary>
    /// Письмо не ушло окончательно (адрес не существует, сервер отказал): операторы видят в тикете служебную пометку.
    /// Возвращает её (для realtime) или null, если тикета уже нет.
    /// </summary>
    public async Task<(Guid TicketId, OperatorMessageView Note)?> RecordFailureAsync(Guid messageId, string reason, CancellationToken ct)
    {
        var sent = await db.EmailMessages.AsNoTracking().FirstOrDefaultAsync(m => m.MessageId == messageId, ct);
        if (sent is null)
            return null;
        var ticket = await db.Tickets.Include(t => t.Chats).SingleOrDefaultAsync(t => t.Id == sent.TicketId, ct);
        var chat = ticket?.Chats.OrderBy(c => c.CreatedAt).FirstOrDefault();
        var identityId = chat is null
            ? null
            : await db.Messages.Where(m => m.ChatId == chat.Id && m.Author == MessageAuthor.Client)
                .OrderByDescending(m => m.CreatedAt).Select(m => m.VisitorIdentityId).FirstOrDefaultAsync(ct);
        if (ticket is null || chat is null || identityId is not { } identity)
            return null;
        var now = time.GetUtcNow();
        var note = Message.System(chat, identity, Channel.Email, $"The email to {sent.To} was not delivered: {reason}", now);
        db.Messages.Add(note);
        chat.OnMessage(now);
        await db.SaveChangesAsync(ct);
        return (ticket.Id, new OperatorMessageView(note.Id, chat.Id, note.Author, null, note.Text, note.CreatedAt, note.Channel));
    }

    private IQueryable<EmailMessage> LastIncoming(Guid ticketId) =>
        db.EmailMessages.AsNoTracking().Where(m => m.TicketId == ticketId && m.Direction == EmailDirection.Incoming)
            .OrderByDescending(m => m.CreatedAt);

    /// <summary>«Имя &lt;адрес&gt;, адрес» → адреса; неразборчивые пропускаются.</summary>
    internal static IReadOnlyList<MailAddress> Parse(string? list)
    {
        if (string.IsNullOrWhiteSpace(list))
            return [];
        var result = new List<MailAddress>();
        // Запятая бывает внутри имени в кавычках: делим по запятым вне кавычек.
        var parts = new List<string>();
        var quoted = false;
        var start = 0;
        for (var i = 0; i < list.Length; i++)
        {
            if (list[i] == '"')
                quoted = !quoted;
            else if (list[i] == ',' && !quoted)
            {
                parts.Add(list[start..i]);
                start = i + 1;
            }
        }
        parts.Add(list[start..]);
        foreach (var part in parts.Select(p => p.Trim()).Where(p => p.Length > 0))
            if (MailAddress.TryCreate(part, out var address))
                result.Add(address);
        return result;
    }

    /// <summary>Текст ответа → HTML: экранирование, переносы строк, ссылки остаются текстом.</summary>
    internal static string Html(string text) =>
        "<div>" + string.Join("<br>", text.Replace("\r\n", "\n").Split('\n').Select(WebUtility.HtmlEncode)) + "</div>";
}
