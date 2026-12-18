using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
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

/// <summary>The egress block, operator half: the filter file of the egress proxy, the task that writes it, and the renderer's closed applications.</summary>
public sealed class EgressTests
{
    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly ServerProfile Closing = new(sharedNetwork: "eolent-apps", closedNetwork: "eolent-apps-closed", egressProxy: "egress-proxy:3128");

    [Fact]
    public void The_filter_is_one_exact_name_on_a_line_sorted_whatever_the_order_of_the_list()
        => Assert.Equal(
            "# The hosts that closed applications may reach. Written by the operator; do not edit.\napi.example.com\nidp.example.org\n",
            EgressFilterWriter.Write(["idp.example.org", "api.example.com"]));

    [Fact]
    public void An_empty_list_is_a_filter_that_lets_nothing_through() => Assert.DoesNotContain("example", EgressFilterWriter.Write([]), StringComparison.Ordinal);

    [Theory]
    [InlineData("Api.example.com")]
    [InlineData("*.example.com")]
    [InlineData("api.example.com:443")]
    [InlineData("api.example.com/path")]
    [InlineData("api example.com")]
    [InlineData("10.0.0.1")]
    [InlineData("localhost")]
    [InlineData("")]
    [InlineData("-api.example.com")]
    [InlineData("api.example.com\nevil.example.net")]
    public void A_name_that_is_not_an_exact_lower_case_host_is_refused_without_quoting_it(string host)
    {
        var refusal = Assert.Throws<ArgumentException>(() => EgressFilterWriter.Write(["ok.example.com", host]));
        Assert.DoesNotContain(host.Length > 0 ? host.Split('\n')[0] : "\u0001", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_twice_or_too_many_names_are_refused()
    {
        Assert.Throws<ArgumentException>(() => EgressFilterWriter.Write(["a.example.com", "a.example.com"]));
        Assert.Throws<ArgumentException>(() => EgressFilterWriter.Write([.. Enumerable.Range(0, EgressFilterWriter.MaxHosts + 1).Select(static i => $"h{i}.example.com")]));
    }

    [Fact]
    public async Task The_file_is_replaced_whole_and_nothing_is_left_beside_it()
    {
        var folder = Directory.CreateTempSubdirectory("egress-").FullName;
        try
        {
            var path = Path.Combine(folder, "allowed-hosts");
            var proxy = new FileEgressProxy(path);
            await proxy.ApplyAsync("a.example.com\n", default);
            await proxy.ApplyAsync("b.example.com\n", default);
            Assert.Equal("b.example.com\n", await File.ReadAllTextAsync(path));
            Assert.Equal([path], Directory.GetFileSystemEntries(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_folder_that_is_missing_fails_the_write_with_the_proxy_code_and_no_path()
    {
        var path = Path.Combine(Path.GetTempPath(), "no-such-folder-" + Guid.NewGuid().ToString("N"), "allowed-hosts");
        var failure = await Assert.ThrowsAsync<ProxyException>(() => new FileEgressProxy(path).ApplyAsync("a.example.com\n", default));
        Assert.DoesNotContain(path, failure.Message, StringComparison.Ordinal);
    }

    private sealed class RecordingEgress : IEgressProxy
    {
        public List<string> Applied { get; } = [];

        public Task ApplyAsync(string filter, CancellationToken cancellationToken)
        {
            Applied.Add(filter);
            return Task.CompletedTask;
        }
    }

    private static TaskRunner Runner(EgressSettings? egress)
        => new(new ConsoleClient(new HttpClient { BaseAddress = new Uri("http://console.test") }), new NoEngine(), new ServerProfile(), Path.GetTempPath(), egress: egress);

    private static ClaimedTask Claim(params string[] hosts) => new(Guid.NewGuid(), Guid.NewGuid(), TaskKinds.Egress, Guid.NewGuid(), JsonSerializer.SerializeToElement(new EgressInstructions(hosts), Web));

    [Fact]
    public async Task An_egress_task_writes_the_filter_and_a_bad_name_or_no_place_to_write_fails_it_with_its_code()
    {
        var proxy = new RecordingEgress();
        var runner = Runner(new EgressSettings(proxy));
        Assert.Equal("Succeeded", (await runner.RunAsync(Claim("a.example.com"), default)).Outcome);
        Assert.Contains("a.example.com", Assert.Single(proxy.Applied), StringComparison.Ordinal);

        var refused = await runner.RunAsync(Claim("*.example.com"), default);
        Assert.Equal(("Failed", FailureCodes.EgressRefused), (refused.Outcome, refused.FailureCode));
        Assert.Single(proxy.Applied);

        var without = await Runner(null).RunAsync(Claim("a.example.com"), default);
        Assert.Equal(("Failed", FailureCodes.EgressNotConfigured), (without.Outcome, without.FailureCode));
    }

    // -- The renderer.

    private static DeployInstructions Instructions(string egress = "closed", Dictionary<string, string>? settings = null)
        => new(
            "tickets",
            1,
            null,
            Digest,
            Digest,
            "Single",
            "Oidc",
            512,
            settings ?? new Dictionary<string, string>
            {
                ["AUTHENTICATION_AUTHORITY"] = "https://login.example.test",
                ["AUTHENTICATION_AUDIENCE"] = "audience",
                ["WEB_CLIENT_ID"] = "client-1",
                ["WEB_SCOPE"] = "openid",
                ["ADMINISTRATOR_EMAIL"] = "admin@example.test",
            },
            new Dictionary<string, string> { ["POSTGRES_PASSWORD"] = "pw" },
            egress);

    [Fact]
    public void A_closed_application_joins_only_the_closed_network_and_its_containers_name_the_proxy()
    {
        var rendered = ComposeRenderer.Render(Instructions(), Closing);
        Assert.Contains("name: \"eolent-apps-closed\"", rendered.ComposeFile, StringComparison.Ordinal);
        Assert.Contains("external: true", rendered.ComposeFile, StringComparison.Ordinal);
        Assert.DoesNotContain("eolent-apps\"", rendered.ComposeFile.Replace("eolent-apps-closed\"", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal("http://egress-proxy:3128", rendered.Environment["HTTPS_PROXY"]);
        Assert.Equal("http://egress-proxy:3128", rendered.Environment["http_proxy"]);
        Assert.Equal("localhost,127.0.0.1,postgres,tickets-host,tickets-web", rendered.Environment["NO_PROXY"]);

        // The host and the web container both name them; the migration does not need them.
        foreach (var variable in new[] { "HTTPS_PROXY", "HTTP_PROXY", "NO_PROXY", "https_proxy", "http_proxy", "no_proxy" })
        {
            Assert.Equal(2, rendered.ComposeFile.Split($"\"{variable}\": ", StringSplitOptions.None).Length - 1);
        }
    }

    [Fact]
    public void An_open_application_is_rendered_as_before_and_names_no_proxy()
    {
        var open = ComposeRenderer.Render(Instructions("open"), Closing);
        Assert.DoesNotContain("PROXY", string.Concat(open.Environment.Keys), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("name: \"eolent-apps\"", open.ComposeFile, StringComparison.Ordinal);
        Assert.DoesNotContain("closed", open.ComposeFile, StringComparison.Ordinal);
        Assert.Equal(open.ComposeFile, ComposeRenderer.Render(Instructions("open"), new ServerProfile(sharedNetwork: "eolent-apps")).ComposeFile);
    }

    [Fact]
    public void A_closed_application_is_refused_on_a_server_that_cannot_close_it_and_an_unknown_mode_is_refused()
    {
        Assert.Equal("/egress", Assert.Throws<RenderRefusedException>(() => ComposeRenderer.Render(Instructions(), new ServerProfile(sharedNetwork: "eolent-apps"))).Field);
        Assert.Equal("/egress", Assert.Throws<RenderRefusedException>(() => ComposeRenderer.Render(Instructions(), new ServerProfile(closedNetwork: "eolent-apps-closed"))).Field);
        Assert.Equal("/egress", Assert.Throws<RenderRefusedException>(() => ComposeRenderer.Render(Instructions("maybe"), Closing)).Field);
    }

    [Fact]
    public void A_setting_cannot_take_the_place_of_a_proxy_variable_of_a_closed_application()
    {
        var settings = new Dictionary<string, string>
        {
            ["AUTHENTICATION_AUTHORITY"] = "https://login.example.test",
            ["AUTHENTICATION_AUDIENCE"] = "audience",
            ["WEB_CLIENT_ID"] = "client-1",
            ["WEB_SCOPE"] = "openid",
            ["ADMINISTRATOR_EMAIL"] = "admin@example.test",
            ["HTTPS_PROXY"] = "http://elsewhere.example.net:3128",
        };
        Assert.Equal("/settings/HTTPS_PROXY", Assert.Throws<RenderRefusedException>(() => ComposeRenderer.Render(Instructions(settings: settings), Closing)).Field);
    }

    [Theory]
    [InlineData("Bad Name", null)]
    [InlineData(null, "no-port")]
    [InlineData(null, "name:port")]
    [InlineData(null, "egress-proxy:0")]
    [InlineData(null, "egress-proxy:65536")]
    [InlineData(null, "egress-proxy:99999")]
    public void The_profile_refuses_a_network_or_proxy_address_that_is_not_one(string? network, string? proxy)
        => Assert.Throws<ArgumentException>(() => new ServerProfile(closedNetwork: network, egressProxy: proxy));
}
