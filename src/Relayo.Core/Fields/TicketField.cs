using Relayo.Core.Automation;

namespace Relayo.Core.Fields;

/// <summary>Тип доп. поля. Связанный список Usedesk — список с родительским полем (<see cref="TicketField.ParentFieldId"/>).</summary>
public enum TicketFieldType
{
    Text,
    List,
    Checkbox,
}

/// <summary>
/// Когда поле показывается в карточке тикета: «все условия» и «одно из условий», как блок «What» у правил.
/// Пусто — всегда.
/// </summary>
public sealed record TicketFieldConditions(IReadOnlyList<RuleCondition> All, IReadOnlyList<RuleCondition> Any)
{
    public static readonly TicketFieldConditions None = new([], []);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => All.Count == 0 && Any.Count == 0;
}

/// <summary>
/// Доп. поле тикета (docs/usedesk-migration.md, 2.13): тематика, тип запроса, ГЕО… Заполняют сотрудники в карточке
/// тикета и правила. Значение у тикета — <see cref="TicketFieldValue"/>.
/// </summary>
public sealed class TicketField
{
    public const int NameMaxLength = 255;

    private TicketField()
    {
    }

    public TicketField(string name, TicketFieldType type, int position, DateTimeOffset now)
    {
        if (!Enum.IsDefined(type))
            throw new DomainException(ErrorCodes.InvalidInput, "Unknown field type");
        Rename(name);
        Type = type;
        Position = position;
        CreatedAt = now;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public string Name { get; private set; } = string.Empty;

    /// <summary>Тип не меняется: значения у тикетов хранятся по типу.</summary>
    public TicketFieldType Type { get; private set; }

    /// <summary>Порядок в карточке тикета.</summary>
    public int Position { get; private set; }

    /// <summary>Выключенное поле не показывается и не заполняется; значения у тикетов остаются.</summary>
    public bool IsActive { get; private set; } = true;

    /// <summary>Скрыто от сотрудников: его заполняют только правила.</summary>
    public bool IsHidden { get; private set; }

    /// <summary>Обязательное. Пока только помечается в карточке, закрыть тикет без значения можно.</summary>
    public bool IsRequired { get; private set; }

    /// <summary>
    /// «Нельзя редактировать» в Usedesk (ticket_fields.api): сотрудники видят значение, но не меняют его —
    /// его ставят правила и интеграции.
    /// </summary>
    public bool IsReadOnly { get; private set; }

    /// <summary>Группы агентов, которым доступно поле; пусто — всем. Администраторы видят все поля.</summary>
    public List<Guid> AgentGroupIds { get; private set; } = [];

    /// <summary>
    /// Родительское поле (связанный список Usedesk): поле показывается, когда у родителя есть значение.
    /// Варианты от варианта родителя не зависят — в Usedesk такой связи нет.
    /// </summary>
    public Guid? ParentFieldId { get; private set; }

    public TicketFieldConditions Conditions { get; private set; } = TicketFieldConditions.None;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>id поля в Usedesk (ticket_fields.id): по нему правила (ticket_field__N) и повторный импорт находят поле.</summary>
    public int? UsedeskId { get; private set; }

    public List<TicketFieldOption> Options { get; private set; } = [];

    public void LinkUsedesk(int usedeskId) => UsedeskId = usedeskId;

    public void Rename(string name)
    {
        name = name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > NameMaxLength)
            throw new DomainException(ErrorCodes.InvalidInput, $"Field name must be 1-{NameMaxLength} characters");
        Name = name;
    }

    public void Configure(bool isActive, bool isHidden, bool isRequired, bool isReadOnly = false)
    {
        IsActive = isActive;
        IsHidden = isHidden;
        IsRequired = isRequired;
        IsReadOnly = isReadOnly;
    }

    public void SetAgentGroups(IEnumerable<Guid> groupIds) => AgentGroupIds = groupIds.Distinct().ToList();

    /// <summary>Доступно ли поле сотруднику с этими группами.</summary>
    public bool AvailableTo(IReadOnlyCollection<Guid> userGroupIds, bool isAdmin) =>
        isAdmin || AgentGroupIds.Count == 0 || AgentGroupIds.Any(userGroupIds.Contains);

    public void SetParent(Guid? parentFieldId)
    {
        if (parentFieldId == Id)
            throw new DomainException(ErrorCodes.InvalidInput, "A field cannot be its own parent");
        ParentFieldId = parentFieldId;
    }

    public void SetConditions(TicketFieldConditions conditions) => Conditions = conditions;

    public void MoveTo(int position) => Position = position;

    /// <summary>Вариант для выбора: не удалённый и не скрытый.</summary>
    public TicketFieldOption? SelectableOption(Guid optionId) =>
        Options.FirstOrDefault(o => o.Id == optionId && !o.IsDeleted && !o.IsHidden);
}

/// <summary>Вариант списка. Удалённый, но выбранный у тикетов, остаётся помеченным: иначе у них пропадёт значение.</summary>
public sealed class TicketFieldOption
{
    public const int NameMaxLength = 255;

    private TicketFieldOption()
    {
    }

    public TicketFieldOption(Guid fieldId, string name, int position)
    {
        FieldId = fieldId;
        Rename(name);
        Position = position;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid FieldId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public int Position { get; private set; }

    /// <summary>Не предлагается для выбора, но остаётся у тикетов, где уже выбран.</summary>
    public bool IsHidden { get; private set; }

    public bool IsDeleted { get; private set; }

    /// <summary>id варианта в Usedesk (ticket_field_options.id): так он записан в значениях тикетов и в правилах.</summary>
    public int? UsedeskId { get; private set; }

    public void LinkUsedesk(int usedeskId) => UsedeskId = usedeskId;

    public void Rename(string name)
    {
        name = name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > NameMaxLength)
            throw new DomainException(ErrorCodes.InvalidInput, $"Option name must be 1-{NameMaxLength} characters");
        Name = name;
    }

    public void Update(string name, int position, bool isHidden)
    {
        Rename(name);
        Position = position;
        IsHidden = isHidden;
        IsDeleted = false;
    }

    public void MarkDeleted()
    {
        IsDeleted = true;
        IsHidden = true;
    }
}

/// <summary>
/// Значение доп. поля у тикета: вариант списка, текст или отмеченный флажок. Одно на пару (тикет, поле);
/// пустого значения нет — строка удаляется.
/// </summary>
public sealed class TicketFieldValue
{
    public const int TextMaxLength = 255;

    /// <summary>Как значение записывается в правилах и API: id варианта, текст или «true» у флажка.</summary>
    public const string Checked = "true";

    private TicketFieldValue()
    {
    }

    public TicketFieldValue(Guid ticketId, Guid fieldId, Guid? optionId, string? text)
    {
        TicketId = ticketId;
        FieldId = fieldId;
        Set(optionId, text);
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public Guid TicketId { get; private set; }

    public Guid FieldId { get; private set; }

    public Guid? OptionId { get; private set; }

    public string? Text { get; private set; }

    public string AsString => OptionId?.ToString() ?? Text ?? string.Empty;

    public void Set(Guid? optionId, string? text)
    {
        OptionId = optionId;
        Text = text;
    }
}
