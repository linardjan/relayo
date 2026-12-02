using Relayo.Core.Automation;
using Relayo.Core.Fields;

namespace Relayo.Internal.Usedesk;

/// <summary>
/// Доп. поле Usedesk в виде поля Relayo. <paramref name="Type"/> null — перенести нельзя, причина в <paramref name="Problem"/>.
/// </summary>
public sealed record FieldMapping(string Name, TicketFieldType? Type, string? Problem, IReadOnlyList<ImportedFieldOption> Options,
    IReadOnlyList<string> Notes);

/// <summary>
/// Сопоставление доп. полей Usedesk (ticket_fields, ticket_field_options, ticket_field_conditions) с полями Relayo —
/// docs/usedesk-migration.md, 2.13. Без обращений к базам.
/// </summary>
public static class UsedeskFieldMapping
{
    /// <summary>
    /// Теги, которые в Usedesk ставят поля с add_tag (TicketFieldValue::checkTags): «Поле:значение».
    /// Список — «Поле:вариант» и на всякий случай имя варианта → id варианта; флажок — «Поле:выбрано» → отмечен;
    /// текст — ключ «Поле:» с <see cref="UsedeskFieldTag.Text"/>: значение — то, что после двоеточия.
    /// null у поля или значения — поле ещё не перенесено. Одно имя у разных полей — берётся первое.
    /// </summary>
    public static IReadOnlyDictionary<string, UsedeskFieldTag> FieldTags(IEnumerable<UsedeskField> fields,
        IReadOnlyDictionary<int, UsedeskFieldLink> links)
    {
        var result = new Dictionary<string, UsedeskFieldTag>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in fields.Where(f => f.AddTag))
        {
            var link = links.GetValueOrDefault(f.Id);
            var fieldName = string.Join(' ', f.Name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            switch (f.TypeId)
            {
                case 1:
                    result.TryAdd($"{fieldName}:", new UsedeskFieldTag(link?.Id, null, f.Name, Text: true));
                    continue;
                case 3:
                    // Подпись «выбрано» — перевод Usedesk (mb_strtolower(trans('text.selected'))): русский и английский.
                    foreach (var selected in new[] { "выбрано", "selected" })
                        result.TryAdd($"{fieldName}:{selected}", new UsedeskFieldTag(link?.Id, Core.Fields.TicketFieldValue.Checked, f.Name));
                    continue;
                case not (2 or 4):
                    continue;
            }
            foreach (var o in f.Options)
            {
                var name = string.Join(' ', (o.Value ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (name.Length == 0)
                    continue;
                // Guid.Empty — поле ещё не перенесено, но переносится вместе (предпросмотр, WithPending).
                var tag = new UsedeskFieldTag(link?.Id, link is not null && link.Options.TryGetValue(o.Id, out var id) ? id.ToString() : null, f.Name);
                // Usedesk пишет тег значения как «Поле:значение» (User_id:101294493); на всякий случай и просто значение.
                result.TryAdd($"{fieldName}:{name}", tag);
                result.TryAdd(name, tag);
            }
        }
        return result;
    }

    /// <summary>Теги из условий показа поля («показывать, если у тикета тег X»): создаются до сопоставления, как у правил.</summary>
    public static IReadOnlyList<string> TagNames(UsedeskField f, UsedeskRuleLookups lookups) =>
        f.Conditions.Where(c => c.Target.Trim() == "tag").Select(c => UsedeskRuleMapping.TagList(c.Value)).Where(n => n.Count == 1)
            .Select(n => n[0]).Where(n => UsedeskRuleMapping.FieldTag(n, lookups) is null && n.Length <= Core.Tags.Tag.NameMaxLength)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static FieldMapping Field(UsedeskField f)
    {
        var name = UsedeskMapping.Clip(f.Name, TicketField.NameMaxLength) is { Length: > 0 } n ? n : $"Usedesk field {f.Id}";
        // Удалённое поле — для истории (значения старых тикетов, правила): выключенным и скрытым, с пометкой в имени.
        if (f.Deleted)
            name = UsedeskMapping.DeletedName(name, TicketField.NameMaxLength);
        TicketFieldType? type = f.TypeId switch
        {
            1 => TicketFieldType.Text,
            2 or 4 => TicketFieldType.List,
            3 => TicketFieldType.Checkbox,
            _ => null,
        };
        if (type is null)
            return new FieldMapping(name, null, $"Unknown field type #{f.TypeId}", [], []);

        var notes = new List<string>();
        if (f.Deleted)
            notes.Add("Deleted in Usedesk: imported disabled and hidden for the history");
        else if (!f.Active)
            notes.Add("Disabled in Usedesk: imported disabled");
        if (f.Hidden)
            notes.Add("Hidden from agents: filled in only by rules");
        else if (f.Api)
            notes.Add("Read-only for agents: filled in by rules and integrations");
        if (f.Required)
            notes.Add("Required: marked in the ticket card, closing a ticket without it is not blocked yet");
        if (f.TypeId == 4)
            notes.Add("Connected list: shown when the parent field has a value; its options do not depend on the parent's option");
        if (f.AddTag)
            notes.Add("Values are not added as tags: rules on these tags are imported as conditions on the field");
        if (!string.IsNullOrWhiteSpace(f.Mask))
            notes.Add("Input mask is not imported");

        var options = type == TicketFieldType.List
            ? f.Options.Select(o => new ImportedFieldOption(o.Id,
                UsedeskMapping.Clip(o.Value, TicketFieldOption.NameMaxLength) is { Length: > 0 } v ? v : $"Option {o.Id}", o.Hidden,
                o.Deleted)).ToList()
            : [];
        if (type == TicketFieldType.List && options.Count == 0)
            notes.Add("The list has no options");
        if (options.Count(o => o.IsDeleted) is > 0 and var deletedOptions)
            notes.Add($"{deletedOptions} deleted option(s): imported as deleted, not offered for selection");
        return new FieldMapping(name, type, null, options, notes);
    }

    /// <summary>
    /// Условия показа: те же, что условия правил. Непереносимые (теги, вложения, ещё не перенесённое) пропускаются —
    /// поле тогда показывается чаще, а не пропадает; их список — в <c>Skipped</c>.
    /// </summary>
    public static (TicketFieldConditions Conditions, IReadOnlyList<string> Skipped) Conditions(UsedeskField f, UsedeskRuleLookups lookups)
    {
        var all = new List<RuleCondition>();
        var any = new List<RuleCondition>();
        var skipped = new List<string>();
        var notes = new List<string>();
        var anyAlwaysMet = false;
        foreach (var c in f.Conditions)
        {
            var usedesk = new UsedeskTriggerCondition(c.Boolean, c.Target, null, c.Condition, c.Value);
            var or = c.Boolean.Trim().Equals("or", StringComparison.OrdinalIgnoreCase);
            // «Канал ≠ N», где из N в Relayo тикетов нет (удалён, вид, которого нет, почта): выполнено всегда — не нужно.
            // «Канал = N» пропускается как неперенесённое: поле показывается чаще, это видно в пометках и логе.
            if (UsedeskRuleMapping.NoTicketsChannel(usedesk, lookups) is not null && c.Condition?.Trim() == "not_equals")
            {
                if (or)
                    anyAlwaysMet = true;
                continue;
            }
            var (condition, problem) = UsedeskRuleMapping.Condition(usedesk, lookups, notes);
            if (condition is not null)
                (or ? any : all).Add(condition);
            else if (problem is not null)
                skipped.Add("Display " + char.ToLowerInvariant(problem[0]) + problem[1..]);
            // Условие без значения выполнено всегда (как в правилах Usedesk).
            else if (or)
                anyAlwaysMet = true;
        }
        if (anyAlwaysMet)
            any.Clear();
        return (new TicketFieldConditions(all, any), skipped);
    }

    /// <summary>
    /// Поля, которых ещё нет в Relayo, — как будто уже перенесены: в предпросмотре условия на них не должны выглядеть
    /// неперенесёнными, ведь поля переносятся вместе.
    /// </summary>
    public static Dictionary<int, UsedeskFieldLink> WithPending(IReadOnlyDictionary<int, UsedeskFieldLink> imported,
        IReadOnlyList<UsedeskField> fields)
    {
        var result = imported.ToDictionary();
        foreach (var f in fields)
        {
            if (result.ContainsKey(f.Id) || Field(f).Type is not { } type)
                continue;
            result[f.Id] = new UsedeskFieldLink(Guid.Empty, type, f.Options.ToDictionary(o => o.Id, _ => Guid.Empty));
        }
        return result;
    }
}
