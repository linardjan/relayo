namespace Relayo.Core.Automation;

/// <summary>
/// Кому распределять тикеты: группы и отдельные сотрудники. В правиле записывается строкой
/// «group:&lt;id&gt;,user:&lt;id&gt;,…» (значение действий распределения).
/// </summary>
public sealed record AgentPool(IReadOnlyList<Guid> Groups, IReadOnlyList<Guid> Users)
{
    public const string GroupPrefix = "group:";
    public const string UserPrefix = "user:";

    /// <summary>null — строка не в этом формате или пустая.</summary>
    public static AgentPool? Parse(string? value)
    {
        var groups = new List<Guid>();
        var users = new List<Guid>();
        foreach (var token in (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.StartsWith(GroupPrefix, StringComparison.Ordinal) && Guid.TryParse(token[GroupPrefix.Length..], out var group))
                groups.Add(group);
            else if (token.StartsWith(UserPrefix, StringComparison.Ordinal) && Guid.TryParse(token[UserPrefix.Length..], out var user))
                users.Add(user);
            else
                return null;
        }
        return groups.Count + users.Count == 0 ? null : new AgentPool(groups.Distinct().ToList(), users.Distinct().ToList());
    }

    public override string ToString() =>
        string.Join(",", Groups.Select(g => GroupPrefix + g).Concat(Users.Select(u => UserPrefix + u)));

    /// <summary>Входит ли сотрудник в пул: назван сам или состоит в одной из групп.</summary>
    public bool Contains(Guid userId, IReadOnlyCollection<Guid> userGroups) =>
        Users.Contains(userId) || Groups.Any(userGroups.Contains);
}

/// <summary>
/// Где остановилось распределение «по кругу» у правила: следующий тикет получит сотрудник после
/// <see cref="LastUserId"/>. Хранится в БД — общая очередь для всех экземпляров сервиса.
/// </summary>
public sealed class RuleDistributionCursor
{
    private RuleDistributionCursor()
    {
    }

    public RuleDistributionCursor(Guid ruleId) => RuleId = ruleId;

    public Guid RuleId { get; private set; }

    public Guid? LastUserId { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public void Advance(Guid userId, DateTimeOffset now)
    {
        LastUserId = userId;
        UpdatedAt = now;
    }

    /// <summary>Следующий после последнего назначенного (по порядку id), с начала — если дошли до конца.</summary>
    public static Guid Next(IReadOnlyList<Guid> orderedCandidates, Guid? lastUserId) =>
        lastUserId is { } last && orderedCandidates.FirstOrDefault(id => id.CompareTo(last) > 0) is var next && next != Guid.Empty
            ? next
            : orderedCandidates[0];
}
