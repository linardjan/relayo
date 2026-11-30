using System.Net;
using System.Net.Http.Json;
using Relayo.Core.Automation;
using Relayo.Core.Security;
using Relayo.Internal.Usedesk;

namespace Relayo.Internal.Automation;

/// <summary>
/// HTTP-запрос правила в очереди. Запрос — зашифрованным: в адресе и заголовках бывают токены, а очередь хранится в БД.
/// </summary>
public sealed record SendRuleHttpRequest(string RuleName, long TicketNumber, string ProtectedRequest);

/// <summary>Сервер ответил ошибкой, которую стоит повторить (5xx, 429): Wolverine повторит с паузой.</summary>
public sealed class RuleHttpRetryException(string message) : Exception(message);

/// <summary>
/// Отправляет HTTP-запросы правил: POST — тело JSON-ом, GET — без тела. Запросы к Telegram Bot API идут через прокси
/// Telegram (TELEGRAM_PROXY_URL), если он задан. В лог — только сервер и код ответа: адрес и заголовки — секреты.
/// </summary>
public sealed class RuleHttpRequestHandler(
    IHttpClientFactory http,
    SecretProtector protector,
    Configuration.InternalSettings settings,
    ILogger<RuleHttpRequestHandler> logger)
{
    public const string QueueName = "rule-http";
    public const string HttpClientName = "rule-http";
    public const string TelegramHttpClientName = "rule-http-telegram";

    public async Task Handle(SendRuleHttpRequest message, CancellationToken ct)
    {
        if (HttpRequestConfig.Unprotect(message.ProtectedRequest, protector) is not { } config
            || !Uri.TryCreate(config.Url, UriKind.Absolute, out var url))
        {
            logger.LogWarning("Rule {Rule} on ticket #{Ticket}: the HTTP request cannot be read", message.RuleName, message.TicketNumber);
            return;
        }

        using var request = new HttpRequestMessage(config.Method == "POST" ? HttpMethod.Post : HttpMethod.Get, url);
        foreach (var header in config.Headers ?? [])
        {
            if (HttpRequestConfig.HeaderName(header) is not { } name)
                continue;
            var value = HttpRequestConfig.HeaderValue(header);
            // Content-Type задаёт тело: в Usedesk его писали заголовком.
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                continue;
            request.Headers.TryAddWithoutValidation(name, value);
        }
        if (config.Method == "POST")
            request.Content = JsonContent.Create(config.Body ?? new Dictionary<string, string>());

        var client = http.CreateClient(url.Host.Equals(settings.Telegram.ApiBaseUrl.Host, StringComparison.OrdinalIgnoreCase)
            ? TelegramHttpClientName
            : HttpClientName);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            // Повтор — по общей политике Wolverine для HttpRequestException; текст ошибки — без адреса.
            logger.LogWarning("Rule {Rule} on ticket #{Ticket}: HTTP {Method} to {Host} failed: {Error}", message.RuleName,
                message.TicketNumber, config.Method, url.Host, UsedeskLog.Safe(ex.Message));
            throw new HttpRequestException($"HTTP request to {url.Host} failed", null, ex.StatusCode);
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
            {
                logger.LogInformation("Rule {Rule} on ticket #{Ticket}: HTTP {Method} to {Host} — {Status}", message.RuleName,
                    message.TicketNumber, config.Method, url.Host, status);
                return;
            }
            logger.LogWarning("Rule {Rule} on ticket #{Ticket}: HTTP {Method} to {Host} returned {Status}", message.RuleName,
                message.TicketNumber, config.Method, url.Host, status);
            if (status >= 500 || response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new RuleHttpRetryException($"HTTP request to {url.Host} returned {status}");
        }
    }
}
