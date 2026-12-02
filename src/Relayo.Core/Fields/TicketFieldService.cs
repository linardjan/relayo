using Microsoft.EntityFrameworkCore;
using Relayo.Core.Automation;
using Relayo.Core.Data;

namespace Relayo.Core.Fields;

/// <summary>Значение доп. поля до и после изменения (id варианта, текст или «true»; null — пусто): для правил «было → стало».</summary>
public sealed record FieldChange(string? Before, string? After);

public sealed record TicketFieldOptionView(Guid Id, string Name, bool IsHidden, bool IsDeleted);

public sealed record TicketFieldView(
    Guid Id,
    string Name,
    TicketFieldType Type,
    int Position,
    bool IsActive,
    bool IsHidden,
    bool IsRequired,
    bool IsReadOnly,
    IReadOnlyList<Guid> AgentGroupIds,
    Guid? ParentFieldId,
    TicketFieldConditions Conditions,
    int? UsedeskId,
    IReadOnlyList<TicketFieldOptionView> Options);

/// <param name="Id">Пусто — новый вариант. Варианты, которых нет в списке, удаляются (выбранные у тикетов — помечаются).</param>
public sealed record TicketFieldOptionInput(Guid? Id, string Name, bool IsHidden = false);

public sealed record TicketFieldInput(
    string Name,
    TicketFieldType Type,
    bool IsActive,
    bool IsHidden,
    bool IsRequired,
    Guid? ParentFieldId,
    TicketFieldConditions? Conditions,
    IReadOnlyList<TicketFieldOptionInput>? Options,
    bool IsReadOnly = false,
    IReadOnlyList<Guid>? AgentGroupIds = null);

/// <summary>Вариант из Usedesk: id там и подпись.</summary>
/// <summary>Вариант из Usedesk; удалённый (<paramref name="IsDeleted"/>) переносится помеченным — для истории.</summary>
public sealed record ImportedFieldOption(int UsedeskId, string Name, bool IsHidden, bool IsDeleted = false);

public sealed record TicketFieldChoice(Guid Id, string Name);

/// <summary>Доп. поле в карточке тикета: варианты для выбора и текущее значение (id варианта, текст или «true»).</summary>
/// <param name="IsReadOnly">Сотрудник видит значение, но поменять не может.</param>
public sealed record TicketFieldCard(Guid Id, string Name, TicketFieldType Type, bool IsRequired, Guid? ParentFieldId,
    IReadOnlyList<TicketFieldChoice> Options, string? Value, bool IsReadOnly = false);

/// <summary>
/// Доп. поля тикета (docs/usedesk-migration.md, 2.13): справочник для администратора, значения у тикетов
/// для сотрудников и правил.
/// </summary>
public sealed class TicketFieldService(RelayoDbContext db, RuleService rules, RuleContextLoader contexts, TimeProvider time)
{
    private const int MaxOptions = 2000;
    private const int MaxParentDepth = 10;

    public async Task<IReadOnlyList<TicketFieldView>> ListAsync(CancellationToken ct) =>
        (await LoadAllAsync(tracking: false, ct)).Select(ToView).ToList();

    public async Task<TicketFieldView> GetAsync(Guid id, CancellationToken ct) => ToView(await FindAsync(id, tracking: false, ct));

    public async Task<TicketFieldView> CreateAsync(TicketFieldInput input, CancellationToken ct)
    {
        var field = new TicketField(input.Name, input.Type, await NextPositionAsync(ct), time.GetUtcNow());
        db.TicketFields.Add(field);
        await ApplyInputAsync(field, input, ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(field.Id, ct);
    }

    public async Task<TicketFieldView> UpdateAsync(Guid id, TicketFieldInput input, CancellationToken ct)
    {
        var field = await FindAsync(id, tracking: true, ct);
        if (input.Type != field.Type)
            throw Invalid("The type of a field cannot be changed: create a new field");
        field.Rename(input.Name);
        await ApplyInputAsync(field, input, ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>
    /// Удаляет поле вместе со значениями у тикетов. Поле, на которое ссылаются правила или условия показа других полей,
    /// удалить нельзя: они перестали бы работать молча.
    /// </summary>
    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var field = await FindAsync(id, tracking: true, ct);
        var usedBy = (await db.Rules.AsNoTracking().ToListAsync(ct))
            .Where(r => UsesField(r.Definition, id)).Select(r => $"rule “{r.Name}”")
            .Concat((await db.TicketFields.AsNoTracking().Where(f => f.Id != id).ToListAsync(ct))
                .Where(f => f.ParentFieldId == id || f.Conditions.All.Concat(f.Conditions.Any).Any(c => c.FieldId == id))
                .Select(f => $"field “{f.Name}”"))
            .ToList();
        if (usedBy.Count > 0)
            throw new DomainException(ErrorCodes.HasHistory, $"The field is used by {string.Join(", ", usedBy.Take(5))}");

        await db.TicketFieldValues.Where(v => v.FieldId == id).ExecuteDeleteAsync(ct);
        db.TicketFields.Remove(field);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Новый порядок в карточке тикета: id полей сверху вниз. Поля, которых нет в списке, идут после.</summary>
    public async Task<IReadOnlyList<TicketFieldView>> ReorderAsync(IReadOnlyList<Guid> order, CancellationToken ct)
    {
        var fields = await db.TicketFields.OrderBy(f => f.Position).ThenBy(f => f.CreatedAt).ToListAsync(ct);
        var ordered = order.Distinct().Select(id => fields.FirstOrDefault(f => f.Id == id)).OfType<TicketField>()
            .Concat(fields.Where(f => !order.Contains(f.Id)))
            .ToList();
        for (var i = 0; i < ordered.Count; i++)
            ordered[i].MoveTo(i);
        await db.SaveChangesAsync(ct);
        return await ListAsync(ct);
    }

    /// <summary>
    /// Поле из Usedesk: встаёт в конец и запоминает id Usedesk у себя и у вариантов. Родительское поле и условия
    /// показа ссылаются на другие поля — их задаёт <see cref="LinkImportedAsync"/>, когда перенесены все.
    /// </summary>
    public async Task<Guid> ImportAsync(string name, TicketFieldType type, bool isActive, bool isHidden, bool isRequired,
        bool isReadOnly, int usedeskId, IReadOnlyList<ImportedFieldOption> options, CancellationToken ct)
    {
        if (await db.TicketFields.AnyAsync(f => f.UsedeskId == usedeskId, ct))
            throw Invalid("Already imported");
        if (options.Count > MaxOptions)
            throw Invalid($"Up to {MaxOptions} options per field");
        var field = new TicketField(name, type, await NextPositionAsync(ct), time.GetUtcNow());
        field.Configure(isActive, isHidden, isRequired, isReadOnly);
        field.LinkUsedesk(usedeskId);
        if (type == TicketFieldType.List)
        {
            var position = 0;
            foreach (var o in options)
            {
                var option = new TicketFieldOption(field.Id, o.Name, position++);
                option.Update(o.Name, option.Position, o.IsHidden);
                if (o.IsDeleted)
                    option.MarkDeleted();
                option.LinkUsedesk(o.UsedeskId);
                field.Options.Add(option);
            }
        }
        db.TicketFields.Add(field);
        await db.SaveChangesAsync(ct);
        return field.Id;
    }

    /// <summary>Родительское поле и условия показа перенесённого поля.</summary>
    public async Task LinkImportedAsync(Guid id, Guid? parentFieldId, TicketFieldConditions conditions, CancellationToken ct)
    {
        var field = await FindAsync(id, tracking: true, ct);
        await SetParentAsync(field, parentFieldId, ct);
        field.SetConditions(await ValidateConditionsAsync(conditions, ct));
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Поля в карточке тикета: включённые, не скрытые от сотрудников, доступные группам сотрудника и подходящие тикету
    /// по условиям показа.
    /// </summary>
    public async Task<IReadOnlyList<TicketFieldCard>> CardAsync(Guid ticketId, Guid userId, CancellationToken ct)
    {
        var (groups, isAdmin) = await AccessAsync(userId, ct);
        var ticket = await db.Tickets.AsNoTracking().Include(t => t.Chats).SingleOrDefaultAsync(t => t.Id == ticketId, ct)
                     ?? throw new DomainException(ErrorCodes.TicketNotFound, "Ticket not found");
        var fields = await LoadAllAsync(tracking: false, ct);
        if (fields.Count == 0)
            return [];
        var context = (await contexts.LoadAsync(ticket, null, ct)).Conditions;
        var values = context.Fields ?? new Dictionary<Guid, string>();
        var visible = Visibility(fields, context);

        return fields.Where(f => f is { IsActive: true, IsHidden: false } && f.AvailableTo(groups, isAdmin) && visible(f))
            .Select(f =>
            {
                var value = values.GetValueOrDefault(f.Id);
                var options = f.Options
                    .Where(o => (!o.IsDeleted && !o.IsHidden) || o.Id.ToString() == value)
                    .OrderBy(o => o.Position)
                    .Select(o => new TicketFieldChoice(o.Id, o.Name)).ToList();
                return new TicketFieldCard(f.Id, f.Name, f.Type, f.IsRequired, f.ParentFieldId, options, value, f.IsReadOnly);
            })
            .ToList();
    }

    /// <summary>Значение поля, заданное сотрудником. Пусто — стереть. Возвращает null, если ничего не поменялось.</summary>
    public async Task<FieldChange?> SetValueAsync(Guid ticketId, Guid fieldId, Guid userId, string? value, CancellationToken ct)
    {
        var ticket = await db.Tickets.SingleOrDefaultAsync(t => t.Id == ticketId, ct)
                     ?? throw new DomainException(ErrorCodes.TicketNotFound, "Ticket not found");
        var field = await db.TicketFields.AsNoTracking().Include(f => f.Options).SingleOrDefaultAsync(f => f.Id == fieldId, ct)
                    ?? throw new DomainException(ErrorCodes.TicketFieldNotFound, "Field not found");
        if (!field.IsActive || field.IsHidden || field.IsReadOnly)
            throw Invalid("This field is filled in only by rules and integrations");
        var (groups, isAdmin) = await AccessAsync(userId, ct);
        if (!field.AvailableTo(groups, isAdmin))
            throw Invalid("This field is not available to your agent groups");
        var (change, problem) = await ApplyAsync(ticketId, field, value, forAgent: true, ct);
        if (problem is not null)
            throw Invalid(problem);
        if (change is not null)
        {
            ticket.MarkUpdated(time.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        return change;
    }

    /// <summary>
    /// Значение поля у тикета без сохранения: правила сохраняют всё разом. Problem — почему нельзя (поле выключено,
    /// нет такого варианта).
    /// </summary>
    public async Task<(FieldChange? Change, string? Problem)> ApplyAsync(Guid ticketId, Guid fieldId, string? value, CancellationToken ct)
    {
        var field = await db.TicketFields.AsNoTracking().Include(f => f.Options).SingleOrDefaultAsync(f => f.Id == fieldId, ct);
        if (field is null)
            return (null, "field not found");
        if (!field.IsActive)
            return (null, $"field “{field.Name}” is disabled");
        return await ApplyAsync(ticketId, field, value, forAgent: false, ct);
    }

    private async Task<(FieldChange? Change, string? Problem)> ApplyAsync(Guid ticketId, TicketField field, string? value, bool forAgent,
        CancellationToken ct)
    {
        var (parsed, problem) = Parse(field, value, forAgent);
        if (problem is not null)
            return (null, problem);

        // Правило может задать одно поле дважды за запуск: второй раз находим ещё не сохранённое значение.
        var existing = db.TicketFieldValues.Local.FirstOrDefault(v => v.TicketId == ticketId && v.FieldId == field.Id
                                                                    && db.Entry(v).State != EntityState.Deleted)
                       ?? await db.TicketFieldValues.SingleOrDefaultAsync(v => v.TicketId == ticketId && v.FieldId == field.Id, ct);
        var before = existing?.AsString is { Length: > 0 } b ? b : null;
        if (parsed is not { } set)
        {
            if (existing is null)
                return (null, null);
            db.TicketFieldValues.Remove(existing);
            return (new FieldChange(before, null), null);
        }
        if (existing is null)
        {
            var added = new TicketFieldValue(ticketId, field.Id, set.OptionId, set.Text);
            db.TicketFieldValues.Add(added);
            return (new FieldChange(null, added.AsString), null);
        }
        if (existing.OptionId == set.OptionId && existing.Text == set.Text)
            return (null, null);
        existing.Set(set.OptionId, set.Text);
        return (new FieldChange(before, existing.AsString), null);
    }

    /// <summary>
    /// Значение по типу поля: id варианта, текст, «true» / «false» у флажка. Пусто, «none» и неотмеченный флажок —
    /// значения нет (null).
    /// </summary>
    internal static ((Guid? OptionId, string? Text)? Value, string? Problem) Parse(TicketField field, string? value, bool forAgent)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value) || value == "none")
            return (null, null);
        switch (field.Type)
        {
            case TicketFieldType.Checkbox:
                return value switch
                {
                    "true" => ((null, TicketFieldValue.Checked), null),
                    "false" => (null, null),
                    _ => (null, $"“{value}” is not valid for a checkbox"),
                };
            case TicketFieldType.Text:
                return value.Length > TicketFieldValue.TextMaxLength
                    ? (null, $"Text must be up to {TicketFieldValue.TextMaxLength} characters")
                    : ((null, value), null);
            default:
                // Сотрудник выбирает из видимых вариантов; правило может поставить и скрытый (так делают в Usedesk).
                var option = Guid.TryParse(value, out var optionId)
                    ? field.Options.FirstOrDefault(o => o.Id == optionId && !o.IsDeleted && (!forAgent || !o.IsHidden))
                    : null;
                return option is null ? (null, $"field “{field.Name}” has no such option") : ((option.Id, null), null);
        }
    }

    /// <summary>
    /// Видно ли поле тикету: подходят условия показа, а у родительского поля (если есть) есть значение и оно само видно.
    /// Скрытый от сотрудников родитель тоже открывает дочернее поле: его заполняют правила.
    /// </summary>
    internal static Func<TicketField, bool> Visibility(IReadOnlyList<TicketField> fields, RuleContext context)
    {
        var byId = fields.ToDictionary(f => f.Id);
        var values = context.Fields ?? new Dictionary<Guid, string>();
        var cache = new Dictionary<Guid, bool>();

        bool Visible(TicketField field, int depth)
        {
            if (cache.TryGetValue(field.Id, out var known))
                return known;
            var result = field.IsActive
                         && RuleMatcher.Matches(field.Conditions.All, field.Conditions.Any, context)
                         && (field.ParentFieldId is not { } parentId
                             || (depth < MaxParentDepth && byId.TryGetValue(parentId, out var parent)
                                 && values.ContainsKey(parentId) && Visible(parent, depth + 1)));
            cache[field.Id] = result;
            return result;
        }

        return f => Visible(f, 0);
    }

    /// <summary>Группы сотрудника и признак администратора: администратор видит все поля.</summary>
    private async Task<(IReadOnlyCollection<Guid> Groups, bool IsAdmin)> AccessAsync(Guid userId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.GroupIds, u.Role }).SingleOrDefaultAsync(ct);
        return user is null ? ([], false) : (user.GroupIds, user.Role == Users.UserRole.Admin);
    }

    private async Task ApplyInputAsync(TicketField field, TicketFieldInput input, CancellationToken ct)
    {
        field.Configure(input.IsActive, input.IsHidden, input.IsRequired, input.IsReadOnly);
        var groupIds = (input.AgentGroupIds ?? []).Distinct().ToList();
        if (groupIds.Count > 0 && await db.AgentGroups.CountAsync(g => groupIds.Contains(g.Id), ct) != groupIds.Count)
            throw new DomainException(ErrorCodes.GroupNotFound, "Agent group not found");
        field.SetAgentGroups(groupIds);
        await SetParentAsync(field, input.ParentFieldId, ct);
        field.SetConditions(await ValidateConditionsAsync(input.Conditions ?? TicketFieldConditions.None, ct));
        if (field.Type == TicketFieldType.List)
            await SetOptionsAsync(field, input.Options ?? [], ct);
    }

    private async Task SetParentAsync(TicketField field, Guid? parentFieldId, CancellationToken ct)
    {
        if (parentFieldId is { } parentId)
        {
            var parents = await db.TicketFields.AsNoTracking().Select(f => new { f.Id, f.ParentFieldId }).ToListAsync(ct);
            if (parents.All(p => p.Id != parentId))
                throw new DomainException(ErrorCodes.TicketFieldNotFound, "Parent field not found");
            // Родитель не должен оказаться потомком этого поля.
            var current = (Guid?)parentId;
            for (var depth = 0; current is { } c; depth++)
            {
                if (c == field.Id || depth > MaxParentDepth)
                    throw Invalid("The parent field cannot be a child of this field");
                current = parents.FirstOrDefault(p => p.Id == c)?.ParentFieldId;
            }
        }
        field.SetParent(parentFieldId);
    }

    /// <summary>
    /// Варианты по списку из админки: есть id — обновить, нет — добавить; пропавшие — удалить, а выбранные у тикетов
    /// пометить удалёнными (у старых тикетов значение остаётся).
    /// </summary>
    private async Task SetOptionsAsync(TicketField field, IReadOnlyList<TicketFieldOptionInput> input, CancellationToken ct)
    {
        if (input.Count > MaxOptions)
            throw Invalid($"Up to {MaxOptions} options per field");
        var names = input.Select(o => o.Name?.Trim() ?? string.Empty).ToList();
        if (names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twin)
            throw Invalid($"Option “{twin.Key}” is listed twice");

        var kept = new HashSet<Guid>();
        for (var i = 0; i < input.Count; i++)
        {
            var o = input[i];
            var option = o.Id is { } id ? field.Options.FirstOrDefault(x => x.Id == id) : null;
            if (option is null)
            {
                option = new TicketFieldOption(field.Id, o.Name, i);
                field.Options.Add(option);
            }
            option.Update(o.Name, i, o.IsHidden);
            kept.Add(option.Id);
        }

        var removed = field.Options.Where(o => !kept.Contains(o.Id) && !o.IsDeleted).ToList();
        if (removed.Count == 0)
            return;
        var removedIds = removed.Select(o => o.Id).ToList();
        var inUse = (await db.TicketFieldValues.Where(v => v.OptionId != null && removedIds.Contains(v.OptionId.Value))
            .Select(v => v.OptionId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        foreach (var option in removed)
        {
            if (inUse.Contains(option.Id))
                option.MarkDeleted();
            else
                field.Options.Remove(option);
        }
    }

    private async Task<TicketFieldConditions> ValidateConditionsAsync(TicketFieldConditions conditions, CancellationToken ct) =>
        new(await rules.ValidateConditionsAsync(conditions.All ?? [], forField: true, ct),
            await rules.ValidateConditionsAsync(conditions.Any ?? [], forField: true, ct));

    private static bool UsesField(RuleDefinition d, Guid id) =>
        d.WhenAll.Concat(d.WhenAny).Any(t => t.FieldId == id)
        || d.WhatAll.Concat(d.WhatAny).Any(c => c.FieldId == id)
        || d.Actions.Any(a => a.FieldId == id);

    private async Task<int> NextPositionAsync(CancellationToken ct) =>
        (await db.TicketFields.MaxAsync(f => (int?)f.Position, ct) ?? -1) + 1;

    private async Task<List<TicketField>> LoadAllAsync(bool tracking, CancellationToken ct)
    {
        var query = db.TicketFields.Include(f => f.Options).OrderBy(f => f.Position).ThenBy(f => f.CreatedAt).AsSplitQuery();
        return await (tracking ? query : query.AsNoTracking()).ToListAsync(ct);
    }

    private async Task<TicketField> FindAsync(Guid id, bool tracking, CancellationToken ct)
    {
        var query = db.TicketFields.Include(f => f.Options);
        return await (tracking ? query : query.AsNoTracking()).SingleOrDefaultAsync(f => f.Id == id, ct)
               ?? throw new DomainException(ErrorCodes.TicketFieldNotFound, "Field not found");
    }

    private static DomainException Invalid(string message) => new(ErrorCodes.InvalidInput, message);

    private static TicketFieldView ToView(TicketField f) => new(
        f.Id, f.Name, f.Type, f.Position, f.IsActive, f.IsHidden, f.IsRequired, f.IsReadOnly, f.AgentGroupIds, f.ParentFieldId,
        f.Conditions, f.UsedeskId,
        f.Options.Where(o => !o.IsDeleted).OrderBy(o => o.Position)
            .Select(o => new TicketFieldOptionView(o.Id, o.Name, o.IsHidden, o.IsDeleted)).ToList());
}
