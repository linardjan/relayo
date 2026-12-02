using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Relayo.Core.Channels;

public enum EmailDirection
{
    /// <summary>Письмо клиента.</summary>
    Incoming,

    /// <summary>Ответ оператора (отправка — следующий шаг).</summary>
    Outgoing,
}

/// <summary>
/// Письмо в тикете: заголовки, по которым ответ клиента находит свой тикет (Message-ID, In-Reply-To, References),
/// адреса (в том числе копия CC) и исходный HTML. Текст письма — в сообщении тикета (<see cref="MessageId"/>;
/// внешнего ключа нет: таблица сообщений секционирована).
/// </summary>
public sealed class EmailMessage
{
    public const int HeaderMaxLength = 998;
    public const int AddressesMaxLength = 4000;

    private EmailMessage()
    {
    }

    public EmailMessage(Guid channelId, Guid ticketId, Guid? messageId, EmailDirection direction, string headerMessageId,
        string? inReplyTo, IReadOnlyList<string> references, string from, IReadOnlyList<string> to, IReadOnlyList<string> cc,
        string? subject, string? html, DateTimeOffset now)
    {
        ChannelId = channelId;
        TicketId = ticketId;
        MessageId = messageId;
        Direction = direction;
        HeaderMessageId = Clip(headerMessageId, HeaderMaxLength)!;
        HeaderHash = Hash(headerMessageId);
        InReplyTo = Clip(inReplyTo, HeaderMaxLength);
        References = references.Count > 0 ? string.Join(' ', references) : null;
        From = Clip(from, AddressesMaxLength)!;
        To = Clip(string.Join(", ", to), AddressesMaxLength);
        Cc = cc.Count > 0 ? Clip(string.Join(", ", cc), AddressesMaxLength) : null;
        Subject = Clip(subject, HeaderMaxLength);
        Html = html;
        CreatedAt = now;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid ChannelId { get; private set; }

    public Guid TicketId { get; private set; }

    /// <summary>Сообщение тикета с текстом письма.</summary>
    public Guid? MessageId { get; private set; }

    public EmailDirection Direction { get; private set; }

    /// <summary>Заголовок Message-ID без угловых скобок.</summary>
    public string HeaderMessageId { get; private set; } = string.Empty;

    /// <summary>SHA-256 от Message-ID: по нему ищутся цепочки и отсекаются повторы (Message-ID бывает длиннее индекса).</summary>
    public string HeaderHash { get; private set; } = string.Empty;

    public string? InReplyTo { get; private set; }

    /// <summary>Заголовок References: Message-ID писем цепочки через пробел.</summary>
    public string? References { get; private set; }

    public string From { get; private set; } = string.Empty;

    public string? To { get; private set; }

    /// <summary>Копия (CC).</summary>
    public string? Cc { get; private set; }

    public string? Subject { get; private set; }

    /// <summary>Исходный HTML письма (если был).</summary>
    public string? Html { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>SHA-256 от Message-ID (без скобок и пробелов, без учёта регистра доменной части нет — как есть).</summary>
    public static string Hash(string headerMessageId) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(headerMessageId.Trim().Trim('<', '>'))));

    private static string? Clip(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];
}

/// <summary>Текст письма: из HTML, без процитированной переписки.</summary>
public static partial class EmailText
{
    /// <summary>HTML → текст: абзацы и переносы строк сохраняются, ссылка — «текст (адрес)», стили и скрипты убираются.</summary>
    public static string FromHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
            return string.Empty;
        html = Invisible().Replace(html, string.Empty);
        html = Link().Replace(html, m =>
        {
            var href = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
            var label = WebUtility.HtmlDecode(Tag().Replace(m.Groups[2].Value, string.Empty)).Trim();
            return label.Length == 0 || label == href || href.Length == 0 || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                ? (label.Length > 0 ? label : href)
                : $"{label} ({href})";
        });
        var text = BlockEnd().Replace(html.Replace("\r\n", "\n"), "\n");
        text = WebUtility.HtmlDecode(Tag().Replace(text, string.Empty)).Replace(' ', ' ');
        return Normalize(text);
    }

    /// <summary>
    /// Убирает процитированную переписку: всё, начиная со строки «… wrote:» / «… пишет:», «-----Original Message-----»,
    /// «From: …» после пустой строки и блока строк «&gt; …». Если от письма ничего не остаётся — текст как есть.
    /// </summary>
    public static string StripQuoted(string text)
    {
        var lines = Normalize(text).Split('\n');
        var cut = lines.Length;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (QuoteHeader().IsMatch(line) || line.StartsWith('>')
                || (line.StartsWith("From:", StringComparison.OrdinalIgnoreCase) && i > 0 && lines[i - 1].Trim().Length == 0
                    && i + 1 < lines.Length && OutlookHeader().IsMatch(string.Join('\n', lines.Skip(i + 1).Take(4)))))
            {
                cut = i;
                // «В пн, 1 дек. 2026 г. в 10:00, Иван <ivan@example.com>:» бывает разбит на две строки.
                if (i > 0 && WrappedQuoteStart().IsMatch(lines[i - 1].Trim()) && !QuoteHeader().IsMatch(lines[i - 1].Trim()))
                    cut = i - 1;
                break;
            }
        }
        var kept = Normalize(string.Join('\n', lines.Take(cut)));
        return kept.Length > 0 ? kept : Normalize(text);
    }

    /// <summary>«Re: Fwd: Тема» → «Тема»; null — темы нет.</summary>
    public static string? CleanSubject(string? subject)
    {
        subject = subject?.Trim();
        if (string.IsNullOrEmpty(subject))
            return null;
        string previous;
        do
        {
            previous = subject;
            subject = SubjectPrefix().Replace(subject, string.Empty).Trim();
        }
        while (subject != previous);
        subject = TicketMark().Replace(subject, string.Empty).Trim();
        return subject.Length > 0 ? subject : null;
    }

    /// <summary>Пересланное письмо: «Fwd:», «Fw:», «Пересл.:».</summary>
    public static bool IsForward(string? subject) => subject is not null && ForwardPrefix().IsMatch(subject.TrimStart());

    /// <summary>Номер тикета в теме ответа Relayo: «[#123] …» → 123.</summary>
    public static long? TicketNumber(string? subject) =>
        subject is not null && TicketMark().Match(subject) is { Success: true } m && long.TryParse(m.Groups[1].Value, out var n) ? n : null;

    private static string Normalize(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => Spaces().Replace(l, " ").TrimEnd());
        return ManyBreaks().Replace(string.Join("\n", lines), "\n\n").Trim();
    }

    [GeneratedRegex(@"<(style|script|head|title)\b[^>]*>.*?</\1\s*>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Invisible();

    [GeneratedRegex(@"<a\b[^>]*?href\s*=\s*[""']([^""']*)[""'][^>]*>(.*?)</a\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Link();

    [GeneratedRegex(@"<\s*br\s*/?\s*>|</\s*(p|div|li|tr|h[1-6]|blockquote|table)\s*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"[ \t\f\v]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyBreaks();

    [GeneratedRegex(@"^(-{2,}\s*(Original Message|Исходное сообщение|Пересылаемое сообщение|Forwarded message)\s*-{2,}|On .+ wrote:$|.+ (пишет|написал|написала)\s*:$|\d{1,2}[./]\d{1,2}[./]\d{2,4}.*<[^>]+@[^>]+>.*:$)",
        RegexOptions.IgnoreCase)]
    private static partial Regex QuoteHeader();

    [GeneratedRegex(@"^(On |В |\d{1,2}[./]\d{1,2}[./]\d{2,4}|\w{2,3}, \d{1,2} )", RegexOptions.IgnoreCase)]
    private static partial Regex WrappedQuoteStart();

    [GeneratedRegex(@"^(Sent|Date|Отправлено|Дата):", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex OutlookHeader();

    [GeneratedRegex(@"^\s*(re|fwd?|aw|wg|отв|ответ|пересл)\s*(\[\d+\])?\s*[:.]{1,2}\s*", RegexOptions.IgnoreCase)]
    private static partial Regex SubjectPrefix();

    [GeneratedRegex(@"^(fwd?|wg|пересл)\s*[:.]", RegexOptions.IgnoreCase)]
    private static partial Regex ForwardPrefix();

    [GeneratedRegex(@"\[#(\d{1,18})\]")]
    private static partial Regex TicketMark();
}
