using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Tests;

/// <summary>The list of hosts that closed applications may reach: what is a host, and what is not (egress block plan).</summary>
public sealed class EgressHostsTests
{
    [Theory]
    [InlineData("api.example.com", "api.example.com")]
    [InlineData("API.Example.COM", "api.example.com")]
    [InlineData("api.example.com.", "api.example.com")]
    public void A_plain_host_name_is_taken_in_lower_case(string text, string expected) => Assert.Equal(expected, EgressHosts.Normalize(text));

    [Theory]
    [InlineData("*.example.com")]
    [InlineData("example.com:443")]
    [InlineData("example.com/path")]
    [InlineData("https://example.com")]
    [InlineData("10.0.0.1")]
    [InlineData("localhost")]
    [InlineData("two words.example.com")]
    [InlineData("")]
    [InlineData(null)]
    public void An_address_a_wildcard_a_port_a_path_or_a_space_is_not_a_host(string? text) => Assert.Null(EgressHosts.Normalize(text));

    [Fact]
    public void A_stored_list_is_sorted_without_duplicates_and_the_names_that_are_not_valid_are_apart()
    {
        var (hosts, invalid) = EgressHosts.Parse("b.example.com, a.example.com\nB.example.com;*.example.com  10.1.1.1");
        Assert.Equal(["a.example.com", "b.example.com"], hosts);
        Assert.Equal(["*.example.com", "10.1.1.1"], invalid);
    }

    [Theory]
    [InlineData("https://idp.example.com/realms/main", "idp.example.com")]
    [InlineData("https://IDP.example.com", "idp.example.com")]
    [InlineData("http://idp.example.com", null)]
    [InlineData("https://idp.example.com:8443", null)]
    [InlineData("https://10.0.0.1", null)]
    [InlineData("not an address", null)]
    public void The_host_of_a_sign_in_authority_is_taken_only_from_a_plain_https_address(string authority, string? expected) => Assert.Equal(expected, EgressHosts.HostOf(authority));
}
