using System.Text.Json;
using System.Text.Json.Serialization;
using Relayo.Core.Security;

namespace Relayo.Core.Automation;

/// <summary>
/// HTTP-запрос из правила (п. 3.6 ТЗ, «GET/POST запрос» Usedesk). <see cref="Id"/> — чтобы при сохранении правила
/// сопоставить запрос с сохранённым и оставить замаскированные части как были. Тело — «поле → значение» и уходит JSON-ом;
/// заголовки — строки «Имя: значение». Во всех частях — переменные правил.
/// </summary>
public sealed record HttpRequestConfig(
    Guid Id,
    string Method,
    string Url,
    IReadOnlyList<string>? Headers = null,
    IReadOnlyDictionary<string, string>? Body = null)
{
    /// <summary>Адрес с текстом в запросе (sendMessage?text=… у Telegram: кириллица — 6 символов на букву) бывает длинным.</summary>
    public const int UrlMaxLength = 8000;
    public const int MaxHeaders = 20;
    public const int MaxBodyFields = 50;
    public const int ValueMaxLength = 4000;

    /// <summary>Замаскированная часть: при сохранении означает «оставить сохранённое».</summary>
    public const string Mask = "***";

    private const string EncryptedPrefix = "enc:";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static HttpRequestConfig? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<HttpRequestConfig>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>
    /// Как запрос хранится в правиле: целиком зашифрованным — в адресе и заголовках бывают токены (боты Telegram,
    /// вебхуки мессенджера), а определение правила видно в админке и уходит в журнал изменений.
    /// </summary>
    public string Protect(SecretProtector protector) => EncryptedPrefix + protector.Protect(ToJson());

    public static HttpRequestConfig? Unprotect(string? stored, SecretProtector protector) =>
        stored is not null && stored.StartsWith(EncryptedPrefix, StringComparison.Ordinal)
            ? Parse(protector.Unprotect(stored[EncryptedPrefix.Length..]))
            : null;

    /// <summary>Для админки: от адреса остаётся только сервер, у заголовков — имена.</summary>
    public HttpRequestConfig Masked() => this with
    {
        Url = MaskUrl(Url),
        Headers = Headers?.Select(h => HeaderName(h) is { } name ? $"{name}: {Mask}" : Mask).ToList(),
    };

    /// <summary>Пришедшее из админки: замаскированное заменяется сохранённым (адрес целиком, заголовок — по имени).</summary>
    public HttpRequestConfig MergeWith(HttpRequestConfig? saved)
    {
        if (saved is null)
            return this;
        var url = Url == MaskUrl(saved.Url) ? saved.Url : Url;
        var headers = Headers?.Select(h =>
        {
            if (HeaderName(h) is not { } name || HeaderValue(h) != Mask)
                return h;
            return saved.Headers?.FirstOrDefault(s => string.Equals(HeaderName(s), name, StringComparison.OrdinalIgnoreCase)) ?? h;
        }).ToList();
        return this with { Url = url, Headers = headers };
    }

    /// <summary>Что не так с запросом; null — всё в порядке.</summary>
    public string? Problem()
    {
        if (Method is not ("GET" or "POST"))
            return "Method must be GET or POST";
        if (Url.Contains(Mask, StringComparison.Ordinal))
            return "Enter the full URL: the saved one was replaced";
        if (Url.Length > UrlMaxLength)
            return $"URL must be up to {UrlMaxLength} characters";
        if (!Uri.TryCreate(Url.Replace("{", "x").Replace("}", "x"), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
            return "URL must be an absolute http(s) address";
        if (Headers is { Count: > MaxHeaders })
            return $"Up to {MaxHeaders} headers";
        if (Headers?.Any(h => HeaderName(h) is null || HeaderValue(h) == Mask || h.Length > ValueMaxLength) == true)
            return "Headers must look like “Name: value”";
        if (Body is { Count: > MaxBodyFields })
            return $"Up to {MaxBodyFields} body fields";
        if (Body?.Any(p => p.Key.Trim().Length is 0 or > 200 || p.Value.Length > ValueMaxLength) == true)
            return "Body fields need a name (up to 200 characters) and a value up to 4000 characters";
        if (Method == "GET" && Body is { Count: > 0 })
            return "A GET request has no body";
        return null;
    }

    public static string? HeaderName(string header)
    {
        var i = header.IndexOf(':');
        var name = i > 0 ? header[..i].Trim() : null;
        return name is { Length: > 0 } && name.All(c => c > ' ' && c < 127) ? name : null;
    }

    public static string HeaderValue(string header) => header[(header.IndexOf(':') + 1)..].Trim();

    private static string MaskUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.Authority}/{Mask}" : Mask;
}
