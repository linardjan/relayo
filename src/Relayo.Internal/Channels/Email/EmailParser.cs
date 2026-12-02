using MailKit;
using MimeKit;
using Relayo.Core.Channels;
using Relayo.Core.Files;

namespace Relayo.Internal.Channels.Email;

/// <summary>Письмо MIME → <see cref="EmailIncoming"/>: отправитель, адреса, тема, текст и HTML, вложения, цепочка.</summary>
internal static class EmailParser
{
    public static EmailIncoming Parse(MimeMessage message, UniqueId uid, uint uidValidity)
    {
        var html = message.HtmlBody;
        var text = message.TextBody is { Length: > 0 } plain ? plain : EmailText.FromHtml(html);
        var files = new List<FileUpload>();
        foreach (var attachment in message.Attachments)
        {
            using var stream = new MemoryStream();
            string name;
            string contentType;
            switch (attachment)
            {
                case MessagePart { Message: not null } rfc822:
                    // Приложенное письмо — файлом .eml.
                    rfc822.Message.WriteTo(stream);
                    name = (rfc822.Message.Subject is { Length: > 0 } s ? s : "message") + ".eml";
                    contentType = "message/rfc822";
                    break;
                case MimePart part when part.Content is not null:
                    part.Content.DecodeTo(stream);
                    name = part.FileName is { Length: > 0 } fileName ? fileName : "attachment";
                    contentType = part.ContentType.MimeType;
                    break;
                default:
                    continue;
            }
            files.Add(new FileUpload(name, contentType, stream.ToArray()));
        }
        return Build(message.From, message.Sender, message.To, message.Cc, message.Subject, message.MessageId,
            message.InReplyTo, message.References, message.Date, uid, uidValidity, text, html, files) with
        {
            Automatic = IsAutomatic(message.Headers, message.From.Mailboxes.FirstOrDefault()?.Address),
        };
    }

    /// <summary>
    /// Письмо автоответчика, рассылки или с адреса «не отвечайте»: Auto-Submitted (кроме «no»), Precedence bulk / junk /
    /// list / auto_reply, X-Autoreply, X-Autorespond, List-Id, отправитель mailer-daemon / postmaster / no-reply.
    /// </summary>
    internal static bool IsAutomatic(HeaderList headers, string? from)
    {
        if (headers[HeaderId.AutoSubmitted] is { } submitted && !submitted.Trim().Equals("no", StringComparison.OrdinalIgnoreCase))
            return true;
        if (headers["Precedence"]?.Trim().ToLowerInvariant() is "bulk" or "junk" or "list" or "auto_reply")
            return true;
        if (headers.Contains("X-Autoreply") || headers.Contains("X-Autorespond") || headers.Contains(HeaderId.ListId))
            return true;
        var local = from?.Split('@')[0].ToLowerInvariant() ?? string.Empty;
        return local is "mailer-daemon" or "postmaster" or "noreply" or "no-reply" or "donotreply" or "do-not-reply";
    }

    /// <summary>Только заголовки (письмо слишком большое): текст — пометка.</summary>
    public static EmailIncoming FromHeaders(HeaderList headers, UniqueId uid, uint uidValidity, string text)
    {
        var message = new MimeMessage(headers);
        return Build(message.From, message.Sender, message.To, message.Cc, message.Subject, message.MessageId,
            message.InReplyTo, message.References, message.Date, uid, uidValidity, text, null, []) with
        {
            Automatic = IsAutomatic(headers, message.From.Mailboxes.FirstOrDefault()?.Address),
        };
    }

    private static EmailIncoming Build(InternetAddressList from, MailboxAddress? sender, InternetAddressList to,
        InternetAddressList cc, string? subject, string? messageId, string? inReplyTo, MessageIdList references, DateTimeOffset date,
        UniqueId uid, uint uidValidity, string text, string? html, IReadOnlyList<FileUpload> files)
    {
        var author = from.Mailboxes.FirstOrDefault() ?? sender
                     ?? throw new FormatException("The email has no sender");
        // Без Message-ID повтор письма узнаётся по ящику и UID.
        var id = string.IsNullOrWhiteSpace(messageId) ? $"relayo-uid-{uidValidity}-{uid.Id}" : messageId.Trim().Trim('<', '>');
        return new EmailIncoming(
            id,
            string.IsNullOrWhiteSpace(inReplyTo) ? null : inReplyTo.Trim().Trim('<', '>'),
            references.Select(r => r.Trim().Trim('<', '>')).Where(r => r.Length > 0).ToList(),
            author.Address.Trim(),
            string.IsNullOrWhiteSpace(author.Name) ? null : author.Name.Trim(),
            to.Mailboxes.Select(Format).ToList(),
            cc.Mailboxes.Select(Format).ToList(),
            subject,
            text,
            string.IsNullOrWhiteSpace(html) ? null : html,
            files,
            date);
    }

    private static string Format(MailboxAddress m) =>
        string.IsNullOrWhiteSpace(m.Name) ? m.Address : $"{m.Name} <{m.Address}>";
}
