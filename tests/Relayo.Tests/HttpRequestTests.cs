using System.Security.Cryptography;
using Relayo.Core.Automation;
using Relayo.Core.Fields;
using Relayo.Core.Security;
using Relayo.Internal.Usedesk;

namespace Relayo.Tests;

public class HttpRequestTests
{
    // Явно фейковый токен бота: только для проверки маскирования.
    private const string FakeUrl = "https://api.telegram.org/bot123456:FAKE_TOKEN_FOR_TESTS_ONLY_xxxxxxxxxx/sendMessage?chat_id=1&text={client.name}";
    private static readonly SecretProtector Protector = new(RandomNumberGenerator.GetBytes(32));
    private static readonly Guid Topic = Guid.NewGuid();
    private static readonly Guid Payment = Guid.NewGuid();

    private static readonly UsedeskRuleLookups Lookups = new(
        new Dictionary<int, Guid>(), new Dictionary<int, Guid>(), new Dictionary<int, string>(), new HashSet<int>(),
        new Dictionary<int, UsedeskFieldLink> { [123] = new(Topic, TicketFieldType.List, new Dictionary<int, Guid> { [1] = Payment }) });

    [Fact]
    public void Stored_encrypted_and_masked_for_the_admin()
    {
        var config = new HttpRequestConfig(Guid.NewGuid(), "POST", FakeUrl, ["X-Api-Key: fake-key-for-tests"], new Dictionary<string, string> { ["text"] = "Hi" });
        var stored = config.Protect(Protector);
        Assert.DoesNotContain("FAKE_TOKEN", stored);
        Assert.Equal(config.ToJson(), HttpRequestConfig.Unprotect(stored, Protector)!.ToJson());

        var masked = config.Masked();
        Assert.Equal("https://api.telegram.org/***", masked.Url);
        Assert.Equal(["X-Api-Key: ***"], masked.Headers);
        // Из админки вернулось замаскированное — остаётся сохранённое; новое значение — заменяет.
        Assert.Equal(config.ToJson(), masked.MergeWith(config).ToJson());
        var changed = masked with { Url = "https://example.org/hook", Headers = ["X-Api-Key: new-fake-key"] };
        Assert.Equal("https://example.org/hook", changed.MergeWith(config).Url);
        Assert.Equal(["X-Api-Key: new-fake-key"], changed.MergeWith(config).Headers);
        Assert.NotNull(masked.Problem());
    }

    [Theory]
    [InlineData("PUT", "https://example.org", "Method")]
    [InlineData("POST", "ftp://example.org", "absolute http")]
    [InlineData("GET", "https://example.org", "no body")]
    public void Problems(string method, string url, string problem) =>
        Assert.Contains(problem, new HttpRequestConfig(Guid.NewGuid(), method, url, null, new Dictionary<string, string> { ["a"] = "b" }).Problem());

    [Fact]
    public void Variables_in_texts_and_urls()
    {
        var vars = new Dictionary<string, string> { ["client.name"] = "Иван Петров", ["ticket.number"] = "42", [$"field:{Topic}"] = "Оплата" };
        Assert.Equal("Тикет 42: Иван Петров, Оплата {unknown.var}", RuleMatcher.Render($"Тикет {{ticket.number}}: {{CLIENT.NAME}}, {{field:{Topic}}} {{unknown.var}}", vars));
        Assert.Equal("https://x.org/?text=%D0%98%D0%B2%D0%B0%D0%BD%20%D0%9F%D0%B5%D1%82%D1%80%D0%BE%D0%B2",
            RuleMatcher.Render("https://x.org/?text={client.name}", vars, Uri.EscapeDataString));
    }

    [Fact]
    public void Usedesk_post_query()
    {
        var notes = new List<string>();
        var (config, problem) = UsedeskRuleMapping.HttpRequest("post_query",
            """{"url":"https://script.google.com/macros/s/fake/exec","data":{"Ссылка на обращение":"https://secure.usedesk.ru/tickets/{{ticket_id}}","ФИО оператора":"{{user_name}}","Тема":"{{ticket_field__123}}","Клиент":"{client_id}"}}""",
            Lookups, notes);
        Assert.Null(problem);
        Assert.Equal("POST", config!.Method);
        Assert.Equal("{ticket.url}", config.Body!["Ссылка на обращение"]);
        Assert.Equal("{operator.name}", config.Body["ФИО оператора"]);
        Assert.Equal($"{{field:{Topic}}}", config.Body["Тема"]);
        Assert.Equal("{client.id}", config.Body["Клиент"]);
        Assert.Contains(notes, n => n.Contains("ADMIN_BASE_URL"));
    }

    [Fact]
    public void Request_address_is_not_shown_in_the_reasons()
    {
        var trigger = new UsedeskTrigger(1, "Bot", null, true, false, 0, false, true, false,
            [new("and", "message_from_client", null, null, null)], [],
            [new(1, "get_query", "https://api.telegram.org/bot123456:FAKE_TOKEN_FOR_TESTS/sendMessage?text={{unknown_var}}", null)]);
        var m = UsedeskRuleMapping.Rule(trigger, Lookups);
        Assert.False(m.Complete);
        Assert.DoesNotContain("FAKE_TOKEN", string.Join(" ", m.Missing) + m.Input.Description);
        Assert.Contains("{{unknown_var}}", m.Missing[0]);
    }

    [Fact]
    public void Usedesk_get_query_and_refusals()
    {
        var notes = new List<string>();
        var (get, problem) = UsedeskRuleMapping.HttpRequest("get_query",
            "https://api.telegram.org/bot123456:FAKE/sendMessage?chat_id=-1&text=%D0%9D%D0%BE%D0%B2%D1%8B%D0%B9 {{client_name}} {{ticket_id}}", Lookups, notes);
        Assert.Null(problem);
        Assert.Equal("GET", get!.Method);
        Assert.EndsWith("{client.name} {ticket.number}", get.Url);

        Assert.Contains("Usedesk API", UsedeskRuleMapping.HttpRequest("post_query",
            """{"url":"https://usedesk.example/uapi/update_ticket","data":{"api_token":"fake","ticket_id":"{{ticket_id}}"},"headers":["Content-Type: application/json"]}""",
            Lookups, notes).Problem);
        Assert.Contains("{{ticket_field__999}}", UsedeskRuleMapping.HttpRequest("post_query",
            """{"url":"https://chat.example/hooks/fake","data":{"text":"{{ticket_field__999}}"}}""", Lookups, notes).Problem);
    }
}
