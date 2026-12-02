using System.Net.Mail;

namespace Relayo.Core.Channels;

/// <summary>Шифрование соединения с почтовым сервером.</summary>
public enum MailSecurity
{
    /// <summary>TLS сразу при подключении: IMAP 993, SMTP 465.</summary>
    Ssl,

    /// <summary>Обычное подключение, затем STARTTLS: IMAP 143, SMTP 587.</summary>
    StartTls,

    /// <summary>Без шифрования: пароль идёт открытым текстом. Только для внутренней сети.</summary>
    None,
}

/// <summary>
/// Подключение к почтовому серверу (входящее IMAP или исходящее SMTP). Пароль — зашифрованный <c>SecretProtector</c>.
/// Без сервера или пароля подключение «не настроено» (например, ящик перенесён из Usedesk без пароля): адрес есть всегда.
/// </summary>
/// <param name="Username">Имя пользователя для входа, если отличается от адреса; null — входить по адресу.</param>
public sealed record MailServer(string Email, string Host, int Port, MailSecurity Security, string? Username,
    string ProtectedPassword)
{
    public const int EmailMaxLength = 320;
    public const int HostMaxLength = 255;
    public const int UsernameMaxLength = 320;
    public const int ProtectedPasswordMaxLength = 1024;

    /// <summary>Под каким именем входить на сервер.</summary>
    public string Login => Username ?? Email;

    /// <summary>Есть сервер и пароль: к нему можно подключиться.</summary>
    public bool IsConfigured => Host.Length > 0 && ProtectedPassword.Length > 0;

    /// <summary>
    /// Проверяет и приводит поля к виду для хранения. <paramref name="side"/> — «Incoming» / «Outgoing» для текста ошибки.
    /// Пустые сервер или пароль допустимы — подключение не настроено (включить такой канал нельзя).
    /// </summary>
    public static MailServer Create(string side, string? email, string? host, int port, MailSecurity security,
        string? username, string protectedPassword)
    {
        email = email?.Trim() ?? string.Empty;
        if (email.Length is 0 or > EmailMaxLength || !MailAddress.TryCreate(email, out var address) || address.Address != email)
            throw new DomainException(ErrorCodes.InvalidInput, $"{side} connection: enter a valid email address");

        host = host?.Trim().TrimEnd('.') ?? string.Empty;
        if (host.Length > HostMaxLength || host.Contains("://") || host.Any(c => c is '/' or ':' or '@' || char.IsWhiteSpace(c)))
            throw new DomainException(ErrorCodes.InvalidInput,
                $"{side} connection: the server is a host name or IP address without protocol and port");

        if (port is < 1 or > 65535)
            throw new DomainException(ErrorCodes.InvalidInput, $"{side} connection: port must be 1-65535");
        if (!Enum.IsDefined(security))
            throw new DomainException(ErrorCodes.InvalidInput, $"{side} connection: unknown encryption");

        username = string.IsNullOrWhiteSpace(username) ? null : username.Trim();
        if (username is { Length: > UsernameMaxLength })
            throw new DomainException(ErrorCodes.InvalidInput, $"{side} connection: username is too long");
        // Совпадает с адресом — не храним отдельно: при смене адреса имя меняется вместе с ним.
        if (string.Equals(username, email, StringComparison.OrdinalIgnoreCase))
            username = null;

        return new MailServer(email, host.ToLowerInvariant(), port, security, username, protectedPassword ?? string.Empty);
    }
}

/// <summary>Отправлять ли клиенту в ответе цитату его письма и предыдущей переписки.</summary>
public enum EmailQuoting
{
    SendToClient,
    DoNotSend,
}

/// <summary>
/// Почтовый канал: ящик, письма из которого становятся тикетами (IMAP), и сервер, через который уходят ответы (SMTP).
/// Клиенты, которые пишут на этот ящик, относятся к сайту <see cref="SiteId"/>.
/// Приём: Relayo читает «Входящие» включённого канала и ничего в ящике не меняет (не ставит «прочитано», не переносит) —
/// помнит, до какого письма (UID) дочитал. Забирает только письма, пришедшие после включения канала.
/// </summary>
public sealed class EmailChannel
{
    public const int NameMaxLength = 200;
    public const int CheckMessageMaxLength = 1000;

    private EmailChannel()
    {
    }

    public EmailChannel(string name, Guid siteId, bool enabled, bool forwardCreatesTicket, EmailQuoting quoting,
        MailServer imap, MailServer smtp, DateTimeOffset now)
    {
        CreatedAt = now;
        SetServers(imap, smtp);
        Update(name, siteId, enabled, forwardCreatesTicket, quoting);
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public string Name { get; private set; } = string.Empty;

    public Guid SiteId { get; private set; }

    public bool IsEnabled { get; private set; } = true;

    /// <summary>Пересланное клиентом письмо (Fwd:) создаёт новый тикет, а не продолжает прежний.</summary>
    public bool ForwardCreatesTicket { get; private set; }

    public EmailQuoting Quoting { get; private set; }

    /// <summary>Входящее соединение: ящик, который читает Relayo.</summary>
    public MailServer Imap { get; private set; } = null!;

    /// <summary>Исходящее соединение: через него уходят ответы операторов.</summary>
    public MailServer Smtp { get; private set; } = null!;

    /// <summary>Оба подключения настроены (сервер и пароль): канал можно включить.</summary>
    public bool IsConfigured => Imap.IsConfigured && Smtp.IsConfigured;

    public DateTimeOffset? LastCheckAt { get; private set; }

    public bool? LastCheckOk { get; private set; }

    public string? LastCheckMessage { get; private set; }

    /// <summary>UIDVALIDITY «Входящих»: сменился — номера писем другие, читать заново с текущего конца ящика.</summary>
    public long? ImapUidValidity { get; private set; }

    /// <summary>UID последнего прочитанного письма; null — ящик ещё не читали.</summary>
    public long? ImapLastUid { get; private set; }

    public DateTimeOffset? LastPollAt { get; private set; }

    /// <summary>Почему не удалось прочитать ящик в последний раз; null — прочитан.</summary>
    public string? LastPollError { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>id канала Usedesk (company_email_channels.id), из которого перенесён канал: повторный импорт его не дублирует,
    /// перенесённая история находит по нему канал.</summary>
    public int? UsedeskChannelId { get; private set; }

    public void LinkUsedeskChannel(int channelId) => UsedeskChannelId = channelId;

    /// <summary>Общие настройки. Подключения задаются раньше (<see cref="SetServers"/>): включить можно только настроенный канал.</summary>
    public void Update(string name, Guid siteId, bool enabled, bool forwardCreatesTicket, EmailQuoting quoting)
    {
        name = name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > NameMaxLength)
            throw new DomainException(ErrorCodes.InvalidInput, $"Name must be 1-{NameMaxLength} characters");
        if (!Enum.IsDefined(quoting))
            throw new DomainException(ErrorCodes.InvalidInput, "Unknown quoting mode");
        if (enabled && !IsConfigured)
            throw new DomainException(ErrorCodes.InvalidInput,
                "Enter the incoming and outgoing servers and passwords to enable the channel");

        Name = name;
        SiteId = siteId;
        if (IsEnabled && !enabled)
            ResetReading();
        IsEnabled = enabled;
        ForwardCreatesTicket = forwardCreatesTicket;
        Quoting = quoting;
    }

    /// <summary>Меняет подключения. Если они поменялись, прежний результат проверки больше не о них — сбрасывается.</summary>
    public void SetServers(MailServer imap, MailServer smtp)
    {
        ArgumentNullException.ThrowIfNull(imap);
        ArgumentNullException.ThrowIfNull(smtp);
        if (imap == Imap && smtp == Smtp)
            return;
        if (Imap is not null && (imap.Host != Imap.Host || imap.Port != Imap.Port || imap.Login != Imap.Login))
            ResetReading();
        Imap = imap;
        Smtp = smtp;
        LastCheckAt = null;
        LastCheckOk = null;
        LastCheckMessage = null;
    }

    /// <summary>
    /// С какого места читать: первый раз (или UIDVALIDITY сменился) — с конца ящика, старые письма не забираются.
    /// Возвращает UID, после которого брать письма.
    /// </summary>
    public long StartReading(long uidValidity, long uidNext)
    {
        if (ImapUidValidity != uidValidity || ImapLastUid is null)
        {
            ImapUidValidity = uidValidity;
            ImapLastUid = Math.Max(0, uidNext - 1);
        }
        return ImapLastUid.Value;
    }

    /// <summary>Письмо с этим UID обработано (сохранено или пропущено).</summary>
    public void Advance(long uid)
    {
        if (ImapLastUid is null || uid > ImapLastUid)
            ImapLastUid = uid;
    }

    /// <summary>Канал выключили: при включении читать снова с конца ящика, без писем за время простоя.</summary>
    public void ResetReading()
    {
        ImapUidValidity = null;
        ImapLastUid = null;
    }

    public void RecordPoll(string? error, DateTimeOffset now)
    {
        LastPollAt = now;
        LastPollError = error is { Length: > CheckMessageMaxLength } ? error[..CheckMessageMaxLength] : error;
    }

    public void RecordCheck(bool ok, string message, DateTimeOffset now)
    {
        LastCheckAt = now;
        LastCheckOk = ok;
        LastCheckMessage = message.Length > CheckMessageMaxLength ? message[..CheckMessageMaxLength] : message;
    }
}
