using Relayo.Core;
using Relayo.Core.Automation;
using Relayo.Core.Clients;
using Relayo.Internal.Usedesk;

namespace Relayo.Tests;

/// <summary>Компании клиентов: перенос из Usedesk (client_companies, update_company) и проверка доменов.</summary>
public class UsedeskCompanyMappingTests
{
    private static UsedeskCompany Company(string? address = null, string? domains = null, string name = "Alpha", string? avatar = null) =>
        new(22, name, "Важный клиент", domains, "+7 999 000-00-00", address, true, avatar, 120);

    [Fact]
    public void Php_serialized_address_is_split_into_country_city_and_address()
    {
        // Как на проде: длины строк — в байтах UTF-8 («США» — 6 байт).
        var m = UsedeskCompanyMapping.Company(Company("""a:3:{s:7:"country";s:6:"США";s:4:"city";s:8:"New-York";s:7:"address";s:0:"";}"""));

        Assert.Equal("США", m.Input.Country);
        Assert.Equal("New-York", m.Input.City);
        Assert.Null(m.Input.Address);
        Assert.Equal("Alpha", m.Input.Name);
        Assert.Equal("Важный клиент", m.Input.Note);
        Assert.True(m.Input.IsVip);
        Assert.Empty(m.Notes);
    }

    [Fact]
    public void Empty_serialized_address_gives_nothing_and_plain_text_goes_to_the_address()
    {
        var empty = UsedeskCompanyMapping.Company(Company("""a:3:{s:7:"country";s:0:"";s:4:"city";s:0:"";s:7:"address";s:0:"";}"""));
        Assert.Null(empty.Input.Country);
        Assert.Null(empty.Input.City);
        Assert.Null(empty.Input.Address);

        var plain = UsedeskCompanyMapping.Company(Company("Москва, ул. Тверская, 1"));
        Assert.Equal("Москва, ул. Тверская, 1", plain.Input.Address);
        Assert.Null(plain.Input.Country);
    }

    [Theory]
    [InlineData("example.com, @Mail.example.org", "example.com,mail.example.org")]
    [InlineData("""["example.com","sub.example.com"]""", "example.com,sub.example.com")]
    [InlineData("""a:2:{i:0;s:11:"example.com";i:1;s:12:"@example.org";}""", "example.com,example.org")]
    [InlineData("example.com\nexample.com;  example.net", "example.com,example.net")]
    [InlineData(null, "")]
    public void Domains_in_any_usedesk_format(string? raw, string expected) =>
        Assert.Equal(expected, string.Join(",", UsedeskCompanyMapping.Company(Company(domains: raw)).Input.Domains ?? []));

    [Fact]
    public void Bad_domains_and_avatar_are_noted()
    {
        var m = UsedeskCompanyMapping.Company(Company(domains: "example.com, not a domain!", avatar: "/storage/avatars/1.png", name: " "));

        Assert.Equal(["example.com"], m.Input.Domains);
        Assert.Equal("Usedesk company 22", m.Input.Name);
        Assert.Contains(m.Notes, n => n.Contains("“not”") || n.Contains("“domain!”") || n.Contains("not a domain"));
        Assert.Contains(m.Notes, n => n.Contains("avatar"));
    }

    [Theory]
    [InlineData("""a:1:{s:3:"key";s:3:"абв";}""")] // длина в символах, а не в байтах — не PHP
    [InlineData("a:1:{")]
    [InlineData("not php")]
    public void Broken_php_serialize_is_not_parsed(string text) =>
        Assert.Null(UsedeskCompanyMapping.PhpUnserialize(text));

    [Theory]
    [InlineData("@Example.COM", "example.com")]
    [InlineData(" пример.рф ", "пример.рф")]
    public void Domains_are_normalized(string raw, string expected) =>
        Assert.Equal([expected], ClientCompany.NormalizeDomains([raw]));

    [Theory]
    [InlineData("localhost")]
    [InlineData("exa mple.com")]
    [InlineData("example..com")]
    public void Bad_domains_are_rejected(string raw) =>
        Assert.Throws<DomainException>(() => ClientCompany.NormalizeDomains([raw]));

    [Fact]
    public void Update_company_becomes_set_company()
    {
        var alpha = Guid.NewGuid();
        var lookups = UsedeskRuleLookups.Empty with { Companies = new Dictionary<int, Guid> { [22] = alpha } };
        UsedeskTrigger Rule(string value) => new(1, "Company", null, true, false, 0, false, true, false,
            [new("and", "message_from_client", null, null, null)], [], [new(1, "update_company", value, null)]);

        var m = UsedeskRuleMapping.Rule(Rule("22"), lookups);
        Assert.True(m.Complete, string.Join("; ", m.Missing));
        Assert.Equal([new RuleAction("set_company", alpha.ToString())], m.Input.Definition.Actions);

        var missing = UsedeskRuleMapping.Rule(Rule("431"), lookups);
        Assert.False(missing.Complete);
        Assert.Contains("company #431 is not imported yet", missing.Missing[0]);

        var byField = UsedeskRuleMapping.Rule(Rule("""{"type":"field","field":"email","regexp":"@(.*)"}"""), lookups);
        Assert.False(byField.Complete);
        Assert.Contains("only a fixed company", byField.Missing[0]);
    }
}
