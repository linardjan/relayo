using Microsoft.EntityFrameworkCore;
using Relayo.Core.Conversations;
using Relayo.Core.Data;
using Relayo.Core.Fields;

namespace Relayo.Core.Automation;

public sealed record RuleSummary(Guid Id, string Name, bool IsEnabled, bool IsManual, int Position, DateTimeOffset UpdatedAt);

public sealed record RuleExecutionView(DateTimeOffset CreatedAt, string RuleName, long TicketNumber, string Trigger,
    bool Applied, string Details);

public sealed record RuleRevisionView(Guid Id, string UserName, string Summary, DateTimeOffset CreatedAt);

public sealed record RuleView(
    Guid Id,
    string Name,
    string? Description,
    bool IsEnabled,
    bool IsManual,
    bool UseWordForms,
    bool IgnoreHtml,
    bool StopProcessing,
    RuleDefinition Definition,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<RuleRevisionView> Revisions,
    bool IgnoreRuleChanges = false);

public sealed record RuleInput(
    string Name,
    string? Description,
    bool IsEnabled,
    bool IsManual,
    bool UseWordForms,
    bool IgnoreHtml,
    bool StopProcessing,
    RuleDefinition Definition,
    bool IgnoreRuleChanges = false);

/// <summary>Автоматические правила: список с порядком применения, настройка, история изменений.</summary>
public sealed class RuleService(RelayoDbContext db, Security.SecretProtector protector, TimeProvider time)
{
    private const int MaxItemsPerGroup = 50;
    private const int MaxMinutes = 7 * 24 * 60;
    private const int RevisionsShown = 100;

    public async Task<IReadOnlyList<RuleSummary>> ListAsync(CancellationToken ct) =>
        await db.Rules.AsNoTracking().OrderBy(r => r.Position).ThenBy(r => r.CreatedAt)
            .Select(r => new RuleSummary(r.Id, r.Name, r.IsEnabled, r.IsManual, r.Position, r.UpdatedAt))
            .ToListAsync(ct);

    /// <summary>Журнал срабатываний за последние дни: для выгрузки в CSV.</summary>
    public async Task<IReadOnlyList<RuleExecutionView>> ExecutionsAsync(int days, CancellationToken ct)
    {
        var since = time.GetUtcNow().AddDays(-Math.Clamp(days, 1, 90));
        return await db.RuleExecutions.AsNoTracking().Where(e => e.CreatedAt >= since)
            .OrderByDescending(e => e.CreatedAt).Take(50_000)
            .Select(e => new RuleExecutionView(e.CreatedAt, e.RuleName, e.TicketNumber, e.Trigger, e.Applied, e.Details))
            .ToListAsync(ct);
    }

    public async Task<RuleView> GetAsync(Guid id, CancellationToken ct)
    {
        var rule = await FindAsync(id, ct);
        var revisions = await db.RuleRevisions.AsNoTracking().Where(r => r.RuleId == id)
            .OrderByDescending(r => r.CreatedAt).Take(RevisionsShown)
            .Select(r => new RuleRevisionView(r.Id, r.UserName, r.Summary, r.CreatedAt))
            .ToListAsync(ct);
        return ToView(rule, revisions);
    }

    public async Task<RuleView> CreateAsync(RuleInput input, Guid userId, CancellationToken ct)
    {
        var (name, description, definition) = await ValidateAsync(input, ct);
        var now = time.GetUtcNow();
        // Новое правило встаёт в конец списка: последним по порядку применения.
        var position = (await db.Rules.MaxAsync(r => (int?)r.Position, ct) ?? -1) + 1;
        var rule = new Rule(name, position, now);
        rule.Update(name, description, input.IsEnabled, input.IsManual, input.UseWordForms, input.IgnoreHtml, input.StopProcessing, definition, now,
            input.IgnoreRuleChanges);
        db.Rules.Add(rule);
        db.RuleRevisions.Add(new RuleRevision(rule.Id, userId, await UserNameAsync(userId, ct), "Created", now));
        await db.SaveChangesAsync(ct);
        return await GetAsync(rule.Id, ct);
    }

    /// <summary>
    /// Правило из Usedesk: встаёт в конец списка, как новое, и запоминает id Usedesk — повторный импорт его не дублирует.
    /// </summary>
    public async Task<Guid> ImportAsync(RuleInput input, int usedeskId, Guid? userId, CancellationToken ct)
    {
        if (await db.Rules.AnyAsync(r => r.UsedeskId == usedeskId, ct))
            throw Invalid("Already imported");
        var (name, description, definition) = await ValidateAsync(input, ct);
        var now = time.GetUtcNow();
        var position = (await db.Rules.MaxAsync(r => (int?)r.Position, ct) ?? -1) + 1;
        var rule = new Rule(name, position, now);
        rule.Update(name, description, input.IsEnabled, input.IsManual, input.UseWordForms, input.IgnoreHtml, input.StopProcessing, definition, now,
            input.IgnoreRuleChanges);
        rule.LinkUsedesk(usedeskId);
        db.Rules.Add(rule);
        var userName = userId is { } id ? await UserNameAsync(id, ct) : "Usedesk import";
        db.RuleRevisions.Add(new RuleRevision(rule.Id, userId, userName, $"Imported from Usedesk (rule #{usedeskId})", now));
        await db.SaveChangesAsync(ct);
        return rule.Id;
    }

    public async Task<RuleView> UpdateAsync(Guid id, RuleInput input, Guid userId, CancellationToken ct)
    {
        var rule = await FindAsync(id, ct);
        var (name, description, definition) = await ValidateAsync(input, ct, rule);
        var changes = Describe(rule, name, description, input, definition);
        if (changes.Count == 0)
            return await GetAsync(id, ct);

        var now = time.GetUtcNow();
        rule.Update(name, description, input.IsEnabled, input.IsManual, input.UseWordForms, input.IgnoreHtml, input.StopProcessing, definition, now,
            input.IgnoreRuleChanges);
        db.RuleRevisions.Add(new RuleRevision(rule.Id, userId, await UserNameAsync(userId, ct), string.Join("; ", changes), now));
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var rule = await FindAsync(id, ct);
        db.Rules.Remove(rule);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Новый порядок применения: id правил сверху вниз. Правила, которых нет в списке, идут после.</summary>
    public async Task<IReadOnlyList<RuleSummary>> ReorderAsync(IReadOnlyList<Guid> order, CancellationToken ct)
    {
        var rules = await db.Rules.OrderBy(r => r.Position).ThenBy(r => r.CreatedAt).ToListAsync(ct);
        var ordered = order.Distinct().Select(id => rules.FirstOrDefault(r => r.Id == id)).OfType<Rule>()
            .Concat(rules.Where(r => !order.Contains(r.Id)))
            .ToList();
        for (var i = 0; i < ordered.Count; i++)
            ordered[i].MoveTo(i);
        await db.SaveChangesAsync(ct);
        return await ListAsync(ct);
    }

    /// <param name="saved">Правило до изменения: из него берутся замаскированные в админке части HTTP-запросов.</param>
    private async Task<(string Name, string? Description, RuleDefinition Definition)> ValidateAsync(RuleInput input,
        CancellationToken ct, Rule? saved = null)
    {
        var name = input.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > Rule.NameMaxLength)
            throw Invalid($"Name must be 1-{Rule.NameMaxLength} characters");
        var description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        if (description is { Length: > Rule.DescriptionMaxLength })
            throw Invalid($"Description must be up to {Rule.DescriptionMaxLength} characters");

        var d = input.Definition ?? RuleDefinition.Empty;
        var whenAll = d.WhenAll ?? [];
        var whenAny = d.WhenAny ?? [];
        var whatAll = d.WhatAll ?? [];
        var whatAny = d.WhatAny ?? [];
        var actions = d.Actions ?? [];
        if (new[] { whenAll.Count, whenAny.Count, whatAll.Count, whatAny.Count, actions.Count }.Any(c => c > MaxItemsPerGroup))
            throw Invalid($"Up to {MaxItemsPerGroup} items per block");
        // Выключенное правило может быть черновиком: так переносятся правила Usedesk, у которых в Relayo
        // нет пары ни одному событию или действию (docs/usedesk-migration.md, 2.12).
        if (input.IsEnabled && whenAll.Count + whenAny.Count == 0 && !input.IsManual)
            throw Invalid("Add at least one event in “When” or mark the rule as manual");
        if (input.IsEnabled && actions.Count == 0)
            throw Invalid("Add at least one action in “Do”");

        // «Изменилось доп. поле»: конкретное поле или, без него, любое; у поля — «было» и «стало» (пусто — любое).
        var fieldValues = new Dictionary<RuleTrigger, (string? From, string? To)>(ReferenceEqualityComparer.Instance);
        foreach (var trigger in whenAll.Concat(whenAny))
        {
            var type = RuleCatalog.Triggers.FirstOrDefault(x => x.Type == trigger.Type)
                       ?? throw Invalid($"Unknown event “{trigger.Type}”");
            if (type.HasMinutes && trigger.Minutes is not (> 0 and <= MaxMinutes))
                throw Invalid($"Set the number of minutes (1-{MaxMinutes}) for a timer event");
            if (type.Type == RuleCatalog.FieldChanged && trigger.FieldId is { } fieldId)
            {
                var field = await FieldAsync(fieldId, ct);
                string? Value(string? v) => Normalize(v) is { } set ? FieldValue(field, set, forCondition: true) : null;
                fieldValues[trigger] = (Value(trigger.From), Value(trigger.To));
            }
        }
        RuleTrigger Checked(RuleTrigger x)
        {
            var (from, to) = fieldValues.TryGetValue(x, out var v) ? v : (null, null);
            return Trigger(x) with { From = from, To = to };
        }

        var conditions = await ValidateConditionsAsync(whatAll, forField: false, ct);
        var anyConditions = await ValidateConditionsAsync(whatAny, forField: false, ct);

        var checkedActions = new List<RuleAction>();
        foreach (var action in actions)
        {
            var type = RuleCatalog.Actions.FirstOrDefault(x => x.Type == action.Type)
                       ?? throw Invalid($"Unknown action “{action.Type}”");
            if (type.Value == RuleValueKind.Http)
            {
                checkedActions.Add(action with { Value = ProtectRequest(action.Value, saved), FieldId = null });
                continue;
            }
            if (type.Value == RuleValueKind.TicketField)
            {
                var field = await FieldAsync(action.FieldId, ct);
                checkedActions.Add(action with { Value = FieldValue(field, action.Value, forCondition: false) });
                continue;
            }
            if (type.Value == RuleValueKind.Reminder)
            {
                checkedActions.Add(action with
                {
                    Value = ReminderSchedule.Normalize(action.Value)
                            ?? throw Invalid($"Set when to remind: in 1 minute to {ReminderSchedule.MaxMinutes / 60 / 24} days, or at a time of day (HH:mm)"),
                    FieldId = null,
                });
                continue;
            }
            await ValidateValueAsync(type.Value, action.Value, ct);
            if (type.Type == "set_subject" && action.Value!.Trim().Length > Ticket.SubjectMaxLength)
                throw Invalid($"Subject must be up to {Ticket.SubjectMaxLength} characters");
            checkedActions.Add(action with { Value = Normalize(action.Value), FieldId = null });
        }

        return (name, description, new RuleDefinition(
            whenAll.Select(Checked).ToList(),
            whenAny.Select(Checked).ToList(),
            conditions,
            anyConditions,
            checkedActions));
    }

    /// <summary>
    /// Условия правила или условия показа доп. поля (<paramref name="forField"/>: там нет сообщения, и условия на текст
    /// сообщения не имеют смысла). Возвращает их с нормализованными значениями.
    /// </summary>
    public async Task<IReadOnlyList<RuleCondition>> ValidateConditionsAsync(IReadOnlyList<RuleCondition> conditions, bool forField,
        CancellationToken ct)
    {
        if (conditions.Count > MaxItemsPerGroup)
            throw Invalid($"Up to {MaxItemsPerGroup} items per block");
        var result = new List<RuleCondition>();
        foreach (var condition in conditions)
        {
            var field = RuleCatalog.Conditions.FirstOrDefault(x => x.Field == condition.Field)
                        ?? throw Invalid($"Unknown condition “{condition.Field}”");
            if (forField && field.Field == "message_text")
                throw Invalid("A field cannot depend on the message text");
            if (!field.Operators.Contains(condition.Operator))
                throw Invalid($"Operator “{condition.Operator}” does not fit “{condition.Field}”");
            if (field.Value == RuleValueKind.TicketField)
            {
                var ticketField = await FieldAsync(condition.FieldId, ct);
                if (condition.Operator is "contains" or "not_contains" && ticketField.Type != TicketFieldType.Text)
                    throw Invalid($"“{ticketField.Name}”: “contains” works only with text fields");
                result.Add(condition with { Value = FieldValue(ticketField, condition.Value, forCondition: true) });
                continue;
            }
            await ValidateValueAsync(field.Value, condition.Value, ct);
            if (condition.Operator == "regex" && !IsValidRegex(condition.Value!))
                throw Invalid($"“{condition.Value}” is not a valid regular expression");
            result.Add(condition with { Value = Normalize(condition.Value), FieldId = null });
        }
        return result;
    }

    /// <summary>
    /// HTTP-запрос из админки (JSON, адрес и заголовки могут быть замаскированы) → зашифрованный. Не изменился —
    /// остаётся прежний шифротекст: иначе каждое сохранение писало бы в историю «“Do” changed».
    /// </summary>
    private string ProtectRequest(string? value, Rule? saved)
    {
        var savedRequests = (saved?.Definition.Actions ?? [])
            .Where(a => a.Type == "http_request")
            .Select(a => (Stored: a.Value, Config: HttpRequestConfig.Unprotect(a.Value, protector)))
            .Where(x => x.Config is not null).ToList();
        // Уже зашифрованное (импорт, повторное сохранение без админки) проверяем так же.
        var input = value?.StartsWith("enc:", StringComparison.Ordinal) == true
            ? HttpRequestConfig.Unprotect(value, protector)
            : HttpRequestConfig.Parse(value);
        if (input is null)
            throw Invalid("Fill in the HTTP request");
        if (input.Id == Guid.Empty)
            input = input with { Id = Guid.NewGuid() };
        var previous = savedRequests.FirstOrDefault(x => x.Config!.Id == input.Id);
        var config = input.MergeWith(previous.Config) with { Method = input.Method.ToUpperInvariant() };
        if (config.Problem() is { } problem)
            throw Invalid(problem);
        return previous.Config is not null && previous.Config.ToJson() == config.ToJson() ? previous.Stored! : config.Protect(protector);
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static RuleTrigger Trigger(RuleTrigger x) =>
        x with { Minutes = Minutes(x), FieldId = x.Type == RuleCatalog.FieldChanged ? x.FieldId : null, From = null, To = null };

    private async Task<TicketField> FieldAsync(Guid? fieldId, CancellationToken ct) =>
        fieldId is { } id
            ? await db.TicketFields.AsNoTracking().Include(f => f.Options).SingleOrDefaultAsync(f => f.Id == id, ct)
              ?? throw Invalid("The ticket field was deleted: choose another one")
            : throw Invalid("Choose the ticket field");

    /// <summary>
    /// Значение для доп. поля: вариант этого поля, «true» / «false» у флажка, текст. «none» — значения нет
    /// (в действии — стереть).
    /// </summary>
    private static string FieldValue(TicketField field, string? value, bool forCondition)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value))
            throw Invalid("Fill in the value of every condition and action");
        if (value == "none")
            return value;
        var ok = field.Type switch
        {
            TicketFieldType.Checkbox => value is "true" or "false",
            TicketFieldType.Text => value.Length <= TicketFieldValue.TextMaxLength,
            // Удалённый вариант в условии допустим (он остаётся у старых тикетов), в действии — нет.
            _ => Guid.TryParse(value, out var optionId) && field.Options.Any(o => o.Id == optionId && (forCondition || !o.IsDeleted)),
        };
        if (!ok)
            throw Invalid($"Value “{value}” is not valid for the field “{field.Name}”");
        return value;
    }

    private static bool IsValidRegex(string pattern)
    {
        try
        {
            _ = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.None,
                TimeSpan.FromMilliseconds(100));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static int? Minutes(RuleTrigger trigger) =>
        RuleCatalog.Triggers.First(t => t.Type == trigger.Type).HasMinutes ? trigger.Minutes : null;

    private async Task ValidateValueAsync(RuleValueKind kind, string? value, CancellationToken ct)
    {
        value = value?.Trim();
        if (kind == RuleValueKind.None)
            return;
        if (string.IsNullOrEmpty(value))
            throw Invalid("Fill in the value of every condition and action");

        var ok = kind switch
        {
            RuleValueKind.Text => value.Length <= Conversations.Message.TextMaxLength,
            RuleValueKind.ChannelType => Enum.TryParse<Channel>(value, out var ch) && Enum.IsDefined(ch),
            RuleValueKind.Status => Enum.TryParse<TicketStatus>(value, out var st) && Enum.IsDefined(st),
            RuleValueKind.Boolean => value is "true" or "false",
            RuleValueKind.Priority => Enum.TryParse<TicketPriority>(value, out var pr) && Enum.IsDefined(pr) && !int.TryParse(value, out _),
            RuleValueKind.Site => Guid.TryParse(value, out var siteId) && await db.Sites.AnyAsync(s => s.Id == siteId, ct),
            // «none» — тикет никому не назначен.
            RuleValueKind.User => value == "none"
                                  || (Guid.TryParse(value, out var userId) && await db.Users.AnyAsync(u => u.Id == userId, ct)),
            RuleValueKind.Channel => await ChannelExistsAsync(value, ct),
            // «none» — тикет не в группе.
            RuleValueKind.Group => value == "none"
                                   || (Guid.TryParse(value, out var groupId) && await db.AgentGroups.AnyAsync(g => g.Id == groupId, ct)),
            RuleValueKind.Agents => await AgentPoolExistsAsync(value, ct),
            RuleValueKind.Tag => Guid.TryParse(value, out var tagId) && await db.Tags.AnyAsync(t => t.Id == tagId, ct),
            RuleValueKind.MessageAuthor => RuleCatalog.MessageAuthors.Contains(value),
            RuleValueKind.SlaPolicy => Guid.TryParse(value, out var slaId) && await db.SlaPolicies.AnyAsync(p => p.Id == slaId, ct),
            RuleValueKind.Company => value == "none"
                                     || (Guid.TryParse(value, out var companyId) && await db.ClientCompanies.AnyAsync(c => c.Id == companyId, ct)),
            _ => false,
        };
        if (!ok)
            throw Invalid($"Value “{value}” is not valid here");
    }

    /// <summary>Распределение: все группы и сотрудники из списка существуют.</summary>
    private async Task<bool> AgentPoolExistsAsync(string value, CancellationToken ct)
    {
        if (AgentPool.Parse(value) is not { } pool)
            return false;
        var groups = pool.Groups.ToList();
        var users = pool.Users.ToList();
        return await db.AgentGroups.CountAsync(g => groups.Contains(g.Id), ct) == groups.Count
               && await db.Users.CountAsync(u => users.Contains(u.Id), ct) == users.Count;
    }

    /// <summary>Канал задаётся как widget:&lt;id&gt;, telegram:&lt;id&gt; или whatsapp:&lt;id&gt;.</summary>
    private async Task<bool> ChannelExistsAsync(string value, CancellationToken ct)
    {
        var parts = value.Split(':', 2);
        if (parts.Length != 2 || !Guid.TryParse(parts[1], out var id))
            return false;
        return parts[0] switch
        {
            "widget" => await db.Widgets.AnyAsync(w => w.Id == id, ct),
            "telegram" => await db.TelegramBots.AnyAsync(b => b.Id == id, ct),
            "whatsapp" => await db.WhatsAppChannels.AnyAsync(c => c.Id == id, ct),
            // Почтовый канал: письма Relayo пока не принимает — условие начнёт выполняться, когда появятся тикеты из почты
            // (их ключ канала — «email:<id>», RuleContextLoader).
            "email" => await db.EmailChannels.AnyAsync(c => c.Id == id, ct),
            _ => false,
        };
    }

    private static List<string> Describe(Rule rule, string name, string? description, RuleInput input, RuleDefinition definition)
    {
        var changes = new List<string>();
        if (rule.Name != name)
            changes.Add($"Name: “{rule.Name}” → “{name}”");
        if (rule.Description != description)
            changes.Add("Description changed");
        if (rule.IsEnabled != input.IsEnabled)
            changes.Add(input.IsEnabled ? "Enabled" : "Disabled");
        if (rule.IsManual != input.IsManual)
            changes.Add(input.IsManual ? "Manual run on" : "Manual run off");
        if (rule.StopProcessing != input.StopProcessing)
            changes.Add(input.StopProcessing ? "Stops other rules" : "Does not stop other rules");
        if (rule.IgnoreRuleChanges != input.IgnoreRuleChanges)
            changes.Add(input.IgnoreRuleChanges ? "Does not run on changes made by other rules" : "Runs on changes made by other rules");
        if (rule.UseWordForms != input.UseWordForms || rule.IgnoreHtml != input.IgnoreHtml)
            changes.Add("Text matching options changed");
        if (!rule.Definition.WhenAll.SequenceEqual(definition.WhenAll) || !rule.Definition.WhenAny.SequenceEqual(definition.WhenAny))
            changes.Add("“When” changed");
        if (!rule.Definition.WhatAll.SequenceEqual(definition.WhatAll) || !rule.Definition.WhatAny.SequenceEqual(definition.WhatAny))
            changes.Add("“What” changed");
        if (!rule.Definition.Actions.SequenceEqual(definition.Actions))
            changes.Add("“Do” changed");
        return changes;
    }

    private async Task<string> UserNameAsync(Guid userId, CancellationToken ct) =>
        await db.Users.Where(u => u.Id == userId).Select(u => u.FullName).SingleOrDefaultAsync(ct) ?? "—";

    private async Task<Rule> FindAsync(Guid id, CancellationToken ct) =>
        await db.Rules.SingleOrDefaultAsync(r => r.Id == id, ct)
        ?? throw new DomainException(ErrorCodes.RuleNotFound, "Rule not found");

    private static DomainException Invalid(string message) => new(ErrorCodes.InvalidInput, message);

    /// <summary>В админку HTTP-запрос уходит расшифрованным, но без секретов: адрес — только сервер, у заголовков — имена.</summary>
    private RuleView ToView(Rule r, IReadOnlyList<RuleRevisionView> revisions) => new(
        r.Id, r.Name, r.Description, r.IsEnabled, r.IsManual, r.UseWordForms, r.IgnoreHtml, r.StopProcessing,
        r.Definition with
        {
            Actions = r.Definition.Actions.Select(a => a.Type == "http_request"
                ? a with { Value = HttpRequestConfig.Unprotect(a.Value, protector)?.Masked().ToJson() }
                : a).ToList(),
        },
        r.CreatedAt, r.UpdatedAt, revisions, r.IgnoreRuleChanges);
}
