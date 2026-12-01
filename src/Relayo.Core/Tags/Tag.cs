namespace Relayo.Core.Tags;

/// <summary>
/// Тег тикета (docs/usedesk-migration.md, 2.15): метка, которую ставят сотрудники и правила. Имя уникально без учёта
/// регистра (как в Usedesk). Правила ссылаются на тег по id: переименование их не ломает.
/// </summary>
public sealed class Tag
{
    public const int NameMaxLength = 255;

    private Tag()
    {
    }

    public Tag(string name, DateTimeOffset now)
    {
        Rename(name);
        CreatedAt = now;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public string Name { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public void Rename(string name) => Name = Normalize(name);

    /// <summary>Имя без лишних пробелов; пустое или длиннее <see cref="NameMaxLength"/> — ошибка.</summary>
    public static string Normalize(string? name)
    {
        name = string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (name.Length is 0 or > NameMaxLength)
            throw new DomainException(ErrorCodes.InvalidInput, $"Tag name must be 1-{NameMaxLength} characters");
        return name;
    }
}

/// <summary>Тег у тикета: одна строка на пару (тикет, тег).</summary>
public sealed class TicketTag
{
    private TicketTag()
    {
    }

    public TicketTag(Guid ticketId, Guid tagId, DateTimeOffset now)
    {
        TicketId = ticketId;
        TagId = tagId;
        CreatedAt = now;
    }

    public Guid TicketId { get; private set; }

    public Guid TagId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }
}
