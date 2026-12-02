namespace Relayo.Core.Conversations;

/// <summary>
/// Статусы — как в Usedesk: New — новый, без исполнителя; Opened — открыт, клиент ждёт ответа (так становится сам);
/// InProgress — «в работе»: ставит сотрудник или правило, SLA на паузе; WaitingClient — ждём клиента; Closed.
/// Хранится строкой: порядок значений в БД не важен.
/// </summary>
public enum TicketStatus
{
    New,
    InProgress,
    WaitingClient,
    Closed,
    Opened,
}

/// <summary>Приоритет запроса — те же четыре, что в Usedesk (low, medium, urgent, extreme).</summary>
public enum TicketPriority
{
    Low,
    Medium,
    Urgent,
    Extreme,
}

/// <summary>Откуда тикет: создан в Relayo или перенесён из Usedesk.</summary>
public enum TicketSource
{
    Relayo,
    Usedesk,
}

/// <summary>
/// Обращение клиента. У тикета может быть несколько чатов, чат относится ровно к одному тикету (п. 3.2 ТЗ).
/// Например, второй чат появляется, когда посетитель с неподтверждённым clientId пишет
/// при уже открытом тикете этого клиента: его переписка не смешивается с чужой.
/// </summary>
public sealed class Ticket
{
    public const int PreviewMaxLength = 200;
    public const int SubjectMaxLength = 255;
    public const int SourceChannelMaxLength = 50;

    private Ticket()
    {
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    /// <summary>Номер для людей: «тикет #1024».</summary>
    public long Number { get; private set; }

    public Guid ClientId { get; private set; }

    public TicketStatus Status { get; private set; }

    public Guid? AssigneeId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Тикет закрыт, потому что его чаты перенесены в этот тикет.</summary>
    public Guid? MergedIntoId { get; private set; }

    public DateTimeOffset LastMessageAt { get; private set; }

    public string LastMessagePreview { get; private set; } = string.Empty;

    /// <summary>Канал, из которого клиент написал последним: значок в списке тикетов.</summary>
    public Channel LastClientChannel { get; private set; } = Channel.Widget;

    /// <summary>Тема: у почтовых тикетов Usedesk — тема письма.</summary>
    public string? Subject { get; private set; }

    /// <summary>Перенесённые из Usedesk тикеты не запускают правила и отличаются в отчётах.</summary>
    public TicketSource Source { get; private set; } = TicketSource.Relayo;

    /// <summary>
    /// Канал в системе, откуда тикет перенесён, как он там записан (у Usedesk — tickets.channel: email, telephony, api…).
    /// Нужен для тикетов из каналов, которых в Relayo нет.
    /// </summary>
    public string? SourceChannel { get; private set; }

    /// <summary>Группа (отдел), в очереди которой тикет.</summary>
    public Guid? GroupId { get; private set; }

    public TicketPriority Priority { get; private set; } = TicketPriority.Medium;

    /// <summary>
    /// Напоминание: в это время тикет, ждущий клиента, возвращается в работу, а правила получают событие
    /// «переоткрыт напоминанием». У закрытого тикета напоминания нет.
    /// </summary>
    public DateTimeOffset? ReminderAt { get; private set; }

    public List<Chat> Chats { get; private set; } = [];

    /// <summary>Политика SLA, поставленная правилом; null — политика по умолчанию.</summary>
    public Guid? SlaPolicyId { get; private set; }

    /// <summary>С этого момента считается SLA: смена политики или переоткрытие. null — с создания тикета.</summary>
    public DateTimeOffset? SlaStartedAt { get; private set; }

    public bool IsOpen => Status != TicketStatus.Closed;

    public static Ticket Open(Guid clientId, DateTimeOffset now) => new()
    {
        ClientId = clientId,
        Status = TicketStatus.New,
        CreatedAt = now,
        UpdatedAt = now,
        LastMessageAt = now,
    };

    public void OnClientMessage(string text, Channel channel, DateTimeOffset now)
    {
        // «В работе» сотрудник ставит сам: сообщение клиента его не сбрасывает.
        if (Status != TicketStatus.InProgress)
            Status = AssigneeId is null ? TicketStatus.New : TicketStatus.Opened;
        LastClientChannel = channel;
        Touch(text, now);
    }

    public void OnOperatorMessage(Guid operatorId, string text, DateTimeOffset now)
    {
        AssigneeId ??= operatorId;
        Status = TicketStatus.WaitingClient;
        Touch(text, now);
    }

    public void Assign(Guid operatorId, DateTimeOffset now)
    {
        AssigneeId = operatorId;
        if (Status == TicketStatus.New)
            Status = TicketStatus.Opened;
        UpdatedAt = now;
    }

    /// <summary>Статус меняет правило автоматизации.</summary>
    public void SetStatus(TicketStatus status, DateTimeOffset now)
    {
        if (status == TicketStatus.Closed)
        {
            Close(now);
            return;
        }
        // Переоткрытый тикет: срок решения SLA считается заново (как в Usedesk).
        if (Status == TicketStatus.Closed)
            SlaStartedAt = now;
        Status = status;
        ClosedAt = null;
        UpdatedAt = now;
    }

    /// <summary>
    /// Политика SLA тикета (update_sla_policy в Usedesk); null — политика по умолчанию. Сроки считаются заново от этого
    /// момента: срок ответа — «от сейчас», если клиент ждёт ответа.
    /// </summary>
    public void SetSlaPolicy(Guid? policyId, DateTimeOffset now)
    {
        SlaPolicyId = policyId;
        SlaStartedAt = now;
        UpdatedAt = now;
    }

    /// <summary>Тему задаёт сотрудник на странице запроса (у почты — тема письма). Пустая — без темы.</summary>
    public void SetSubject(string? subject, DateTimeOffset now)
    {
        subject = subject?.Trim();
        if (subject is { Length: > SubjectMaxLength })
            throw new DomainException(ErrorCodes.InvalidInput, $"Subject must be up to {SubjectMaxLength} characters");
        Subject = string.IsNullOrEmpty(subject) ? null : subject;
        UpdatedAt = now;
    }

    /// <summary>Тикет возвращается в общую очередь.</summary>
    public void Unassign(DateTimeOffset now)
    {
        AssigneeId = null;
        if (Status is TicketStatus.Opened or TicketStatus.InProgress)
            Status = TicketStatus.New;
        UpdatedAt = now;
    }

    public void Close(DateTimeOffset now)
    {
        // Закрытый запрос не переоткрывается (п. 3.2 ТЗ), напоминать о нём нечего.
        ReminderAt = null;
        Status = TicketStatus.Closed;
        ClosedAt = now;
        UpdatedAt = now;
    }

    public void CloseAsMergedInto(Guid ticketId, DateTimeOffset now)
    {
        MergedIntoId = ticketId;
        Close(now);
    }

    public void MoveToClient(Guid clientId) => ClientId = clientId;

    public void SetGroup(Guid? groupId, DateTimeOffset now)
    {
        GroupId = groupId;
        UpdatedAt = now;
    }

    public void SetPriority(TicketPriority priority, DateTimeOffset now)
    {
        if (!Enum.IsDefined(priority))
            throw new DomainException(ErrorCodes.InvalidInput, "Unknown priority");
        Priority = priority;
        UpdatedAt = now;
    }

    /// <summary>Поставить напоминание (заменяет прежнее) или снять (null). Закрытому тикету — нельзя.</summary>
    public void SetReminder(DateTimeOffset? at, DateTimeOffset now)
    {
        if (at is not null && !IsOpen)
            throw new DomainException(ErrorCodes.TicketClosed, "A closed ticket cannot have a reminder");
        if (at is { } when && when <= now)
            throw new DomainException(ErrorCodes.InvalidInput, "The reminder must be in the future");
        ReminderAt = at;
        UpdatedAt = now;
    }

    /// <summary>
    /// Время напоминания пришло: оно снимается, а тикет, ждущий клиента, возвращается в работу. false — напоминания
    /// уже нет, его перенесли на потом или тикет закрыт: тогда ничего не происходит.
    /// </summary>
    public bool FireReminder(DateTimeOffset now)
    {
        if (ReminderAt is not { } at || at > now)
            return false;
        ReminderAt = null;
        if (!IsOpen)
            return false;
        if (Status == TicketStatus.WaitingClient)
            Status = AssigneeId is null ? TicketStatus.New : TicketStatus.Opened;
        UpdatedAt = now;
        return true;
    }

    /// <summary>В тикет перенесены чаты другого тикета: превью берётся из более свежего.</summary>
    public void OnMergedFrom(Ticket other, DateTimeOffset now)
    {
        if (other.LastMessageAt > LastMessageAt)
        {
            LastMessageAt = other.LastMessageAt;
            LastMessagePreview = other.LastMessagePreview;
        }
        if (Status == TicketStatus.WaitingClient)
            Status = AssigneeId is null ? TicketStatus.New : TicketStatus.Opened;
        UpdatedAt = now;
    }

    /// <summary>
    /// Тикет изменился без смены его полей: заметка, теги, доп. поля. От UpdatedAt считает таймер правил
    /// «тикет не менялся N минут» (как last_updated_at в Usedesk).
    /// </summary>
    public void MarkUpdated(DateTimeOffset now) => UpdatedAt = now;

    private void Touch(string text, DateTimeOffset now)
    {
        LastMessageAt = now;
        UpdatedAt = now;
        LastMessagePreview = text.Length <= PreviewMaxLength ? text : text[..PreviewMaxLength];
    }
}

/// <summary>Переписка внутри тикета: лента сообщений из всех каналов.</summary>
public sealed class Chat
{
    public const int PageUrlMaxLength = 2000;

    private Chat()
    {
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid TicketId { get; private set; }

    public Ticket Ticket { get; private set; } = null!;

    public Guid ClientId { get; private set; }

    /// <summary>
    /// В чате писал посетитель с подтверждённой личностью. Такой чат видят все подтверждённые
    /// сессии клиента. Неподтверждённый чат видят только посетители, которые в нём писали.
    /// </summary>
    public bool IsVerified { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset LastMessageAt { get; private set; }

    /// <summary>id чата в Usedesk: по нему повторный импорт не создаёт дублей.</summary>
    public long? UsedeskId { get; private set; }

    /// <summary>Страница сайта, с которой клиент начал писать в виджет.</summary>
    public string? PageUrl { get; private set; }

    public static Chat Start(Ticket ticket, bool verified, DateTimeOffset now)
    {
        var chat = new Chat
        {
            TicketId = ticket.Id,
            Ticket = ticket,
            ClientId = ticket.ClientId,
            IsVerified = verified,
            CreatedAt = now,
            LastMessageAt = now,
        };
        ticket.Chats.Add(chat);
        return chat;
    }

    public void MarkVerified() => IsVerified = true;

    public void MoveTo(Ticket ticket)
    {
        Ticket = ticket;
        TicketId = ticket.Id;
        ClientId = ticket.ClientId;
    }

    public void MoveToClient(Guid clientId) => ClientId = clientId;

    public void OnMessage(DateTimeOffset now) => LastMessageAt = now;

    /// <summary>
    /// Запоминает страницу, с которой написали в чат, если её ещё нет. Принимается только абсолютный http(s)-адрес,
    /// якорь отбрасывается; слишком длинный адрес обрезается. Остальное молча игнорируется: адрес присылает браузер.
    /// </summary>
    public void SetPageUrlIfEmpty(string? url)
    {
        if (PageUrl is null && NormalizePageUrl(url) is { } normalized)
            PageUrl = normalized;
    }

    internal static string? NormalizePageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return null;
        var text = uri.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped);
        return text.Length <= PageUrlMaxLength ? text : text[..PageUrlMaxLength];
    }
}

public enum MessageAuthor
{
    Client,
    Operator,
    System,
}

/// <summary>Кому видно сообщение: всем или только сотрудникам (внутренняя заметка).</summary>
public enum MessageVisibility
{
    Public,
    Internal,
}

public enum Channel
{
    Widget,
    Telegram,
    WhatsApp,
    Email,
}

/// <summary>
/// Сообщение. Таблица разбита на секции по месяцам (п. 5.1 ТЗ),
/// поэтому ключ составной: (Id, CreatedAt).
/// </summary>
public sealed class Message
{
    public const int TextMaxLength = 10_000;
    public const int ClientMessageIdMaxLength = 64;

    private Message()
    {
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public DateTimeOffset CreatedAt { get; private set; }

    public Guid ChatId { get; private set; }

    public MessageAuthor Author { get; private set; }

    public Channel Channel { get; private set; }

    /// <summary>
    /// Идентичность клиента, от которой пришло сообщение: посетитель виджета или аккаунт Telegram.
    /// Название столбца осталось с тех пор, когда канал был один.
    /// </summary>
    public Guid? VisitorIdentityId { get; private set; }

    public Guid? OperatorId { get; private set; }

    public string Text { get; private set; } = string.Empty;

    /// <summary>
    /// Id, который присвоил отправитель: виджет или Telegram (tg:&lt;message_id&gt;).
    /// Защищает от дублей при повторной отправке.
    /// </summary>
    public string? ClientMessageId { get; private set; }

    /// <summary>
    /// Внутренние сообщения (заметки операторов, служебные комментарии Usedesk) видят только сотрудники:
    /// они не попадают в историю виджета и не уходят в мессенджеры.
    /// </summary>
    public MessageVisibility Visibility { get; private set; } = MessageVisibility.Public;

    /// <summary>id комментария в Usedesk (ticket_comments.id): по нему повторный импорт не создаёт дублей.</summary>
    public int? UsedeskId { get; private set; }

    public bool IsInternal => Visibility == MessageVisibility.Internal;

    /// <summary>Кнопки под сообщением (меню бота в ответе правила, <see cref="ChatButtons"/>); null — нет.</summary>
    public List<MessageButton>? Buttons { get; private set; }

    public static Message FromVisitor(Chat chat, Guid visitorIdentityId, string text, string? clientMessageId,
        DateTimeOffset now) => FromClient(chat, visitorIdentityId, Channel.Widget, text, clientMessageId, now);

    public static Message FromClient(Chat chat, Guid identityId, Channel channel, string text, string? clientMessageId,
        DateTimeOffset now) => new()
    {
        ChatId = chat.Id,
        Author = MessageAuthor.Client,
        Channel = channel,
        VisitorIdentityId = identityId,
        Text = text,
        ClientMessageId = clientMessageId,
        CreatedAt = now,
    };

    /// <summary>Событие в чате, например «клиент перешёл в Telegram». Привязано к идентичности, которой касается.</summary>
    public static Message System(Chat chat, Guid identityId, Channel channel, string text, DateTimeOffset now) => new()
    {
        ChatId = chat.Id,
        Author = MessageAuthor.System,
        Channel = channel,
        VisitorIdentityId = identityId,
        Text = text,
        CreatedAt = now,
    };

    /// <summary>
    /// Автоответ правила: автор — оператор без конкретного сотрудника. Клиент видит его от имени поддержки.
    /// </summary>
    public static Message FromAutomation(Chat chat, string text, Channel channel, DateTimeOffset now,
        IReadOnlyList<MessageButton>? buttons = null) => new()
    {
        ChatId = chat.Id,
        Author = MessageAuthor.Operator,
        Channel = channel,
        Text = text,
        CreatedAt = now,
        Buttons = buttons is { Count: > 0 } ? buttons.ToList() : null,
    };

    public bool IsAutomated => Author == MessageAuthor.Operator && OperatorId is null;

    public static Message FromOperator(Chat chat, Guid operatorId, string text, Channel channel, DateTimeOffset now) => new()
    {
        ChatId = chat.Id,
        Author = MessageAuthor.Operator,
        Channel = channel,
        OperatorId = operatorId,
        Text = text,
        CreatedAt = now,
    };

    /// <summary>Внутренняя заметка правила: без автора-сотрудника, видят только сотрудники.</summary>
    public static Message AutomationNote(Chat chat, string text, DateTimeOffset now) => new()
    {
        ChatId = chat.Id,
        Author = MessageAuthor.Operator,
        Channel = Channel.Widget,
        Text = text,
        CreatedAt = now,
        Visibility = MessageVisibility.Internal,
    };

    /// <summary>Внутренняя заметка оператора: её видят только сотрудники.</summary>
    public static Message Note(Chat chat, Guid operatorId, string text, DateTimeOffset now) => new()
    {
        ChatId = chat.Id,
        Author = MessageAuthor.Operator,
        Channel = Channel.Widget,
        OperatorId = operatorId,
        Text = text,
        CreatedAt = now,
        Visibility = MessageVisibility.Internal,
    };
}
