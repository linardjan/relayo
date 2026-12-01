using Relayo.Core.Conversations;

namespace Relayo.Core.Sla;

/// <summary>Что измеряет SLA (sla_option_types Usedesk): первый ответ, следующий ответ, решение.</summary>
public enum SlaMetric
{
    FirstReply,
    NextReply,
    Resolution,
}

/// <summary>Цель политики: метрика × приоритет тикета → время в секундах. Нет цели (или 0) — метрика не измеряется.</summary>
public sealed record SlaTarget(SlaMetric Metric, TicketPriority Priority, int Seconds);

/// <summary>
/// Политика SLA (docs/usedesk-migration.md, 2.16): цели по метрикам и приоритетам. Политику тикету ставит правило;
/// без неё действует политика по умолчанию — она одна. Удалённая остаётся у старых тикетов и в истории.
/// </summary>
public sealed class SlaPolicy
{
    public const int NameMaxLength = 255;

    /// <summary>Самая длинная цель — год.</summary>
    public const int MaxSeconds = 366 * 24 * 3600;

    private SlaPolicy()
    {
    }

    public SlaPolicy(string name, DateTimeOffset now)
    {
        Rename(name);
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public string Name { get; private set; } = string.Empty;

    public bool IsEnabled { get; private set; } = true;

    /// <summary>Действует для тикетов, которым правило не поставило другую политику.</summary>
    public bool IsDefault { get; private set; }

    /// <summary>Сроки — в рабочем времени офиса («Учитывать настройки рабочего времени»).</summary>
    public bool UseWorkingHours { get; private set; }

    /// <summary>Заметка сотрудника засчитывается как ответ («Учитывать внутренние комментарии»).</summary>
    public bool CountNotes { get; private set; }

    /// <summary>
    /// «Учитывать смену ответственного» (by_assignee): в результатах — исполнитель тикета, а не автор ответа.
    /// </summary>
    public bool ByAssignee { get; private set; }

    public int Position { get; private set; }

    public bool IsDeleted { get; private set; }

    public List<SlaTarget> Targets { get; private set; } = [];

    /// <summary>id политики в Usedesk (sla.id): на неё ссылаются правила (update_sla_policy) и тикеты.</summary>
    public int? UsedeskId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Действует ли: включена и не удалена.</summary>
    public bool IsActive => IsEnabled && !IsDeleted;

    public void Rename(string name)
    {
        name = name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > NameMaxLength)
            throw new DomainException(ErrorCodes.InvalidInput, $"Policy name must be 1-{NameMaxLength} characters");
        Name = name;
    }

    public void Update(string name, bool isEnabled, bool useWorkingHours, bool countNotes, bool byAssignee,
        IEnumerable<SlaTarget> targets, DateTimeOffset now)
    {
        Rename(name);
        IsEnabled = isEnabled;
        UseWorkingHours = useWorkingHours;
        CountNotes = countNotes;
        ByAssignee = byAssignee;
        var list = targets.Where(t => t.Seconds > 0).ToList();
        if (list.Any(t => t.Seconds > MaxSeconds || !Enum.IsDefined(t.Metric) || !Enum.IsDefined(t.Priority)))
            throw new DomainException(ErrorCodes.InvalidInput, "SLA targets must be up to a year");
        if (list.GroupBy(t => (t.Metric, t.Priority)).Any(g => g.Count() > 1))
            throw new DomainException(ErrorCodes.InvalidInput, "One target per metric and priority");
        Targets = list.OrderBy(t => t.Metric).ThenBy(t => t.Priority).ToList();
        UpdatedAt = now;
    }

    public void SetDefault(bool isDefault) => IsDefault = isDefault;

    public void MoveTo(int position) => Position = position;

    public void MarkDeleted(DateTimeOffset now)
    {
        IsDeleted = true;
        IsDefault = false;
        UpdatedAt = now;
    }

    public void LinkUsedesk(int usedeskId) => UsedeskId = usedeskId;

    /// <summary>Цель в секундах для метрики и приоритета; null — метрика не измеряется.</summary>
    public int? TargetSeconds(SlaMetric metric, TicketPriority priority) =>
        Targets.FirstOrDefault(t => t.Metric == metric && t.Priority == priority)?.Seconds is > 0 and var s ? s : null;
}

/// <summary>
/// Текущий срок тикета по метрике (sla_data Usedesk): от начала отсчёта до срока. Пауза (тикет ждёт клиента или
/// «в работе») сдвигает срок на своё время. Когда метрика выполнена — строка уходит в <see cref="TicketSlaResult"/>.
/// </summary>
public sealed class TicketSlaTimer
{
    private TicketSlaTimer()
    {
    }

    public TicketSlaTimer(Guid ticketId, SlaMetric metric, Guid policyId, int targetSeconds, DateTimeOffset startedAt,
        Guid? messageId)
    {
        TicketId = ticketId;
        Metric = metric;
        PolicyId = policyId;
        TargetSeconds = targetSeconds;
        StartedAt = startedAt;
        MessageId = messageId;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid TicketId { get; private set; }

    public SlaMetric Metric { get; private set; }

    public Guid PolicyId { get; private set; }

    public int TargetSeconds { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    /// <summary>Срок: начало + цель + паузы (в рабочем времени — по графику офиса).</summary>
    public DateTimeOffset DueAt { get; private set; }

    /// <summary>На паузе с этого момента.</summary>
    public DateTimeOffset? PausedAt { get; private set; }

    /// <summary>Сколько секунд срок стоял на паузе (в рабочем времени — рабочих секунд).</summary>
    public int PausedSeconds { get; private set; }

    /// <summary>Сообщение клиента, от которого ждём ответа (у метрик ответа).</summary>
    public Guid? MessageId { get; private set; }

    public void SetTarget(Guid policyId, int targetSeconds)
    {
        PolicyId = policyId;
        TargetSeconds = targetSeconds;
    }

    public void Pause(DateTimeOffset now) => PausedAt ??= now;

    public void Resume(int pausedSeconds)
    {
        PausedSeconds += Math.Max(0, pausedSeconds);
        PausedAt = null;
    }

    public void SetDue(DateTimeOffset dueAt) => DueAt = dueAt;
}

/// <summary>
/// Выполненная метрика (sla_reply_history и sla_close_time_history Usedesk): за сколько ответили или решили и
/// уложились ли. По ним — отчёты SLA.
/// </summary>
public sealed class TicketSlaResult
{
    private TicketSlaResult()
    {
    }

    public TicketSlaResult(Guid ticketId, SlaMetric metric, Guid? policyId, int targetSeconds, DateTimeOffset startedAt,
        DateTimeOffset completedAt, int elapsedSeconds, Guid? operatorId, Guid? groupId, Guid? messageId)
    {
        TicketId = ticketId;
        Metric = metric;
        PolicyId = policyId;
        TargetSeconds = targetSeconds;
        StartedAt = startedAt;
        CompletedAt = completedAt;
        ElapsedSeconds = Math.Max(0, elapsedSeconds);
        Success = ElapsedSeconds <= targetSeconds;
        OperatorId = operatorId;
        GroupId = groupId;
        MessageId = messageId;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid TicketId { get; private set; }

    public SlaMetric Metric { get; private set; }

    public Guid? PolicyId { get; private set; }

    public int TargetSeconds { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset CompletedAt { get; private set; }

    /// <summary>Затраченное время без пауз (в рабочем времени — рабочих секунд).</summary>
    public int ElapsedSeconds { get; private set; }

    public bool Success { get; private set; }

    /// <summary>Кто ответил или закрыл (у политики «по исполнителю» — исполнитель тикета).</summary>
    public Guid? OperatorId { get; private set; }

    public Guid? GroupId { get; private set; }

    /// <summary>Ответ сотрудника, выполнивший метрику ответа.</summary>
    public Guid? MessageId { get; private set; }

    /// <summary>id записи истории Usedesk (sla_reply_history.id): повторный импорт без дублей.</summary>
    public int? UsedeskId { get; private set; }
}
