using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Relayo.Core.Channels;
using Relayo.Core.Sites;
using Relayo.Internal.Realtime;
using Wolverine;

namespace Relayo.Internal.Channels.Email;

/// <summary>Письмо в очереди отправки: собрано в момент ответа, файлы — по ключам в S3.</summary>
public sealed record SendEmailMessage(OutgoingEmail Email);

/// <summary>Временный сбой SMTP (сеть, 4xx): Wolverine повторит отправку с паузой.</summary>
public sealed class EmailRetryException(string message, Exception inner) : Exception(message, inner);

/// <summary>Исходящие письма: durable-очередь, переживает перезапуск сервиса.</summary>
public sealed class EmailOutbox(IMessageBus bus)
{
    public const string QueueName = "email-outgoing";

    public ValueTask SendAsync(OutgoingEmail email) => bus.PublishAsync(new SendEmailMessage(email));
}

/// <summary>
/// Отправка письма через SMTP канала. Временные сбои (сеть, ответ 4xx) — повтор с паузой; окончательный отказ (адрес не
/// существует, 5xx) — служебная пометка в тикете «письмо не доставлено», операторы видят её сразу.
/// </summary>
public sealed class SendEmailMessageHandler(
    EmailChannelService channels,
    EmailReplyService replies,
    IFileStorage storage,
    OperatorNotifier operators,
    ILogger<SendEmailMessageHandler> logger)
{
    public async Task Handle(SendEmailMessage command, CancellationToken ct)
    {
        var email = command.Email;
        MailServerCredentials smtp;
        try
        {
            (_, smtp) = await channels.GetCredentialsAsync(email.ChannelId, ct);
        }
        catch (Core.DomainException ex)
        {
            // Канал удалили или в нём больше нет сервера и пароля.
            await FailAsync(email, ex.Message, ct);
            return;
        }

        var message = await BuildAsync(email, smtp.Email, ct);
        try
        {
            using var client = new SmtpClient { Timeout = (int)EmailChannelChecker.Timeout.TotalMilliseconds };
            await client.ConnectAsync(smtp.Host, smtp.Port, EmailChannelChecker.SocketOptions(smtp.Security), ct);
            if (client.AuthenticationMechanisms.Count > 0)
                await client.AuthenticateAsync(smtp.Login, smtp.Password, ct);
            await client.SendAsync(message, ct);
            await client.DisconnectAsync(true, ct);
            logger.LogInformation("Email for ticket {TicketId} sent to {To} via {Host}", email.TicketId, string.Join(", ", email.To), smtp.Host);
        }
        catch (SmtpCommandException ex) when ((int)ex.StatusCode >= 500)
        {
            // Сервер окончательно отказал (адреса нет, письмо отклонено): повтор не поможет.
            await FailAsync(email, $"the mail server refused: {ex.Message}", ct);
        }
        catch (AuthenticationException)
        {
            await FailAsync(email, "wrong SMTP username or password of the channel", ct);
        }
        catch (Exception ex) when (ex is SmtpCommandException or SmtpProtocolException or SocketException or IOException
                                       or TimeoutException or SslHandshakeException or ServiceNotConnectedException)
        {
            logger.LogWarning("Email for ticket {TicketId} not sent yet, will retry: {Error}", email.TicketId, ex.Message);
            throw new EmailRetryException(ex.Message, ex);
        }
    }

    private async Task<MimeMessage> BuildAsync(OutgoingEmail email, string fromAddress, CancellationToken ct)
    {
        var message = new MimeMessage { Subject = email.Subject, MessageId = email.HeaderMessageId };
        message.From.Add(new MailboxAddress(email.FromName, fromAddress));
        foreach (var to in email.To)
            message.To.Add(MailboxAddress.Parse(to));
        foreach (var cc in email.Cc)
            message.Cc.Add(MailboxAddress.Parse(cc));
        if (email.InReplyTo is { } inReplyTo)
            message.InReplyTo = inReplyTo;
        foreach (var reference in email.References)
            message.References.Add(reference);
        // Автоответ правила: автоответчик клиента на него не отвечает (RFC 3834).
        if (email.Automatic)
            message.Headers.Add(HeaderId.AutoSubmitted, "auto-replied");

        var body = new BodyBuilder { TextBody = email.Text, HtmlBody = email.Html };
        foreach (var file in email.Files)
            body.Attachments.Add(file.FileName, await storage.ReadAttachmentAsync(file.StorageKey, ct), ContentType.Parse(file.ContentType));
        message.Body = body.ToMessageBody();
        return message;
    }

    private async Task FailAsync(OutgoingEmail email, string reason, CancellationToken ct)
    {
        logger.LogWarning("Email for ticket {TicketId} to {To} was not delivered: {Reason}", email.TicketId, string.Join(", ", email.To), reason);
        if (await replies.RecordFailureAsync(email.MessageId, reason, ct) is { } note)
            await operators.MessageCreatedAsync(note.TicketId, note.Note);
    }
}
