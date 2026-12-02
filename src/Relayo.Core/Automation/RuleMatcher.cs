using System.Net;
using System.Text.RegularExpressions;
using Relayo.Core.Conversations;

namespace Relayo.Core.Automation;

/// <summary>
/// Всё, что известно о тикете в момент события: по этим данным проверяются условия правила.
/// <paramref name="Fields"/> — значения доп. полей тикета (id поля → значение, как в <see cref="Relayo.Core.Fields.TicketFieldValue.AsString"/>);
/// <paramref name="Tags"/> — id тегов тикета, <paramref name="TagNames"/> — их имена;
/// <paramref name="LastMessageFrom"/> — автор последнего сообщения, видного клиенту (<see cref="RuleCatalog.MessageAuthors"/>).
/// </summary>
public sealed record RuleContext(
    Channel? ChannelType,
    string? ChannelKey,
    Guid SiteId,
    TicketStatus Status,
    Guid? AssigneeId,
    bool ClientVerified,
    string? MessageText,
    string? ClientLocale,
    Guid? GroupId = null,
    IReadOnlyDictionary<Guid, string>? Fields = null,
    TicketPriority Priority = TicketPriority.Medium,
    bool HasReminder = false,
    IReadOnlySet<Guid>? Tags = null,
    IReadOnlyList<string>? TagNames = null,
    string? LastMessageFrom = null,
    Guid? SlaPolicyId = null,
    IReadOnlyList<OnlineAgent>? OnlineAgents = null);

/// <summary>Сотрудник в сети (статус Online, не заблокирован) и его группы: для условий «в сети».</summary>
public sealed record OnlineAgent(Guid Id, IReadOnlyCollection<Guid> Groups);

/// <summary>Проверка условий правила. Без БД и побочных эффектов, поэтому легко тестируется.</summary>
public static partial class RuleMatcher
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// «Все условия» должны выполниться все; из «Одного из условий» — хотя бы одно, если группа не пустая.
    /// </summary>
    public static bool Matches(Rule rule, RuleContext context) =>
        Matches(rule.Definition.WhatAll, rule.Definition.WhatAny, context, rule.UseWordForms, rule.IgnoreHtml);

    /// <summary>Те же условия вне правила: например, когда показывать доп. поле в карточке тикета.</summary>
    public static bool Matches(IReadOnlyList<RuleCondition> all, IReadOnlyList<RuleCondition> any, RuleContext context,
        bool useWordForms = false, bool ignoreHtml = true) =>
        all.All(c => Matches(c, context, useWordForms, ignoreHtml))
        && (any.Count == 0 || any.Any(c => Matches(c, context, useWordForms, ignoreHtml)));

    public static bool Matches(RuleCondition condition, RuleContext ctx, Rule rule) =>
        Matches(condition, ctx, rule.UseWordForms, rule.IgnoreHtml);

    public static bool Matches(RuleCondition condition, RuleContext ctx, bool useWordForms, bool ignoreHtml)
    {
        var value = condition.Value ?? string.Empty;
        bool Equal(string? actual) => string.Equals(actual, value, StringComparison.OrdinalIgnoreCase);
        bool Compare(bool equals) => condition.Operator == "neq" ? !equals : equals;

        return condition.Field switch
        {
            "channel_type" => Compare(Equal(ctx.ChannelType?.ToString())),
            "channel" => Compare(Equal(ctx.ChannelKey)),
            "site" => Compare(Equal(ctx.SiteId.ToString())),
            "status" => Compare(Equal(ctx.Status.ToString())),
            "assignee" => Compare(value == "none" ? ctx.AssigneeId is null : Equal(ctx.AssigneeId?.ToString())),
            "group" => Compare(value == "none" ? ctx.GroupId is null : Equal(ctx.GroupId?.ToString())),
            "client_verified" => ctx.ClientVerified == (value == "true"),
            "priority" => Compare(Equal(ctx.Priority.ToString())),
            "has_reminder" => ctx.HasReminder == (value == "true"),
            "tag" => Compare(Guid.TryParse(value, out var tagId) && ctx.Tags?.Contains(tagId) == true),
            // «Содержит» — хоть один тег, «не содержит» — ни один; словоформы не учитываются: имя тега — не фраза.
            "tag_name" => (condition.Operator == "not_contains")
                          != (ctx.TagNames ?? []).Any(name => Contains(name, value, useWordForms: false)),
            "last_message_from" => Compare(Equal(ctx.LastMessageFrom)),
            "sla_policy" => Compare(Equal(ctx.SlaPolicyId?.ToString())),
            // «Исполнитель в сети»: да / нет (без исполнителя — «нет»).
            "assignee_online" => (value == "true") == (ctx.AssigneeId is { } assigneeId && (ctx.OnlineAgents ?? []).Any(a => a.Id == assigneeId)),
            // «Кто-то из групп и сотрудников в сети» (eq) / «никого из них» (neq).
            "agents_online" => Compare(AgentPool.Parse(value) is { } pool && (ctx.OnlineAgents ?? []).Any(a => pool.Contains(a.Id, a.Groups))),
            "client_locale" => Compare(ctx.ClientLocale is not null
                                       && (Equal(ctx.ClientLocale) || ctx.ClientLocale.StartsWith(value + "-", StringComparison.OrdinalIgnoreCase))),
            "message_text" => MatchesText(condition.Operator, value, ctx.MessageText, useWordForms, ignoreHtml),
            "ticket_field" => FieldMatches(condition, ctx, useWordForms),
            _ => false,
        };
    }

    /// <summary>
    /// Доп. поле: «none» — значения нет; «false» — флажок не отмечен (у неотмеченного значения нет);
    /// иначе — id варианта или текст. У текста ещё «содержит» и «не содержит».
    /// </summary>
    private static bool FieldMatches(RuleCondition condition, RuleContext ctx, bool useWordForms)
    {
        var value = condition.Value ?? string.Empty;
        var actual = condition.FieldId is { } id && ctx.Fields?.TryGetValue(id, out var v) == true ? v : null;
        switch (condition.Operator)
        {
            case "contains":
                return actual is not null && Contains(actual, value, useWordForms);
            case "not_contains":
                return actual is null || !Contains(actual, value, useWordForms);
        }
        var equals = FieldValueIs(actual, value);
        return condition.Operator == "neq" ? !equals : equals;
    }

    /// <summary>
    /// Значение доп. поля (null — пусто) равно значению из правила: «none» — пусто, «false» — флажок не отмечен,
    /// иначе id варианта или текст (без учёта регистра и лишних пробелов).
    /// </summary>
    public static bool FieldValueIs(string? actual, string value) => value switch
    {
        "none" => actual is null,
        "false" => actual is null or "false",
        _ => actual is not null && string.Equals(Normalize(actual), Normalize(value), StringComparison.Ordinal),
    };

    public static bool MatchesText(string op, string pattern, string? text, bool useWordForms, bool ignoreHtml)
    {
        text ??= string.Empty;
        if (ignoreHtml)
            text = WebUtility.HtmlDecode(HtmlTag().Replace(text, " "));

        switch (op)
        {
            case "regex":
                try
                {
                    return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
                }
                catch (RegexMatchTimeoutException)
                {
                    return false;
                }
            case "eq":
                if (!useWordForms)
                    return string.Equals(Normalize(text), Normalize(pattern), StringComparison.Ordinal);
                var textWords = Words(text).ToList();
                var patternWords = Words(pattern).ToList();
                return textWords.Count == patternWords.Count && textWords.Zip(patternWords).All(p => SameWord(p.First, p.Second));
            case "neq":
                return !MatchesText("eq", pattern, text, useWordForms, ignoreHtml: false);
            case "contains":
                return Contains(text, pattern, useWordForms);
            case "not_contains":
                return !Contains(text, pattern, useWordForms);
            default:
                return false;
        }
    }

    private static bool Contains(string text, string pattern, bool useWordForms)
    {
        if (!useWordForms)
            return Normalize(text).Contains(Normalize(pattern), StringComparison.Ordinal);
        // Со словоформами: все слова условия встречаются в тексте в любой форме.
        var words = Words(text).ToList();
        var wanted = Words(pattern).ToList();
        return wanted.Count > 0 && wanted.All(w => words.Any(t => SameWord(t, w)));
    }

    /// <summary>Переменные текстов правил (автоответ, заметка, тема, HTTP-запрос); ещё — {field:&lt;id поля&gt;}.</summary>
    public static readonly IReadOnlyList<string> Variables =
    [
        "client.name", "client.id", "operator.alias", "operator.name", "operator.email", "operator.position",
        "ticket.number", "ticket.url", "ticket.subject",
    ];

    /// <summary>Подставляет переменные в текст автоответа: {client.name}, {operator.alias}, {ticket.number}.</summary>
    public static string Render(string template, string? clientName, string? operatorAlias, long ticketNumber) =>
        Render(template, new Dictionary<string, string>
        {
            ["client.name"] = clientName ?? string.Empty,
            ["operator.alias"] = operatorAlias ?? string.Empty,
            ["ticket.number"] = ticketNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });

    /// <summary>
    /// Подставляет переменные {имя}: ключи — без скобок, без учёта регистра. <paramref name="encode"/> — для адреса
    /// запроса (значения кодируются). Неизвестные переменные остаются как есть.
    /// </summary>
    public static string Render(string template, IReadOnlyDictionary<string, string> variables, Func<string, string>? encode = null)
    {
        var lookup = variables as Dictionary<string, string> is { Comparer: var c } d && c == StringComparer.OrdinalIgnoreCase
            ? d
            : new Dictionary<string, string>(variables, StringComparer.OrdinalIgnoreCase);
        return Variable().Replace(template, m =>
            lookup.TryGetValue(m.Groups[1].Value, out var value) ? (encode is null ? value : encode(value)) : m.Value).Trim();
    }

    private static string Normalize(string value) =>
        Whitespace().Replace(value.ToLowerInvariant().Replace('ё', 'е'), " ").Trim();

    /// <summary>
    /// Упрощённые основы слов: отбрасываются частые окончания русского и английского.
    /// «оплата», «оплаты», «оплатой» → «оплат». Это не полноценная морфология, но для условий правил хватает.
    /// </summary>
    internal static IEnumerable<string> Words(string text) => Word().Matches(Normalize(text)).Select(m => m.Value);

    /// <summary>
    /// Одно слово в разных формах. Основы равны, либо каждое слово начинается с основы другого:
    /// «депозит» (основа «депоз») и «депозиты» (основа «депозит») — одно слово; «карта» и «картошка» — нет.
    /// </summary>
    internal static bool SameWord(string a, string b)
    {
        var (sa, sb) = (Stem(a), Stem(b));
        return sa == sb || (a.StartsWith(sb, StringComparison.Ordinal) && b.StartsWith(sa, StringComparison.Ordinal));
    }

    private static readonly string[] RussianEndings =
    [
        "иями", "ями", "ами", "ией", "иям", "ием", "иях", "ого", "его", "ому", "ему", "ыми", "ими", "ться", "тся",
        "ешь", "ая", "яя", "ое", "ее", "ые", "ие", "ый", "ий", "ой", "ей", "ам", "ям", "ах", "ях", "ом", "ем", "ов",
        "ев", "ия", "ью", "ья", "ье", "ет", "ют", "ут", "ит", "ат", "ят", "ть", "ла", "ло", "ли",
        "и", "ы", "а", "я", "о", "е", "у", "ю", "ь", "й", "л",
    ];

    private static readonly string[] EnglishEndings = ["ings", "ing", "ies", "ied", "ed", "es", "s"];

    private static string Stem(string word)
    {
        var endings = word.Any(c => c is >= 'а' and <= 'я') ? RussianEndings : EnglishEndings;
        foreach (var ending in endings)
        {
            // Основа не короче трёх букв: иначе «дом» и «да» стали бы одним словом.
            if (word.Length - ending.Length >= 3 && word.EndsWith(ending, StringComparison.Ordinal))
                return word[..^ending.Length];
        }
        return word;
    }

    [GeneratedRegex(@"\{([a-zA-Z]+[.:][\w.:-]+)\}")]
    private static partial Regex Variable();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();
}
