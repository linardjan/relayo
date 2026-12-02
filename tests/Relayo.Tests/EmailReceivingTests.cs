using MailKit;
using MimeKit;
using Relayo.Core.Channels;
using Relayo.Core.Clients;
using Relayo.Internal.Channels.Email;

namespace Relayo.Tests;

/// <summary>Приём писем: текст из HTML, цитата, тема, номер тикета, разбор MIME, клиент по адресу.</summary>
public class EmailReceivingTests
{
    [Fact]
    public void Html_becomes_text_with_paragraphs_and_links()
    {
        var text = EmailText.FromHtml("""
            <html><head><style>p{color:red}</style><title>x</title></head><body>
            <p>Здравствуйте!</p><p>Заказ&nbsp;№42 <a href="https://shop.example/42">здесь</a>,
            почта <a href="mailto:a@example.test">a@example.test</a></p><div>Спасибо<br>Анна</div>
            <!-- скрыто --><script>alert(1)</script></body></html>
            """);

        Assert.Equal("Здравствуйте!\nЗаказ №42 здесь (https://shop.example/42),\nпочта a@example.test\nСпасибо\nАнна", text);
    }

    [Theory]
    [InlineData("Ответ\n\nOn Mon, 1 Dec 2026 at 10:00, Support <s@example.test> wrote:\n> старое", "Ответ")]
    [InlineData("Ответ\n\nПн, 1 дек. 2026 г. в 10:00, Support <s@example.test>:\n> старое", "Ответ")]
    [InlineData("Ответ\n\n1 декабря 2026 г., 10:00 пользователь Support <s@example.test> написал:\nстарое", "Ответ")]
    [InlineData("Ответ\n\n-----Original Message-----\nFrom: s@example.test\nстарое", "Ответ")]
    [InlineData("Ответ\n\nFrom: Support <s@example.test>\nSent: Monday, December 1, 2026\nTo: me\nстарое", "Ответ")]
    [InlineData("> только цитата\n> ещё", "> только цитата\n> ещё")]
    [InlineData("Просто текст\nбез цитаты", "Просто текст\nбез цитаты")]
    public void Quoted_history_is_removed(string text, string expected) =>
        Assert.Equal(expected, EmailText.StripQuoted(text));

    [Theory]
    [InlineData("Re: Fwd: RE: Заказ", "Заказ")]
    [InlineData("Re: [#123] Заказ", "Заказ")]
    [InlineData("Отв: Пересл.: Заказ", "Заказ")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void Subject_is_cleaned(string? subject, string? expected) =>
        Assert.Equal(expected, EmailText.CleanSubject(subject));

    [Theory]
    [InlineData("Re: [#123] Заказ", 123L)]
    [InlineData("Заказ #123", null)]
    [InlineData(null, null)]
    public void Ticket_number_in_the_subject(string? subject, long? expected) =>
        Assert.Equal(expected, EmailText.TicketNumber(subject));

    [Theory]
    [InlineData("Fwd: Заказ", true)]
    [InlineData("FW: Заказ", true)]
    [InlineData("Пересл.: Заказ", true)]
    [InlineData("Re: Fwd: Заказ", false)]
    [InlineData("Заказ", false)]
    public void Forward_is_recognized(string subject, bool expected) =>
        Assert.Equal(expected, EmailText.IsForward(subject));

    [Fact]
    public void Same_address_on_a_site_is_one_identity_and_long_addresses_fit()
    {
        var site = Guid.NewGuid();
        Assert.Equal(ClientIdentity.EmailExternalId(site, "Anna@Example.TEST "), ClientIdentity.EmailExternalId(site, "anna@example.test"));
        Assert.NotEqual(ClientIdentity.EmailExternalId(site, "anna@example.test"), ClientIdentity.EmailExternalId(Guid.NewGuid(), "anna@example.test"));
        var longId = ClientIdentity.EmailExternalId(site, new string('a', 200) + "@example.test");
        Assert.True(longId.Length <= ClientIdentity.ExternalIdMaxLength);
    }

    [Fact]
    public void Mime_message_is_parsed()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("Анна", "anna@example.test"));
        message.To.Add(new MailboxAddress("Support", "support@relayo.test"));
        message.Cc.Add(new MailboxAddress("Boss", "boss@example.test"));
        message.Subject = "Re: Заказ";
        message.MessageId = "m2@example.test";
        message.InReplyTo = "m1@example.test";
        message.References.Add("m0@example.test");
        message.References.Add("m1@example.test");
        var body = new BodyBuilder { HtmlBody = "<p>Где заказ?</p>" };
        body.Attachments.Add("order.txt", "order 42"u8.ToArray(), new ContentType("text", "plain"));
        message.Body = body.ToMessageBody();

        var mail = EmailParser.Parse(message, new UniqueId(7), 1);

        Assert.Equal("m2@example.test", mail.MessageId);
        Assert.Equal("m1@example.test", mail.InReplyTo);
        Assert.Equal(["m0@example.test", "m1@example.test"], mail.ThreadIds);
        Assert.Equal("anna@example.test", mail.FromAddress);
        Assert.Equal("Анна", mail.FromName);
        Assert.Equal(["Boss <boss@example.test>"], mail.Cc);
        Assert.Equal("Где заказ?", mail.Text);
        Assert.Equal("<p>Где заказ?</p>", mail.Html);
        var file = Assert.Single(mail.Files);
        Assert.Equal("order.txt", file.FileName);
        Assert.Equal("order 42"u8.ToArray(), file.Content);
    }

    [Fact]
    public void Email_without_message_id_gets_one_from_the_mailbox_and_uid()
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress("", "anna@example.test"));
        message.Body = new TextPart("plain") { Text = "Hi" };
        message.Headers.Remove(HeaderId.MessageId);

        Assert.Equal("relayo-uid-5-9", EmailParser.Parse(message, new UniqueId(9), 5).MessageId);
    }

    [Fact]
    public void Email_without_a_sender_is_rejected()
    {
        var message = new MimeMessage { Body = new TextPart("plain") { Text = "Hi" } };
        Assert.Throws<FormatException>(() => EmailParser.Parse(message, new UniqueId(1), 1));
    }

    [Fact]
    public void Reading_starts_at_the_end_of_the_mailbox_and_restarts_when_uidvalidity_changes()
    {
        var server = new MailServer("s@example.test", "imap.example.test", 993, MailSecurity.Ssl, null, "x");
        var channel = new EmailChannel("Mail", Guid.NewGuid(), true, true, EmailQuoting.SendToClient, server, server, DateTimeOffset.UtcNow);

        Assert.Equal(41, channel.StartReading(uidValidity: 1, uidNext: 42));
        channel.Advance(45);
        Assert.Equal(45, channel.StartReading(1, 50));
        // Ящик пересоздан (другой UIDVALIDITY): снова с конца, без старых писем.
        Assert.Equal(9, channel.StartReading(2, 10));
        // Выключили и включили: письма за время простоя не забираются.
        channel.Update("Mail", channel.SiteId, false, true, EmailQuoting.SendToClient);
        channel.Update("Mail", channel.SiteId, true, true, EmailQuoting.SendToClient);
        Assert.Equal(99, channel.StartReading(2, 100));
    }

    [Fact]
    public void Address_lists_are_parsed_with_names_and_commas_in_quotes()
    {
        var list = EmailReplyService.Parse("\"Иванов, Иван\" <ivan@example.test>, boss@example.test, не адрес");

        Assert.Equal(["ivan@example.test", "boss@example.test"], list.Select(a => a.Address));
        Assert.Equal("Иванов, Иван", list[0].DisplayName);
        Assert.Empty(EmailReplyService.Parse(null));
    }

    [Fact]
    public void Reply_html_escapes_text_and_keeps_line_breaks() =>
        Assert.Equal("<div>Здравствуйте &lt;Анна&gt;!<br>Заказ &amp; оплата</div>", EmailReplyService.Html("Здравствуйте <Анна>!\r\nЗаказ & оплата"));

    [Theory]
    [InlineData("Auto-Submitted: auto-replied", "anna@example.test", true)]
    [InlineData("Auto-Submitted: no", "anna@example.test", false)]
    [InlineData("Precedence: bulk", "anna@example.test", true)]
    [InlineData("X-Autoreply: yes", "anna@example.test", true)]
    [InlineData("List-Id: <news.example.test>", "anna@example.test", true)]
    [InlineData("X-Other: 1", "MAILER-DAEMON@example.test", true)]
    [InlineData("X-Other: 1", "no-reply@example.test", true)]
    [InlineData("X-Other: 1", "anna@example.test", false)]
    public void Automatic_emails_are_recognized(string header, string from, bool expected)
    {
        var headers = new HeaderList();
        var colon = header.IndexOf(':');
        headers.Add(header[..colon], header[(colon + 1)..].Trim());

        Assert.Equal(expected, EmailParser.IsAutomatic(headers, from));
    }
}
