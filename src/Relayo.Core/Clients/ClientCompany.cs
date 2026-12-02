using System.Text.RegularExpressions;

namespace Relayo.Core.Clients;

/// <summary>
/// Компания клиента («Клиенты → Компании» в Usedesk, client_companies): название, домены почты, телефон, адрес,
/// заметка, VIP, аватар. Клиент состоит в одной компании (<see cref="Client.CompanyId"/>).
/// </summary>
public sealed partial class ClientCompany
{
    public const int NameMaxLength = 255;
    public const int FieldMaxLength = 255;
    public const int NoteMaxLength = 4000;
    public const int MaxDomains = 50;

    private ClientCompany()
    {
    }

    public ClientCompany(string name, DateTimeOffset now)
    {
        Rename(name);
        CreatedAt = now;
        UpdatedAt = now;
    }

    public Guid Id { get; private set; } = Guid.CreateVersion7();

    public string Name { get; private set; } = string.Empty;

    /// <summary>Домены почты («example.com»): письма с них — от клиентов компании (когда появится почта).</summary>
    public List<string> Domains { get; private set; } = [];

    public string? Phone { get; private set; }

    public string? Country { get; private set; }

    public string? City { get; private set; }

    public string? Address { get; private set; }

    /// <summary>Заметка для сотрудников.</summary>
    public string? Note { get; private set; }

    public bool IsVip { get; private set; }

    /// <summary>Ключ картинки в закрытом бакете вложений S3 (как у клиента).</summary>
    public string? AvatarKey { get; private set; }

    /// <summary>id компании в Usedesk (client_companies.id): на неё ссылаются клиенты и правила (update_company).</summary>
    public int? UsedeskId { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public void Rename(string name)
    {
        name = name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > NameMaxLength)
            throw new DomainException(ErrorCodes.InvalidInput, $"Company name must be 1-{NameMaxLength} characters");
        Name = name;
    }

    public void Update(string name, IEnumerable<string>? domains, string? phone, string? country, string? city, string? address,
        string? note, bool isVip, DateTimeOffset now)
    {
        Rename(name);
        Domains = NormalizeDomains(domains ?? []);
        Phone = Optional(phone, FieldMaxLength, "Phone");
        Country = Optional(country, FieldMaxLength, "Country");
        City = Optional(city, FieldMaxLength, "City");
        Address = Optional(address, FieldMaxLength, "Address");
        Note = Optional(note, NoteMaxLength, "Note");
        IsVip = isVip;
        UpdatedAt = now;
    }

    public void SetAvatar(string? key) => AvatarKey = key;

    public void LinkUsedesk(int usedeskId) => UsedeskId = usedeskId;

    /// <summary>«@Example.com», « example.com » → «example.com»; повторы убираются, неверные — ошибка.</summary>
    public static List<string> NormalizeDomains(IEnumerable<string> domains)
    {
        var result = new List<string>();
        foreach (var raw in domains)
        {
            var domain = raw.Trim().TrimStart('@').TrimEnd('.').ToLowerInvariant();
            if (domain.Length == 0)
                continue;
            if (domain.Length > FieldMaxLength || !DomainPattern().IsMatch(domain))
                throw new DomainException(ErrorCodes.InvalidInput, $"“{raw.Trim()}” is not a domain like example.com");
            if (!result.Contains(domain))
                result.Add(domain);
        }
        if (result.Count > MaxDomains)
            throw new DomainException(ErrorCodes.InvalidInput, $"Up to {MaxDomains} domains");
        return result;
    }

    private static string? Optional(string? value, int max, string field)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value))
            return null;
        if (value.Length > max)
            throw new DomainException(ErrorCodes.InvalidInput, $"{field} must be up to {max} characters");
        return value;
    }

    [GeneratedRegex(@"^(?=.{1,253}$)([a-z0-9\p{L}]([a-z0-9\p{L}-]{0,61}[a-z0-9\p{L}])?\.)+[a-z\p{L}]{2,63}$")]
    private static partial Regex DomainPattern();
}
