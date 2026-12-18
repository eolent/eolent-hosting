using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Tests;

/// <summary>The rules of names, without a host (A1, C2 to C4, N2).</summary>
public sealed class NamesTests
{
    [Theory]
    [InlineData("ab", true)]
    [InlineData("tickets-2", true)]
    [InlineData("a", false)]
    [InlineData("2tickets", false)]
    [InlineData("tickets-", false)]
    [InlineData("-tickets", false)]
    [InlineData("Tickets", false)]
    [InlineData("tick_ets", false)]
    [InlineData("tick.ets", false)]
    [InlineData("čau", false)]
    [InlineData("xn--tickets", false)]
    [InlineData(null, false)]
    public void A1_a_short_name_is_2_to_40_lower_case_letters_digits_and_hyphens(string? text, bool valid) => Assert.Equal(valid, ShortNames.IsValid(text));

    [Fact]
    public void A1_a_short_name_has_at_most_40_characters()
    {
        Assert.True(ShortNames.IsValid(new string('a', 40)));
        Assert.False(ShortNames.IsValid(new string('a', 41)));
    }

    [Theory]
    [InlineData("APP_CONNECTION")]
    [InlineData("app_connection")]
    [InlineData("POSTGRES_PASSWORD")]
    [InlineData("TOKENS_SIGNINGKEY")]
    [InlineData("ConnectionStrings__Default")]
    [InlineData("Eolent__DataProtection__KeysPath")]
    [InlineData("eolent__dataprotection__KEYSPATH")]
    [InlineData("Authentication__Authority")]
    [InlineData("DOTNET_STARTUP_HOOKS")]
    [InlineData("SITE_ADDRESS")]
    [InlineData("HOST_UPSTREAM")]
    public void C4_a_name_the_renderer_uses_is_reserved_in_any_case(string name) => Assert.True(ValueNames.IsReserved(name));

    [Theory]
    [InlineData("AUTHENTICATION_AUTHORITY")]
    [InlineData("Cnb__BaseAddress")]
    [InlineData("OUTBOX_RETAIN_DELIVERED")]
    public void C4_other_names_are_free(string name)
    {
        Assert.True(ValueNames.IsValid(name));
        Assert.False(ValueNames.IsReserved(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1A")]
    [InlineData("A B")]
    [InlineData("A=B")]
    [InlineData("A\nB")]
    [InlineData("A:B")]
    public void C1_a_name_that_is_no_variable_name_is_invalid(string name) => Assert.False(ValueNames.IsValid(name));

    [Fact]
    public void C2_the_required_settings_follow_from_the_modes()
    {
        Assert.Equal(["AUTHENTICATION_AUTHORITY", "AUTHENTICATION_AUDIENCE", "WEB_CLIENT_ID", "WEB_SCOPE", "ADMINISTRATOR_EMAIL"], ValueNames.Required("Single", "Oidc"));
        Assert.Equal(["AUTHENTICATION_AUTHORITY", "AUTHENTICATION_AUDIENCE", "WEB_CLIENT_ID", "WEB_SCOPE"], ValueNames.Required("Multi", "Oidc"));
        Assert.Empty(ValueNames.Required("Single", "Own"));
    }

    [Theory]
    [InlineData("App.Example.COM.", "app.example.com")]
    [InlineData("žluťoučký.example.com", "xn--luouk-uva4it5a4g.example.com")]
    [InlineData("localhost", null)]
    [InlineData("10.0.0.1", null)]
    [InlineData("*.example.com", null)]
    [InlineData("example.com:8080", null)]
    [InlineData("https://example.com", null)]
    [InlineData("exa mple.com", null)]
    [InlineData("-a.example.com", null)]
    [InlineData("a..example.com", null)]
    [InlineData("", null)]
    public void N2_a_host_name_is_stored_in_lower_case_ascii_or_refused(string text, string? expected) => Assert.Equal(expected, HostNames.Normalize(text));

    [Fact]
    public void N1_only_the_root_domain_and_names_below_it_are_under_it()
    {
        Assert.True(HostNames.IsUnder("apps.example.com", "apps.example.com"));
        Assert.True(HostNames.IsUnder("x.apps.example.com", "apps.example.com"));
        Assert.False(HostNames.IsUnder("myapps.example.com", "apps.example.com"));
        Assert.False(HostNames.IsUnder("example.com", "apps.example.com"));
    }
}
