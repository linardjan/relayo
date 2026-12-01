using Microsoft.EntityFrameworkCore;
using Relayo.Core.Automation;
using Relayo.Core.Data;

namespace Relayo.Core.Sla;

public sealed record SlaPolicyView(Guid Id, string Name, bool IsEnabled, bool IsDefault, bool UseWorkingHours, bool CountNotes,
    bool ByAssignee, int Position, bool IsDeleted, IReadOnlyList<SlaTarget> Targets, int? UsedeskId);

public sealed record SlaPolicyInput(string Name, bool IsEnabled, bool IsDefault, bool UseWorkingHours, bool CountNotes,
    bool ByAssignee, IReadOnlyList<SlaTarget>? Targets);

/// <summary>Политика для выбора в правилах и в карточке тикета.</summary>
public sealed record SlaPolicyChoice(Guid Id, string Name, bool IsDefault, bool IsActive);

/// <summary>
/// Политики SLA («Settings → SLA», как в Usedesk): политика по умолчанию — одна; остальные ставят правила.
/// Удалённая остаётся у тикетов и в истории, но не предлагается.
/// </summary>
public sealed class SlaService(RelayoDbContext db, SlaTracker tracker, TimeProvider time)
{
    public async Task<IReadOnlyList<SlaPolicyView>> ListAsync(CancellationToken ct) =>
        (await db.SlaPolicies.AsNoTracking().Where(p => !p.IsDeleted).ToListAsync(ct))
        .OrderByDescending(p => p.IsDefault).ThenBy(p => p.Position).ThenBy(p => p.Name)
        .Select(ToView).ToList();

    /// <summary>Для правил и карточки: все, кроме удалённых, плюс удалённые, если на них ещё ссылаются.</summary>
    public async Task<IReadOnlyList<SlaPolicyChoice>> ChoicesAsync(CancellationToken ct) =>
        (await db.SlaPolicies.AsNoTracking().ToListAsync(ct))
        .OrderByDescending(p => p.IsDefault).ThenBy(p => p.IsDeleted).ThenBy(p => p.Position).ThenBy(p => p.Name)
        .Select(p => new SlaPolicyChoice(p.Id, p.Name, p.IsDefault, p.IsActive)).ToList();

    public async Task<SlaPolicyView> GetAsync(Guid id, CancellationToken ct) => ToView(await FindAsync(id, ct));

    public async Task<SlaPolicyView> CreateAsync(SlaPolicyInput input, CancellationToken ct)
    {
        var policy = new SlaPolicy(input.Name, time.GetUtcNow());
        policy.MoveTo(await db.SlaPolicies.Select(p => (int?)p.Position).MaxAsync(ct) is { } max ? max + 1 : 0);
        db.SlaPolicies.Add(policy);
        await ApplyAsync(policy, input, ct);
        return ToView(policy);
    }

    public async Task<SlaPolicyView> UpdateAsync(Guid id, SlaPolicyInput input, CancellationToken ct)
    {
        var policy = await FindAsync(id, ct);
        await ApplyAsync(policy, input, ct);
        return ToView(policy);
    }

    /// <summary>Перенос из Usedesk: политика встаёт в конец списка; удалённая — помеченной.</summary>
    public async Task<Guid> ImportAsync(SlaPolicyInput input, int usedeskId, bool deleted, CancellationToken ct)
    {
        if (await db.SlaPolicies.AnyAsync(p => p.UsedeskId == usedeskId, ct))
            throw new DomainException(ErrorCodes.InvalidInput, "Already imported");
        // Политика по умолчанию одна: если в Relayo она уже есть, перенесённая ею не становится.
        var keepDefault = input.IsDefault && !deleted && !await db.SlaPolicies.AnyAsync(p => p.IsDefault && !p.IsDeleted, ct);
        var created = await CreateAsync(input with { IsDefault = keepDefault }, ct);
        var policy = await db.SlaPolicies.SingleAsync(p => p.Id == created.Id, ct);
        policy.LinkUsedesk(usedeskId);
        if (deleted)
            policy.MarkDeleted(time.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return policy.Id;
    }

    /// <summary>Порядок активных политик (перетаскиванием, как в Usedesk).</summary>
    public async Task<IReadOnlyList<SlaPolicyView>> ReorderAsync(IReadOnlyList<Guid> order, CancellationToken ct)
    {
        var policies = await db.SlaPolicies.Where(p => !p.IsDeleted).ToListAsync(ct);
        foreach (var p in policies)
            p.MoveTo(order.ToList().IndexOf(p.Id) is >= 0 and var i ? i : order.Count + p.Position);
        await db.SaveChangesAsync(ct);
        return await ListAsync(ct);
    }

    /// <summary>
    /// Удаление: политика остаётся у старых тикетов и в истории, новые сроки по ней не заводятся. По умолчанию — нельзя
    /// (сначала назначить другую), из правил — нельзя.
    /// </summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var policy = await FindAsync(id, ct);
        if (policy.IsDefault)
            throw new DomainException(ErrorCodes.InvalidInput, "Make another policy the default one first");
        var rules = await db.Rules.AsNoTracking().Select(r => new { r.Name, r.Definition }).ToListAsync(ct);
        if (rules.FirstOrDefault(r => UsesPolicy(r.Definition, id)) is { } rule)
            throw new DomainException(ErrorCodes.HasHistory, $"The policy is used by the rule “{rule.Name}”");
        policy.MarkDeleted(time.GetUtcNow());
        await tracker.RecountAsync(policy, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Ссылается ли правило на политику: условие «политика SLA» или действие «изменить политику».</summary>
    public static bool UsesPolicy(RuleDefinition d, Guid policyId)
    {
        var value = policyId.ToString();
        return d.WhatAll.Concat(d.WhatAny).Any(c => c.Field == "sla_policy" && string.Equals(c.Value, value, StringComparison.OrdinalIgnoreCase))
               || d.Actions.Any(a => a.Type == "set_sla_policy" && string.Equals(a.Value, value, StringComparison.OrdinalIgnoreCase));
    }

    private async Task ApplyAsync(SlaPolicy policy, SlaPolicyInput input, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (policy.IsDefault && (!input.IsDefault || !input.IsEnabled))
            throw new DomainException(ErrorCodes.InvalidInput, "The default policy stays enabled: make another policy the default one instead");
        policy.Update(input.Name, input.IsEnabled || input.IsDefault, input.UseWorkingHours, input.CountNotes, input.ByAssignee,
            input.Targets ?? [], now);
        if (input.IsDefault && !policy.IsDefault)
        {
            foreach (var other in await db.SlaPolicies.Where(p => p.IsDefault && p.Id != policy.Id).ToListAsync(ct))
                other.SetDefault(false);
            policy.SetDefault(true);
        }
        await tracker.RecountAsync(policy, ct);
        await db.SaveChangesAsync(ct);
    }

    private async Task<SlaPolicy> FindAsync(Guid id, CancellationToken ct) =>
        await db.SlaPolicies.SingleOrDefaultAsync(p => p.Id == id && !p.IsDeleted, ct)
        ?? throw new DomainException(ErrorCodes.SlaPolicyNotFound, "SLA policy not found");

    private static SlaPolicyView ToView(SlaPolicy p) => new(p.Id, p.Name, p.IsEnabled, p.IsDefault, p.UseWorkingHours,
        p.CountNotes, p.ByAssignee, p.Position, p.IsDeleted, p.Targets, p.UsedeskId);
}
