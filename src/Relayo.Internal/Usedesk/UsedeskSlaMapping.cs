using Relayo.Core.Sla;

namespace Relayo.Internal.Usedesk;

/// <summary>
/// Политика SLA Usedesk в виде политики Relayo. <paramref name="Notes"/> — оговорки (политика переносится с ними как есть).
/// </summary>
public sealed record SlaPolicyMapping(SlaPolicyInput Input, IReadOnlyList<string> Notes);

/// <summary>Перенесённая политика SLA: на неё ссылаются правила (update_sla_policy, условие sla_policy).</summary>
public sealed record UsedeskSlaLink(Guid Id, string Name, bool Active);

/// <summary>
/// Сопоставление политик SLA Usedesk (sla, sla_options) с политиками Relayo — docs/usedesk-migration.md, 2.16.
/// Без обращений к базам: проверяется модульными тестами.
/// </summary>
public static class UsedeskSlaMapping
{
    public static SlaPolicyMapping Policy(UsedeskSlaPolicy p)
    {
        var notes = new List<string>();
        var name = UsedeskMapping.Clip(p.Name, SlaPolicy.NameMaxLength) is { Length: > 0 } n ? n : $"Usedesk SLA {p.Id}";
        if (p.Deleted)
        {
            name = UsedeskMapping.DeletedName(name, SlaPolicy.NameMaxLength);
            notes.Add("Deleted in Usedesk: imported deleted, for rules and the history of old tickets");
        }
        else if (!p.Enabled)
            notes.Add("Disabled in Usedesk: imported disabled");

        // Политика по умолчанию в Usedesk — включённая (выбирается по default, enabled, deleted).
        var isDefault = p.IsDefault && p.Enabled && !p.Deleted;
        if (p.IsDefault && !isDefault)
            notes.Add("Default in Usedesk, but disabled or deleted: imported as an ordinary policy");
        if (isDefault)
            notes.Add("Default policy: becomes the default one if Relayo has none yet");

        var targets = new List<SlaTarget>();
        foreach (var t in p.Targets)
        {
            // 0 — «цели нет» (Usedesk не заводит срок): не переносится и не считается ошибкой.
            if (t.Seconds <= 0)
                continue;
            var metric = Metric(t.Metric);
            var priority = UsedeskRuleMapping.Priority(t.Priority);
            var what = $"{t.Metric ?? "?"} × {t.Priority ?? "no priority"}";
            if (metric is null)
                notes.Add($"Target {what}: unknown metric, not imported");
            else if (t.Priority is null)
                notes.Add($"Target {what}: Usedesk does not use targets without a priority, not imported");
            else if (priority is null)
                notes.Add($"Target {what}: unknown priority, not imported");
            else if (t.Seconds > SlaPolicy.MaxSeconds)
                notes.Add($"Target {what}: longer than a year, not imported");
            // Уникальности в sla_options нет: Usedesk берёт первую строку.
            else if (targets.Any(x => x.Metric == metric && x.Priority == priority))
                notes.Add($"Target {what} is set twice: the first one is imported");
            else
                targets.Add(new SlaTarget(metric.Value, priority.Value, (int)t.Seconds));
        }
        if (targets.Count == 0)
            notes.Add("No targets: SLA is not counted with this policy");

        if (p.UseWorkTime)
            notes.Add("Counted in office hours: set them in Settings → Office hours (around the clock by default)");
        if (p.ChannelId is { } channel)
            notes.Add($"Bound to channel #{channel} in Usedesk (not used since 2022): choose the policy with rules");

        var input = new SlaPolicyInput(name, p.Enabled && !p.Deleted, isDefault, p.UseWorkTime, p.CountPrivateComments,
            p.ByAssignee, targets);
        return new SlaPolicyMapping(input, notes);
    }

    /// <summary>sla_option_types.key → метрика: на проде first_reply_time…, в коде Usedesk — first_reply….</summary>
    internal static SlaMetric? Metric(string? key) => key?.Trim().ToLowerInvariant() switch
    {
        "first_reply_time" or "first_reply" => SlaMetric.FirstReply,
        "next_reply_time" or "next_reply" => SlaMetric.NextReply,
        "close_time" or "close" => SlaMetric.Resolution,
        _ => null,
    };
}
