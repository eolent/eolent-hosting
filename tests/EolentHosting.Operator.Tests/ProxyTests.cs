using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Contracts;
using EolentHosting.Operator.Engine;
using EolentHosting.Operator.Link;
using EolentHosting.Operator.Proxy;
using EolentHosting.Operator.Rendering;
using EolentHosting.Operator.Work;

namespace EolentHosting.Operator.Tests;

/// <summary>B9b: the table of addresses becomes the proxy's file, a domain is looked at, and the task kinds do both (N1, N3, N4, N5).</summary>
public sealed class ProxyTests
{
    private const string Socket = "/run/eolent-proxy/admin.sock";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly ConsoleRoute Console = new("console.dev.example.org", "eolenthosting-caddy-1:80");

    private static RouteInstruction Route(string host, string application = "shop", string upstream = "web", string? redirect = null) => new(host, application, upstream, redirect);

    [Fact]
    public void N4_N5_the_table_is_written_as_a_file_with_the_console_first_the_primary_address_served_and_the_others_redirecting()
    {
        var file = CaddyfileWriter.Write([Route("shop.example.com", redirect: "shop.apps.example.org"), Route("shop.apps.example.org"), Route("blog.apps.example.org", "blog", "host")], Console, Socket, "ops@example.org");
        Assert.Equal(
            """
            {
            	admin unix//run/eolent-proxy/admin.sock|0666
            	email ops@example.org
            }

            console.dev.example.org {
            	encode zstd gzip
            	reverse_proxy eolenthosting-caddy-1:80
            }

            blog.apps.example.org {
            	encode zstd gzip
            	reverse_proxy blog-host:8080
            }

            shop.apps.example.org {
            	encode zstd gzip
            	reverse_proxy shop-web:8080
            }

            shop.example.com {
            	redir https://shop.apps.example.org{uri} permanent
            }

            """.ReplaceLineEndings("\n"),
            file);

        // An empty table keeps the Console on the proxy.
        Assert.Contains("console.dev.example.org", CaddyfileWriter.Write([], Console, Socket, null), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("shop.example.com {\n\treverse_proxy evil:1\n}\nx.example.com", "shop", "web")]
    [InlineData("Shop.example.com", "shop", "web")]
    [InlineData("localhost", "shop", "web")]
    [InlineData("shop.example.com", "Shop", "web")]
    [InlineData("shop.example.com", "shop", "database")]
    public void F2_a_name_that_could_write_a_directive_never_reaches_the_file(string host, string application, string upstream)
        => Assert.Throws<ArgumentException>(() => CaddyfileWriter.Write([new RouteInstruction(host, application, upstream, null)], null, Socket, null));

    [Fact]
    public void F2_a_host_served_twice_a_bad_redirect_target_a_bad_socket_and_a_bad_address_are_refused()
    {
        Assert.Throws<ArgumentException>(() => CaddyfileWriter.Write([Route("a.example.com"), Route("a.example.com")], null, Socket, null));
        Assert.Throws<ArgumentException>(() => CaddyfileWriter.Write([Route("a.example.com", redirect: "x} y")], null, Socket, null));
        Assert.Throws<ArgumentException>(() => CaddyfileWriter.Write([], null, "/run/x}\n", null));
        Assert.Throws<ArgumentException>(() => CaddyfileWriter.Write([], null, Socket, "not an address"));
        Assert.Throws<ArgumentException>(() => CaddyfileWriter.Write([], new ConsoleRoute("console.example.org", "x y:80"), Socket, null));
    }

    private static DnsDomainChecker Checker(Func<string, IPAddress[]> answer) => new([IPAddress.Parse("203.0.113.7")], (host, _) => Task.FromResult(answer(host)));

    [Fact]
    public async Task N3_a_domain_leads_here_when_one_of_its_records_is_an_address_of_this_server()
    {
        var result = await Checker(static host => host switch
        {
            "ok.example.com" => [IPAddress.Parse("198.51.100.1"), IPAddress.Parse("203.0.113.7")],
            "other.example.com" => [IPAddress.Parse("198.51.100.1")],
            _ => throw new SocketException(11001),
        }).CheckAsync(new DomainCheckInstructions(["ok.example.com", "other.example.com", "gone.example.com"]), default);

        Assert.Equal([true, false, false], result.Hosts.Select(static h => h.Resolves));
        Assert.Null(result.Hosts[0].Note);
        Assert.Contains("198.51.100.1", result.Hosts[1].Note, StringComparison.Ordinal);
        Assert.Contains("A 203.0.113.7", result.Hosts[1].Note, StringComparison.Ordinal);
        Assert.Contains("does not resolve", result.Hosts[2].Note, StringComparison.Ordinal);
    }

    private sealed class RecordingProxy : IProxy
    {
        public List<string> Applied { get; } = [];

        public Exception? Fail { get; set; }

        public Task ApplyAsync(string caddyfile, CancellationToken cancellationToken)
        {
            if (Fail is not null)
            {
                throw Fail;
            }

            Applied.Add(caddyfile);
            return Task.CompletedTask;
        }
    }

    private static TaskRunner Runner(AddressSettings? addresses)
        => new(new ConsoleClient(new HttpClient { BaseAddress = new Uri("http://console.test") }), new NoEngine(), new ServerProfile(), Path.GetTempPath(), addresses: addresses);

    private static ClaimedTask Claim(string kind, object instructions) => new(Guid.NewGuid(), Guid.NewGuid(), kind, Guid.NewGuid(), JsonSerializer.SerializeToElement(instructions, instructions.GetType(), Web));

    [Fact]
    public async Task N1_a_routing_task_gives_the_proxy_the_file_and_a_refused_file_or_an_unreachable_proxy_fails_the_task_with_its_code()
    {
        var proxy = new RecordingProxy();
        var runner = Runner(new AddressSettings(proxy, Checker(static _ => []), Console, Socket, null));
        var outcome = await runner.RunAsync(Claim(TaskKinds.Routing, new RoutingInstructions([Route("shop.apps.example.org")])), default);
        Assert.Equal("Succeeded", outcome.Outcome);
        Assert.Contains("reverse_proxy shop-web:8080", Assert.Single(proxy.Applied), StringComparison.Ordinal);

        proxy.Fail = new ProxyException("The proxy refused the configuration (400): bad");
        var refused = await runner.RunAsync(Claim(TaskKinds.Routing, new RoutingInstructions([])), default);
        Assert.Equal(("Failed", ProxyException.Code), (refused.Outcome, refused.FailureCode));
        Assert.Contains("refused", refused.LogTail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task N3_a_check_task_reports_what_was_found_and_an_operator_without_settings_for_it_says_so()
    {
        var runner = Runner(new AddressSettings(new RecordingProxy(), Checker(static _ => [IPAddress.Parse("203.0.113.7")]), null, Socket, null));
        var outcome = await runner.RunAsync(Claim(TaskKinds.DomainCheck, new DomainCheckInstructions(["shop.example.com"])), default);
        Assert.Equal("Succeeded", outcome.Outcome);
        Assert.True(outcome.Result!.Value.GetProperty("hosts")[0].GetProperty("resolves").GetBoolean());

        foreach (var kind in new[] { TaskKinds.Routing, TaskKinds.DomainCheck })
        {
            var without = await Runner(null).RunAsync(Claim(kind, kind == TaskKinds.Routing ? new RoutingInstructions([]) : new DomainCheckInstructions([])), default);
            Assert.Equal(("Failed", FailureCodes.ProxyNotConfigured), (without.Outcome, without.FailureCode));
        }
    }
}
