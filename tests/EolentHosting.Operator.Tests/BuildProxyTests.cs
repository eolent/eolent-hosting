using System;
using System.Linq;
using EolentHosting.Operator.Proxy;

namespace EolentHosting.Operator.Tests;

public sealed class BuildProxyTests
{
    [Fact]
    public void A_proxy_becomes_the_predefined_proxy_build_arguments_in_both_spellings()
    {
        var arguments = BuildProxyArguments.For("172.29.250.2:3129");

        Assert.Equal(
            [
                "--build-arg", "HTTP_PROXY=http://172.29.250.2:3129",
                "--build-arg", "HTTPS_PROXY=http://172.29.250.2:3129",
                "--build-arg", "NO_PROXY=localhost,127.0.0.1",
                "--build-arg", "http_proxy=http://172.29.250.2:3129",
                "--build-arg", "https_proxy=http://172.29.250.2:3129",
                "--build-arg", "no_proxy=localhost,127.0.0.1",
            ],
            arguments);
    }

    [Fact]
    public void A_name_is_taken_too()
    {
        Assert.Contains("HTTPS_PROXY=http://egress-proxy:3129", BuildProxyArguments.For("egress-proxy:3129"));
    }

    [Theory]
    [InlineData("egress-proxy")]
    [InlineData("egress-proxy:0")]
    [InlineData("egress-proxy:65536")]
    [InlineData("egress-proxy:99999")]
    [InlineData("Egress-Proxy:3129")]
    [InlineData("http://egress-proxy:3129")]
    [InlineData("user@egress-proxy:3129")]
    [InlineData("egress proxy:3129")]
    [InlineData("egress-proxy:3129 --network host")]
    [InlineData("egress-proxy:3129\n")]
    [InlineData("egress-proxy/x:3129")]
    [InlineData("-bad:3129")]
    public void A_value_that_is_not_host_and_port_is_refused_without_quoting_it(string value)
    {
        var exception = Assert.Throws<ArgumentException>(() => BuildProxyArguments.For(value));

        Assert.DoesNotContain(value, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_value_is_refused()
    {
        Assert.Throws<ArgumentException>(() => BuildProxyArguments.For(string.Empty));
    }

    [Fact]
    public void No_argument_can_start_another_option()
    {
        // The value is always the second of a --build-arg pair, never an option of its own.
        var arguments = BuildProxyArguments.For("172.29.250.2:3129");

        Assert.All(arguments.Where((_, i) => i % 2 == 1), a => Assert.DoesNotMatch("^-", a));
    }
}
