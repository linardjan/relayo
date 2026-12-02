using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Relayo.Core.Clients;

namespace Relayo.Internal.Usedesk;

/// <summary>Компания клиента в виде компании Relayo. <paramref name="Notes"/> — что перенесётся не полностью.</summary>
public sealed record CompanyMapping(CompanyInput Input, IReadOnlyList<string> Notes);

/// <summary>
/// Сопоставление компаний клиентов Usedesk (client_companies) с компаниями Relayo — docs/usedesk-migration.md, 2.9.2.
/// Без обращений к базам: проверяется модульными тестами.
/// </summary>
public static partial class UsedeskCompanyMapping
{
    public static CompanyMapping Company(UsedeskCompany c)
    {
        var notes = new List<string>();
        var name = UsedeskMapping.Clip(c.Name, ClientCompany.NameMaxLength) is { Length: > 0 } n ? n : $"Usedesk company {c.Id}";

        // Домены: неверные пропускаются (компания важнее одного кривого домена).
        var domains = new List<string>();
        foreach (var raw in Values(c.Domains))
        {
            try
            {
                domains.AddRange(ClientCompany.NormalizeDomains([raw]));
            }
            catch (Core.DomainException)
            {
                notes.Add($"Domain “{raw.Trim()}” is not a domain like example.com: not imported");
            }
        }
        domains = domains.Distinct().Take(ClientCompany.MaxDomains).ToList();

        // Адрес: PHP serialize() {country, city, address}, JSON с теми же ключами или просто текст.
        var parts = Map(c.Address);
        string? country = null, city = null, address;
        if (parts is not null)
        {
            country = parts.GetValueOrDefault("country");
            city = parts.GetValueOrDefault("city");
            address = parts.GetValueOrDefault("address");
        }
        else
            address = c.Address;

        if (!string.IsNullOrWhiteSpace(c.Avatar))
            notes.Add("The avatar is not imported: upload it on the company page");
        var input = new CompanyInput(name, domains, Field(c.Phone, "Phone", notes), Field(country, "Country", notes), Field(city, "City", notes),
            Field(address, "Address", notes), UsedeskMapping.Clip(c.Note, ClientCompany.NoteMaxLength), c.Vip);
        return new CompanyMapping(input, notes);
    }

    private static string? Field(string? value, string what, List<string> notes)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value))
            return null;
        if (value.Length <= ClientCompany.FieldMaxLength)
            return value;
        notes.Add($"{what} is longer than {ClientCompany.FieldMaxLength} characters: shortened");
        return value[..ClientCompany.FieldMaxLength];
    }

    /// <summary>Список: PHP-массив, JSON-массив или текст через запятую, точку с запятой, пробелы и переводы строк.</summary>
    internal static IReadOnlyList<string> Values(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
            return [];
        if (PhpUnserialize(text) is { } php)
            return php.Values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).ToList();
        if (text.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                return doc.RootElement.EnumerateArray().Select(e => e.ToString()).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            }
            catch (JsonException)
            {
            }
        }
        return Separators().Split(text).Where(v => v.Length > 0).ToList();
    }

    /// <summary>Ключи и значения: PHP serialize() или JSON-объект; null — это не они.</summary>
    internal static Dictionary<string, string?>? Map(string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (PhpUnserialize(text) is { } php)
            return php;
        if (text.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name,
                    p => p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ToString());
            }
            catch (JsonException)
            {
            }
        }
        return null;
    }

    /// <summary>
    /// Массив PHP serialize() из строк и чисел: a:3:{s:7:"country";s:6:"США";…}. Длины строк — в байтах UTF-8.
    /// Вложенные массивы и объекты не нужны и не поддерживаются (null).
    /// </summary>
    internal static Dictionary<string, string?>? PhpUnserialize(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var pos = 0;
        try
        {
            if (!Expect("a:"))
                return null;
            var count = ReadInt(':');
            if (!Expect("{"))
                return null;
            var result = new Dictionary<string, string?>();
            for (var i = 0; i < count; i++)
            {
                var key = ReadScalar() ?? string.Empty;
                result[key] = ReadScalar();
            }
            return Expect("}") && pos == bytes.Length ? result : null;
        }
        catch (FormatException)
        {
            return null;
        }

        bool Expect(string token)
        {
            var t = Encoding.ASCII.GetBytes(token);
            if (pos + t.Length > bytes.Length || !bytes.AsSpan(pos, t.Length).SequenceEqual(t))
                return false;
            pos += t.Length;
            return true;
        }

        int ReadInt(char end)
        {
            var start = pos;
            while (pos < bytes.Length && bytes[pos] != (byte)end)
                pos++;
            if (pos >= bytes.Length)
                throw new FormatException();
            var value = int.Parse(Encoding.ASCII.GetString(bytes, start, pos - start), CultureInfo.InvariantCulture);
            pos++;
            return value;
        }

        string? ReadScalar()
        {
            if (Expect("N;"))
                return null;
            if (Expect("s:"))
            {
                var length = ReadInt(':');
                if (!Expect("\"") || pos + length > bytes.Length)
                    throw new FormatException();
                var value = Encoding.UTF8.GetString(bytes, pos, length);
                pos += length;
                if (!Expect("\";"))
                    throw new FormatException();
                return value;
            }
            if (Expect("i:") || Expect("d:"))
                return ReadInt(';').ToString(CultureInfo.InvariantCulture);
            if (Expect("b:"))
                return ReadInt(';') != 0 ? "true" : "false";
            throw new FormatException();
        }
    }

    [GeneratedRegex(@"[\s,;]+")]
    private static partial Regex Separators();
}
