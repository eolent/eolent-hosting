using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using EolentHosting.Applications.Api;
using EolentHosting.Applications.Application;
using EolentHosting.Applications.Application.Deployments;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace EolentHosting.Applications.Tests;

/// <summary>Deployments and the operator's queue over HTTP on PostgreSQL, the tests being the operator (T1 to T7, R1 to R4, D1, D2, D8 to D10, A4, U6).</summary>
[Collection("postgresql")]
public sealed class TaskQueueTests(PostgreSql database) : IAsyncLifetime
{
    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string Migration = "20261215101720_Initial";
    private static readonly string[] Differed = ["Dockerfile", "deploy/"];
    private static readonly string[] OneBad = ["ok.example.com", "*.example.com"];
    private static readonly string[] TwoGood = ["B.example.com", "a.example.com"];
    private static readonly string[] AllThree = ["a.example.com", "b.example.com", "idp.example.com"];

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(static h => h.GetString()!)];

    private ApplicationsApiHost _host = null!;
    private HttpClient _admin = null!;
    private HttpClient _operator = null!;

    public Task InitializeAsync()
    {
        _host = database.Host();
        _admin = _host.Client(ApplicationsApiHost.AdminA, ApplicationsApiHost.TenantA);
        _operator = _host.Operator();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _admin.Dispose();
        _operator.Dispose();
        await _host.DisposeAsync();
        Directory.Delete(_host.Uploads, recursive: true);
        Assert.True(_host.Faults.Entries.Count == 0, string.Join(Environment.NewLine, _host.Faults.Entries));
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : ApplicationsApiHost.Json(body) };
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : await ApplicationsApiHost.ReadAsync(response));
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string path, object? body = null) => SendAsync(_admin, HttpMethod.Post, path, body);

    private async Task<JsonElement> GetAsync(string path)
    {
        var (status, body) = await SendAsync(_admin, HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    // An application with everything it needs, and its path.
    private async Task<string> ApplicationAsync(string slug, HttpClient? client = null)
    {
        client ??= _admin;
        var (status, body) = await SendAsync(client, HttpMethod.Post, "/api/v1/applications", new { name = slug, slug });
        Assert.Equal(HttpStatusCode.Created, status);
        var path = "/api/v1/applications/" + body.GetProperty("id").GetString();
        foreach (var name in (await SendAsync(client, HttpMethod.Get, path + "/configuration")).Body.GetProperty("missing").EnumerateArray())
        {
            Assert.Equal(HttpStatusCode.Created, (await SendAsync(client, HttpMethod.Post, path + "/settings", new { name = name.GetString(), value = "https://idp.example.com" })).Status);
        }

        return path;
    }

    private async Task<string> UploadAsync(string path, string content, HttpClient? client = null, bool web = false)
    {
        using var body = new ByteArrayContent(web ? Archives.With(("note.txt", content), ("web/package.json", "{}"), ("web/package-lock.json", "{}")) : Archives.With(("note.txt", content)));
        body.Headers.ContentType = new MediaTypeHeaderValue("application/gzip");
        using var response = await (client ?? _admin).PostAsync(new Uri(path + "/uploads", UriKind.Relative), body);
        var answer = await ApplicationsApiHost.ReadAsync(response);
        Assert.True(response.IsSuccessStatusCode, answer.ToString());
        return answer.GetProperty("id").GetString()!;
    }

    // Asks for a deployment of a new upload.
    private async Task<JsonElement> DeployAsync(string path, string content = "one", HttpClient? client = null, bool web = false)
    {
        var (status, body) = await SendAsync(client ?? _admin, HttpMethod.Post, path + "/deployments", new { uploadId = await UploadAsync(path, content, client, web) });
        Assert.True(status == HttpStatusCode.Created, body.ToString());
        return body;
    }

    private async Task<JsonElement?> ClaimAsync(string server = "main", HttpClient? client = null)
    {
        var (status, body) = await SendAsync(client ?? _operator, HttpMethod.Post, OperatorEndpoints.Root + "/tasks/claim", new { server });
        Assert.Contains(status, new[] { HttpStatusCode.OK, HttpStatusCode.NoContent });
        return status == HttpStatusCode.OK ? body : null;
    }

    private async Task<JsonElement> NextAsync(string kind)
    {
        var task = await ClaimAsync();

        // What a change of an address or of what runs asks the proxy for is not what these tests are about: it is done and passed over, unless it is what is asked for.
        while (kind != TaskKinds.Routing && task is { } routing && routing.GetProperty("kind").GetString() == TaskKinds.Routing)
        {
            await DoneAsync(routing);
            task = await ClaimAsync();
        }

        Assert.True(task is not null, "Nothing to claim; expected " + kind);
        Assert.Equal(kind, task.Value.GetProperty("kind").GetString());
        return task.Value;
    }

    [Fact]
    public async Task N1_a_deployed_application_asks_the_proxy_for_its_address_and_the_task_carries_the_whole_table()
    {
        var path = await ApplicationAsync("tickets");
        _ = await DeployAsync(path);
        await RunAsync();
        var routing = await NextAsync(TaskKinds.Routing);
        Assert.Equal(JsonValueKind.Array, routing.GetProperty("instructions").GetProperty("routes").ValueKind);
        await DoneAsync(routing);
        await NothingElseAsync();
    }

    [Fact]
    public async Task N1_the_table_holds_the_applications_of_every_tenant_not_only_of_the_tenant_of_the_task()
    {
        foreach (var tenant in new[] { ApplicationsApiHost.TenantA, ApplicationsApiHost.TenantB })
        {
            await _host.InTenantAsync(tenant, async services =>
            {
                await services.GetRequiredService<Eolent.Kernel.Settings.ISettings>().SetAsync("Applications.RootDomain", Eolent.Kernel.Settings.SettingLevel.Tenant, "apps.example.com", new Eolent.Kernel.Settings.SettingContext(tenant, null));
                return 0;
            });
        }

        using var adminB = _host.Client(ApplicationsApiHost.AdminB, ApplicationsApiHost.TenantB);
        var one = await ApplicationAsync("alpha-shop");
        _ = await DeployAsync(one);
        await RunAsync();
        var two = await ApplicationAsync("beta-shop", adminB);
        _ = await DeployAsync(two, client: adminB);
        await RunAsync();

        // The table is made when the task is claimed, from everything that runs, so a deployment of one tenant does not drop the route of the other.
        JsonElement? last = null;
        while (await ClaimAsync() is { } task)
        {
            if (task.GetProperty("kind").GetString() == TaskKinds.Routing)
            {
                last = task;
            }

            await DoneAsync(task);
        }

        Assert.NotNull(last);
        var hosts = last!.Value.GetProperty("instructions").GetProperty("routes").EnumerateArray().Select(static r => r.GetProperty("host").GetString()).ToList();
        Assert.Contains("alpha-shop.apps.example.com", hosts);
        Assert.Contains("beta-shop.apps.example.com", hosts);
    }

    [Fact]
    public async Task N1_the_reconciler_asks_for_the_table_once_after_a_start_and_again_only_when_it_changed()
    {
        var path = await ApplicationAsync("tickets");
        _ = await DeployAsync(path);
        await RunAsync();
        while (await ClaimAsync() is { } task)
        {
            await DoneAsync(task);
        }

        Task<int> Reconcile() => _host.InTenantAsync(ApplicationsApiHost.TenantA, async services =>
        {
            await services.GetRequiredService<RoutingReconciler>().RunAsync(default);
            return 0;
        });

        // A new process knows nothing of the table: it asks, and does not ask again for the same table.
        await Reconcile();
        var first = await ClaimAsync();
        Assert.Equal(TaskKinds.Routing, first?.GetProperty("kind").GetString());
        await DoneAsync(first!.Value);
        await Reconcile();
        Assert.Null(await ClaimAsync());

        // The proxy can lose the routes without the table changing: the same table is asked for again after a quarter of an hour.
        _host.Clock.Advance(RoutingMemory.Refresh + TimeSpan.FromMinutes(1));
        await Reconcile();
        var refreshed = await ClaimAsync();
        Assert.Equal(TaskKinds.Routing, refreshed?.GetProperty("kind").GetString());
        await DoneAsync(refreshed!.Value);

        // An address that appears without a deployment (a root domain that was set) is asked for at the next run.
        await _host.InTenantAsync(ApplicationsApiHost.TenantA, async services =>
        {
            await services.GetRequiredService<Eolent.Kernel.Settings.ISettings>().SetAsync("Applications.RootDomain", Eolent.Kernel.Settings.SettingLevel.Tenant, "apps.example.com", new Eolent.Kernel.Settings.SettingContext(ApplicationsApiHost.TenantA, null));
            return 0;
        });
        await Reconcile();
        var again = await ClaimAsync();
        Assert.Equal(TaskKinds.Routing, again?.GetProperty("kind").GetString());
        Assert.Contains("tickets.apps.example.com", again!.Value.GetProperty("instructions").GetProperty("routes").EnumerateArray().Select(static r => r.GetProperty("host").GetString()));
    }

    private Task<int> SetSettingAsync(string name, string value) => _host.InTenantAsync(ApplicationsApiHost.TenantA, async services =>
    {
        await services.GetRequiredService<Eolent.Kernel.Settings.ISettings>().SetAsync(name, Eolent.Kernel.Settings.SettingLevel.Tenant, value, new Eolent.Kernel.Settings.SettingContext(ApplicationsApiHost.TenantA, null));
        return 0;
    });

    private async Task<(HttpStatusCode Status, JsonElement Body)> SetEgressModeAsync(string path, string mode, HttpClient? client = null)
    {
        var version = Text(await GetAsync(path), "version");
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(path + "/egress", UriKind.Relative)) { Content = ApplicationsApiHost.Json(new { mode }) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        using var response = await (client ?? _admin).SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private async Task<JsonElement> NextEgressAsync()
    {
        // Routing tasks that a deployment asks for are finished on the way.
        while (await ClaimAsync() is { } task)
        {
            if (task.GetProperty("kind").GetString() == TaskKinds.Egress)
            {
                return task;
            }

            await DoneAsync(task);
        }

        Assert.Fail("No egress.apply task to claim");
        return default;
    }

    [Fact]
    public async Task Egress_a_new_application_is_open_unless_the_installation_says_closed_and_a_value_that_is_not_a_mode_closes_it()
    {
        var open = await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = "one", slug = "one" });
        Assert.Equal("open", Text(open.Body, "egress"));
        _ = await SetSettingAsync("Applications.Egress.Default", "closed");
        Assert.Equal("closed", Text((await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = "two", slug = "two" })).Body, "egress"));
        _ = await SetSettingAsync("Applications.Egress.Default", "clsoed");
        Assert.Equal("closed", Text((await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = "three", slug = "three" })).Body, "egress"));

        _ = await SetSettingAsync("Applications.Egress.Default", string.Empty);
        Assert.Equal("closed", Text((await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = "five", slug = "five" })).Body, "egress"));

        // A request cannot choose it.
        _ = await SetSettingAsync("Applications.Egress.Default", "open");
        Assert.Equal("open", Text((await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = "four", slug = "four", egress = "closed" })).Body, "egress"));
    }

    [Fact]
    public async Task Egress_the_mode_is_set_at_its_own_endpoint_by_somebody_who_may_and_not_by_a_patch()
    {
        var path = await ApplicationAsync("tickets");
        var version = Text(await GetAsync(path), "version");
        using (var patch = new HttpRequestMessage(HttpMethod.Patch, new Uri(path, UriKind.Relative)) { Content = ApplicationsApiHost.Json(new { egress = "closed" }, "application/merge-patch+json") })
        {
            patch.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
            using var refused = await _admin.SendAsync(patch);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await SetEgressModeAsync(path, "maybe")).Status);
        using var reader = _host.Client(ApplicationsApiHost.ReaderA, ApplicationsApiHost.TenantA);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetEgressModeAsync(path, "closed", reader)).Status);
        Assert.Equal("open", Text(await GetAsync(path), "egress"));
        var (status, body) = await SetEgressModeAsync(path, "closed");
        Assert.True(status == HttpStatusCode.OK, body.ToString());
        Assert.Equal("closed", Text(await GetAsync(path), "egress"));
    }

    [Fact]
    public async Task Egress_a_deployment_carries_the_mode_and_a_closed_application_asks_for_the_list_with_its_sign_in_host()
    {
        _ = await SetSettingAsync("Applications.Egress.Default", "closed");
        _host.Configure("Authentication:Authority", "https://idp.example.com");
        var path = await ApplicationAsync("tickets");
        _ = await DeployAsync(path);
        await DoneAsync(await NextAsync(TaskKinds.Build), Built());
        var deploy = await NextAsync(TaskKinds.Deploy);
        Assert.Equal("closed", Text(deploy.GetProperty("instructions"), "egress"));
        await DoneAsync(deploy, Ran());
        var egress = await NextEgressAsync();
        Assert.Equal(["idp.example.com"], Strings(egress.GetProperty("instructions").GetProperty("hosts")));
        await DoneAsync(egress);

        // The installation's list is added to, and checked before anything is stored.
        var refused = await SendAsync(_admin, HttpMethod.Put, "/api/v1/egress/allowed-hosts", new { hosts = OneBad });
        Assert.Equal(HttpStatusCode.BadRequest, refused.Status);
        Assert.DoesNotContain((await GetAsync("/api/v1/egress")).GetProperty("hosts").EnumerateArray(), static h => h.GetProperty("forApplication").ValueKind == JsonValueKind.Null);
        var stored = await SendAsync(_admin, HttpMethod.Put, "/api/v1/egress/allowed-hosts", new { hosts = TwoGood });
        Assert.Equal(HttpStatusCode.OK, stored.Status);
        Assert.Equal(AllThree, stored.Body.GetProperty("hosts").EnumerateArray().Select(static h => h.GetProperty("host").GetString()!).ToArray());
        var again = await NextEgressAsync();
        Assert.Equal(AllThree, Strings(again.GetProperty("instructions").GetProperty("hosts")));
    }

    [Fact]
    public async Task Egress_an_authority_that_an_application_names_itself_is_not_put_on_the_list()
    {
        _ = await SetSettingAsync("Applications.Egress.Default", "closed");
        _host.Configure("Authentication:Authority", "https://idp.example.com");
        var path = await ApplicationAsync("tickets");

        // Its own setting says another host than the installation's issuer.
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(_admin, HttpMethod.Get, path + "/settings")).Status);
        var settings = (await GetAsync(path + "/settings")).GetProperty("items").EnumerateArray().First(static s => s.GetProperty("name").GetString() == "AUTHENTICATION_AUTHORITY");
        using var patch = new HttpRequestMessage(HttpMethod.Patch, new Uri(path + "/settings/" + settings.GetProperty("id").GetString(), UriKind.Relative)) { Content = ApplicationsApiHost.Json(new { value = "https://evil.example.net" }, "application/merge-patch+json") };
        patch.Headers.TryAddWithoutValidation("If-Match", $"\"{settings.GetProperty("version").GetString()}\"");
        using (var changed = await _admin.SendAsync(patch))
        {
            Assert.True(changed.IsSuccessStatusCode, await changed.Content.ReadAsStringAsync());
        }

        _ = await DeployAsync(path);
        await DoneAsync(await NextAsync(TaskKinds.Build), Built());
        await DoneAsync(await NextAsync(TaskKinds.Deploy), Ran());
        var egress = await NextEgressAsync();
        Assert.Empty(egress.GetProperty("instructions").GetProperty("hosts").EnumerateArray());
    }

    [Fact]
    public async Task Egress_the_list_is_kept_when_no_closed_application_runs_and_no_task_is_asked_for()
    {
        var stored = await SendAsync(_admin, HttpMethod.Put, "/api/v1/egress/allowed-hosts", new { hosts = TwoGood });
        Assert.Equal(HttpStatusCode.OK, stored.Status);
        Assert.Equal(["a.example.com", "b.example.com"], (await GetAsync("/api/v1/egress")).GetProperty("hosts").EnumerateArray().Select(static h => h.GetProperty("host").GetString()!).ToArray());
        await NothingElseAsync();
    }

    [Fact]
    public async Task Egress_an_open_application_asks_for_no_list_and_its_deployment_says_open()
    {
        var path = await ApplicationAsync("tickets");
        _ = await DeployAsync(path);
        await DoneAsync(await NextAsync(TaskKinds.Build), Built());
        var deploy = await NextAsync(TaskKinds.Deploy);
        Assert.Equal("open", Text(deploy.GetProperty("instructions"), "egress"));
        await DoneAsync(deploy, Ran());
        await NothingElseAsync();
    }

    // Nothing is left to claim but the proxy's routing, which is finished on the way (see NextAsync).
    private async Task NothingElseAsync()
    {
        var task = await ClaimAsync();
        while (task is { } routing && routing.GetProperty("kind").GetString() == TaskKinds.Routing)
        {
            await DoneAsync(routing);
            task = await ClaimAsync();
        }

        Assert.Null(task);
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> BeatAsync(JsonElement task, string? step = null)
        => SendAsync(_operator, HttpMethod.Post, $"{OperatorEndpoints.Root}/tasks/{task.GetProperty("taskId").GetString()}/heartbeat", new { claimToken = task.GetProperty("claimToken").GetString(), step });

    private Task<(HttpStatusCode Status, JsonElement Body)> ReportAsync(JsonElement task, string outcome, object? result = null, string? failureCode = null, string? logTail = null)
        => SendAsync(_operator, HttpMethod.Post, $"{OperatorEndpoints.Root}/tasks/{task.GetProperty("taskId").GetString()}/result", new { claimToken = task.GetProperty("claimToken").GetString(), outcome, failureCode, logTail, result });

    private async Task DoneAsync(JsonElement task, object? result = null) => Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(task, "Succeeded", result)).Status);

    private static object Built(bool web = false) => new { hostImageDigest = Digest, webImageDigest = web ? Digest : null };

    private static object Ran(string migration = Migration) => new { migrationsApplied = true, latestMigration = migration, interruptionMilliseconds = 900 };

    // Builds and runs what was asked for last.
    private async Task RunAsync(bool web = false)
    {
        await DoneAsync(await NextAsync(TaskKinds.Build), Built(web));
        await DoneAsync(await NextAsync(TaskKinds.Deploy), Ran());
    }

    private static string Text(JsonElement element, string name) => element.GetProperty(name).ToString();

    private Task<JsonElement> DeploymentAsync(string path, JsonElement deployment) => GetAsync($"{path}/deployments/{Text(deployment, "id")}");

    private async Task<string> StateAsync(string path, JsonElement deployment) => Text(await DeploymentAsync(path, deployment), "state");

    private Task<int> EndLostAsync() => _host.InTenantAsync(ApplicationsApiHost.TenantA, static services => services.GetRequiredService<IOperatorDispatcher>().EndLostAsync(default));

    private Task<int> CleanAsync() => _host.InTenantAsync(ApplicationsApiHost.TenantA, static async services =>
    {
        await services.GetRequiredService<ICleanUp>().RunAsync(default);
        return 0;
    });

    private async Task<List<string>> ColumnAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_host.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var values = new List<string>();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetValue(0).ToString()!);
        }

        return values;
    }

    private static void Refused(HttpStatusCode status, string code, (HttpStatusCode Status, JsonElement Body) answer)
        => Assert.Equal((status, code), (answer.Status, answer.Body.GetProperty("code").GetString()));

    [Fact]
    public async Task D1_D6_D9_D10_an_upload_is_built_deployed_and_can_be_followed()
    {
        var path = await ApplicationAsync("tickets");
        var deployment = await DeployAsync(path);
        Assert.Equal(("Waiting", "1", "Deploy"), (Text(deployment, "state"), Text(deployment, "release"), Text(deployment, "reason")));

        var build = await NextAsync(TaskKinds.Build);
        var instructions = build.GetProperty("instructions");
        Assert.Equal(("tickets", "1"), (Text(instructions, "application"), Text(instructions, "release")));
        Assert.Equal(JsonValueKind.Null, instructions.GetProperty("web").ValueKind);
        var building = await DeploymentAsync(path, deployment);
        Assert.Equal(("Running", "Build"), (Text(building, "state"), Text(building, "step")));
        await DoneAsync(build, Built());

        var run = await NextAsync(TaskKinds.Deploy);
        Assert.Equal(Digest, Text(run.GetProperty("instructions"), "hostImageDigest"));
        Assert.Equal(JsonValueKind.Null, run.GetProperty("instructions").GetProperty("previousRelease").ValueKind);
        foreach (var step in new[] { "Backup", "Migrate", "Start", "Confirm" })
        {
            var (status, answer) = await BeatAsync(run, step);
            Assert.Equal((HttpStatusCode.OK, false), (status, answer.GetProperty("cancelRequested").GetBoolean()));
            Assert.Equal(step, Text(await DeploymentAsync(path, deployment), "step"));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(run, "Succeeded", Ran(), logTail: "it runs")).Status);
        var done = await DeploymentAsync(path, deployment);
        Assert.Equal(("Succeeded", "it runs", "900", "True"), (Text(done, "state"), Text(done, "logTail"), Text(done, "interruptionMilliseconds"), Text(done, "migrationsApplied")));
        Assert.NotEqual(JsonValueKind.Null, done.GetProperty("finishedAt").ValueKind);
        Assert.Equal(["Build", "Backup", "Migrate", "Start", "Confirm"], done.GetProperty("steps").EnumerateArray().Select(static s => Text(s, "step")));
        Assert.All(done.GetProperty("steps").EnumerateArray(), static s => Assert.NotEqual(JsonValueKind.Null, s.GetProperty("finishedAt").ValueKind));

        var release = await GetAsync($"{path}/releases/{Text(done, "releaseId")}");
        Assert.Equal(("Built", Migration), (Text(release, "state"), Text(release, "latestMigration")));
        await NothingElseAsync();

        // A list shows no log.
        var listed = Assert.Single((await GetAsync(path + "/deployments")).GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("logTail").ValueKind);
        Assert.Equal(
            ["applications.application.created", "applications.deployment.started", "applications.release.built", "applications.deployment.succeeded"],
            await ColumnAsync("""select "Type" from eolent_outbox where "Type" not like 'audit.%' order by "CreatedAt", "Id" """));
    }

    [Fact]
    public async Task T4_two_operators_never_get_the_same_task()
    {
        const int applications = 6;
        for (var i = 0; i < applications; i++)
        {
            await DeployAsync(await ApplicationAsync("app-" + i));
        }

        // Each of the builds exactly once, however the claims meet.
        var claimed = new List<string>();
        for (var round = 0; round < 20 && claimed.Count < applications; round++)
        {
            var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => ClaimAsync())));
            claimed.AddRange(answers.OfType<JsonElement>().Select(static t => Text(t, "taskId")));
        }

        Assert.Equal(applications, claimed.Count);
        Assert.Equal(applications, claimed.Distinct().Count());
        Assert.Equal(applications.ToString(System.Globalization.CultureInfo.InvariantCulture), Assert.Single(await ColumnAsync("select count(*) from applications_tasks where \"State\" = 'Running'")));
    }

    [Fact]
    public async Task T2_one_task_of_an_application_runs_at_a_time_in_the_order_of_the_requests()
    {
        var path = await ApplicationAsync("tickets");
        await DeployAsync(path);
        await RunAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(path + "/actions/stop")).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(path + "/actions/start")).Status);
        Assert.Null(await ClaimAsync("another-server"));

        var stop = await NextAsync(TaskKinds.Stop);
        await NothingElseAsync();

        // Another application is not held up.
        await DeployAsync(await ApplicationAsync("other"));
        await NextAsync(TaskKinds.Build);
        await DoneAsync(stop);
        await NextAsync(TaskKinds.Start);
    }

    [Fact]
    public async Task T3_R2_a_failed_build_fails_the_deployment_and_touches_nothing_that_runs()
    {
        var path = await ApplicationAsync("tickets");
        await DeployAsync(path);
        await RunAsync();
        var before = await GetAsync(path);
        var second = await DeployAsync(path, "two");
        var build = await NextAsync(TaskKinds.Build);
        Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(build, "Failed", failureCode: "Operator.Build.CompilationFailed", logTail: "CS1002: ; expected")).Status);

        var failed = await DeploymentAsync(path, second);
        Assert.Equal(("Failed", "Operator.Build.CompilationFailed", "CS1002: ; expected"), (Text(failed, "state"), Text(failed, "failureCode"), Text(failed, "logTail")));
        await NothingElseAsync();
        Assert.Equal(Text(before, "observedState"), Text(await GetAsync(path), "observedState"));
        Assert.Equal("1", Assert.Single(await ColumnAsync("""select r."Number" from applications_applications a join applications_releases r on r."Id" = a."CurrentReleaseId" """)));
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(path + "/deployments", new { releaseId = Text(failed, "releaseId") })).Status);
    }

    [Fact]
    public async Task T5_a_silent_task_is_lost_and_its_late_result_is_refused()
    {
        var path = await ApplicationAsync("tickets");
        var deployment = await DeployAsync(path);
        await DoneAsync(await NextAsync(TaskKinds.Build), Built());
        var run = await NextAsync(TaskKinds.Deploy);

        _host.Clock.Advance(TimeSpan.FromSeconds(110));
        Assert.Equal(0, await EndLostAsync());
        Assert.Equal(HttpStatusCode.OK, (await BeatAsync(run)).Status);
        _host.Clock.Advance(TimeSpan.FromSeconds(110));
        Assert.Equal(0, await EndLostAsync());
        _host.Clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(1, await EndLostAsync());

        var lost = await DeploymentAsync(path, deployment);
        Assert.Equal(("Lost", JsonValueKind.Null), (Text(lost, "state"), lost.GetProperty("failureCode").ValueKind));
        Refused(HttpStatusCode.Conflict, "Applications.Tasks.Ended", await ReportAsync(run, "Succeeded", Ran()));
        Refused(HttpStatusCode.Conflict, "Applications.Tasks.Ended", await BeatAsync(run));
        Assert.Equal("Lost", await StateAsync(path, deployment));

        // The release is still there: the next request is how it goes on (T6).
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(path + "/deployments", new { releaseId = Text(lost, "releaseId") })).Status);
        await DoneAsync(await NextAsync(TaskKinds.Deploy), Ran());
    }

    [Fact]
    public async Task T5_a_result_and_the_end_as_lost_at_once_leave_one_of_the_two()
    {
        for (var i = 0; i < 10; i++)
        {
            var path = await ApplicationAsync("app-" + i);
            var deployment = await DeployAsync(path);
            var build = await NextAsync(TaskKinds.Build);
            _host.Clock.Advance(TimeSpan.FromMinutes(3));
            var lost = Task.Run(EndLostAsync);
            var report = Task.Run(() => ReportAsync(build, "Succeeded", Built()));
            await Task.WhenAll(lost, report);
            var accepted = (await report).Status == HttpStatusCode.NoContent;
            Assert.Equal(accepted ? 0 : 1, await lost);
            if (!accepted)
            {
                Refused(HttpStatusCode.Conflict, "Applications.Tasks.Ended", await report);
            }

            Assert.Equal(accepted ? "Built" : "Failed", Text(await GetAsync($"{path}/releases/{Text(deployment, "releaseId")}"), "state"));
            Assert.Equal(accepted ? "Running" : "Failed", await StateAsync(path, deployment));
            if (accepted)
            {
                await DoneAsync(await NextAsync(TaskKinds.Deploy), Ran());
            }
        }
    }

    [Fact]
    public async Task T5_the_same_result_again_is_accepted_and_another_one_is_not()
    {
        var path = await ApplicationAsync("tickets");
        await DeployAsync(path);
        var build = await NextAsync(TaskKinds.Build);
        await DoneAsync(build, Built());
        await DoneAsync(build, Built());
        Refused(HttpStatusCode.Conflict, "Applications.Tasks.Ended", await ReportAsync(build, "Failed", failureCode: "Operator.Build.Failed"));
        Assert.Single(await ColumnAsync("""select "Id" from eolent_outbox where "Type" = 'applications.release.built' """));

        var run = await NextAsync(TaskKinds.Deploy);
        using var forged = JsonDocument.Parse($$"""{ "taskId": "{{Text(run, "taskId")}}", "claimToken": "{{Text(build, "claimToken")}}" }""");
        Refused(HttpStatusCode.Conflict, "Applications.Tasks.Ended", await ReportAsync(forged.RootElement, "Succeeded", Ran()));
        using var unknown = JsonDocument.Parse($$"""{ "taskId": "{{Guid.NewGuid()}}", "claimToken": "{{Text(run, "claimToken")}}" }""");
        Assert.Equal(HttpStatusCode.NotFound, (await BeatAsync(unknown.RootElement)).Status);
    }

    [Fact]
    public async Task T5_a_result_that_makes_no_sense_is_refused_and_the_task_goes_on()
    {
        var path = await ApplicationAsync("tickets");
        await DeployAsync(path);
        var build = await NextAsync(TaskKinds.Build);
        foreach (var (outcome, result, code) in new (string, object?, string?)[]
        {
            ("Succeeded", null, null),
            ("Succeeded", new { hostImageDigest = "latest" }, null),
            ("Succeeded", new { hostImageDigest = Digest, webImageDigest = Digest }, null),
            ("Succeeded", new { hostImageDigest = 5 }, null),
            ("Succeeded", Built(), "Operator.Build.Failed"),
            ("Failed", null, null),
            ("Failed", null, "password=hunter2"),
            ("Cancelled", null, null),
            ("Lost", null, null),
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await ReportAsync(build, outcome, result, code)).Status);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await BeatAsync(build, "Coffee")).Status);
        await DoneAsync(build, Built());
    }

    [Fact]
    public async Task T7_only_the_operator_is_let_in()
    {
        foreach (var credential in new[] { null, string.Empty, "wrong", ApplicationsApiHost.OperatorCredential + "x" })
        {
            using var stranger = _host.Operator(credential);
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(stranger, HttpMethod.Post, OperatorEndpoints.Root + "/tasks/claim", new { server = "main" })).Status);
        }

        // The token of an administrator opens nothing here, and the credential nothing there.
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(OperatorEndpoints.Root + "/tasks/claim", new { server = "main" })).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(_operator, HttpMethod.Get, "/api/v1/applications")).Status);
    }

    [Fact]
    public async Task D2_a_newer_request_replaces_the_one_that_waits()
    {
        var path = await ApplicationAsync("tickets");
        var first = await DeployAsync(path, "one");
        var build = await NextAsync(TaskKinds.Build);
        var second = await DeployAsync(path, "two");
        var third = await DeployAsync(path, "three");
        Assert.Equal(("Running", "Superseded", "Waiting"), (await StateAsync(path, first), await StateAsync(path, second), await StateAsync(path, third)));
        Assert.Equal("Cancelled", Text(await GetAsync($"{path}/releases/{Text(second, "releaseId")}"), "state"));

        await DoneAsync(build, Built());
        await DoneAsync(await NextAsync(TaskKinds.Deploy), Ran());
        var next = await NextAsync(TaskKinds.Build);
        Assert.Equal("3", Text(next.GetProperty("instructions"), "release"));
        await DoneAsync(next, Built());
        Assert.Equal("1", Text((await NextAsync(TaskKinds.Deploy)).GetProperty("instructions"), "previousRelease"));
    }

    [Fact]
    public async Task D2_many_requests_at_once_leave_one_that_waits()
    {
        var path = await ApplicationAsync("tickets");
        var upload = await UploadAsync(path, "one");
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => PostAsync(path + "/deployments", new { uploadId = upload }))));
        Assert.All(answers, static a => Assert.True(a.Status == HttpStatusCode.Created || Text(a.Body, "code") == "Applications.Applications.Busy", a.Body.ToString()));
        Assert.Contains(answers, static a => a.Status == HttpStatusCode.Created);
        Assert.Single(await ColumnAsync("""select "Id" from applications_deployments where "State" = 'Waiting'"""));
        Assert.Equal(2, (await ColumnAsync("""select "Id" from applications_tasks where "State" = 'Queued'""")).Count);
    }

    [Fact]
    public async Task D8_a_deployment_is_cancelled_until_the_operator_begins_to_deploy()
    {
        var path = await ApplicationAsync("tickets");
        var waiting = await DeployAsync(path, "one");
        var (status, body) = await PostAsync($"{path}/deployments/{Text(waiting, "id")}/actions/cancel");
        Assert.Equal((HttpStatusCode.OK, "Cancelled"), (status, Text(body, "state")));
        await NothingElseAsync();

        var building = await DeployAsync(path, "two");
        var build = await NextAsync(TaskKinds.Build);
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync($"{path}/deployments/{Text(building, "id")}/actions/cancel")).Status);
        Assert.True((await BeatAsync(build)).Body.GetProperty("cancelRequested").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(build, "Cancelled")).Status);
        Assert.Equal("Cancelled", await StateAsync(path, building));
        await NothingElseAsync();

        // The build was faster than the request: its images stay, but nothing is started.
        var late = await DeployAsync(path, "three");
        build = await NextAsync(TaskKinds.Build);
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync($"{path}/deployments/{Text(late, "id")}/actions/cancel")).Status);
        await DoneAsync(build, Built());
        Assert.Equal("Cancelled", await StateAsync(path, late));
        await NothingElseAsync();

        // Built, and not deployed yet: nothing that runs has changed.
        var between = await DeployAsync(path, "between");
        await DoneAsync(await NextAsync(TaskKinds.Build), Built());
        (status, body) = await PostAsync($"{path}/deployments/{Text(between, "id")}/actions/cancel");
        Assert.Equal((HttpStatusCode.OK, "Cancelled"), (status, Text(body, "state")));
        Assert.Equal("Built", Text(await GetAsync($"{path}/releases/{Text(between, "releaseId")}"), "state"));
        await NothingElseAsync();

        var running = await DeployAsync(path, "four");
        await DoneAsync(await NextAsync(TaskKinds.Build), Built());
        await NextAsync(TaskKinds.Deploy);
        Refused(HttpStatusCode.Conflict, "Applications.Deployments.NotCancellable", await PostAsync($"{path}/deployments/{Text(running, "id")}/actions/cancel"));
        Refused(HttpStatusCode.Conflict, "Applications.Deployments.NotCancellable", await PostAsync($"{path}/deployments/{Text(late, "id")}/actions/cancel"));
    }

    [Fact]
    public async Task C2_a_missing_setting_stops_a_deployment_before_it_begins()
    {
        var (_, created) = await PostAsync("/api/v1/applications", new { name = "Bare", slug = "bare" });
        var path = "/api/v1/applications/" + Text(created, "id");
        var upload = await UploadAsync(path, "one");
        var missing = (await GetAsync(path + "/configuration")).GetProperty("missing").EnumerateArray().Select(static m => m.GetString()!).ToList();
        Assert.NotEmpty(missing);
        var answer = await PostAsync(path + "/deployments", new { uploadId = upload });
        Refused(HttpStatusCode.Conflict, "Applications.Deployments.SettingsMissing", answer);
        Assert.Contains(missing[0], Text(answer.Body, "detail"), StringComparison.Ordinal);
        Assert.Empty(await ColumnAsync("""select "Id" from applications_tasks"""));
    }

    [Fact]
    public async Task D7_a_release_that_does_not_know_the_latest_migration_is_deployed_only_after_the_person_confirms()
    {
        var path = await ApplicationAsync("tickets");
        var first = await DeployAsync(path, "one");
        await DoneAsync(await NextAsync(TaskKinds.Build), Built());
        await DoneAsync(await NextAsync(TaskKinds.Deploy), Ran());
        await DeployAsync(path, "two");
        await DoneAsync(await NextAsync(TaskKinds.Build), Built());
        await DoneAsync(await NextAsync(TaskKinds.Deploy), Ran("20261216090000_AddThing"));

        var refused = await PostAsync(path + "/deployments", new { releaseId = Text(first, "releaseId") });
        Refused(HttpStatusCode.Conflict, "Applications.Deployments.MigrationsNewer", refused);
        Assert.Contains("20261216090000_AddThing", Text(refused.Body, "detail"), StringComparison.Ordinal);
        await NothingElseAsync();

        var (status, back) = await PostAsync(path + "/deployments", new { releaseId = Text(first, "releaseId"), confirmMigrations = true });
        Assert.Equal((HttpStatusCode.Created, "Rollback", "True"), (status, Text(back, "reason"), Text(back, "migrationsConfirmedAdditive")));
        Assert.Equal("True", Text(await DeploymentAsync(path, back), "migrationsConfirmedAdditive"));
    }

    [Fact]
    public async Task U7_the_release_says_which_files_of_the_upload_were_not_used()
    {
        var path = await ApplicationAsync("tickets");
        await DeployAsync(path);
        await DoneAsync(await NextAsync(TaskKinds.Build), new { hostImageDigest = Digest, differedFiles = Differed });
        var release = (await GetAsync(path + "/releases")).GetProperty("items").EnumerateArray().Single();
        Assert.Equal(Differed, release.GetProperty("differedFiles").EnumerateArray().Select(static f => f.GetString()!).ToArray());
    }

    [Fact]
    public async Task R3_an_older_release_is_deployed_again_without_a_build()
    {
        var path = await ApplicationAsync("tickets");
        var first = await DeployAsync(path, "one");
        await RunAsync();
        await DeployAsync(path, "two");
        await RunAsync();

        var (status, back) = await PostAsync(path + "/deployments", new { releaseId = Text(first, "releaseId") });
        Assert.Equal((HttpStatusCode.Created, "Rollback", "1"), (status, Text(back, "reason"), Text(back, "release")));
        var run = await NextAsync(TaskKinds.Deploy);
        Assert.Equal("2", Text(run.GetProperty("instructions"), "previousRelease"));
        await DoneAsync(run, Ran());
        var (_, again) = await PostAsync(path + "/deployments", new { releaseId = Text(first, "releaseId") });
        Assert.Equal("Settings", Text(again, "reason"));
    }

    [Fact]
    public async Task C6_a_web_project_is_built_again_when_its_settings_changed()
    {
        var path = await ApplicationAsync("tickets");
        var first = await DeployAsync(path, web: true);
        var build = await NextAsync(TaskKinds.Build);
        Assert.Equal("https://idp.example.com", Text(build.GetProperty("instructions").GetProperty("web"), "authority"));
        await DoneAsync(build, Built(web: true));
        await DoneAsync(await NextAsync(TaskKinds.Deploy), Ran());

        var setting = (await GetAsync(path + "/settings")).GetProperty("items").EnumerateArray().First(static s => Text(s, "name") == "AUTHENTICATION_AUTHORITY");
        using var change = new HttpRequestMessage(HttpMethod.Patch, new Uri($"{path}/settings/{Text(setting, "id")}", UriKind.Relative))
        {
            Content = ApplicationsApiHost.Json(new { value = "https://new.example.com" }, "application/merge-patch+json"),
        };
        change.Headers.TryAddWithoutValidation("If-Match", $"\"{Text(setting, "version")}\"");
        using var changed = await _admin.SendAsync(change);
        Assert.True(changed.IsSuccessStatusCode, await changed.Content.ReadAsStringAsync());
        var (_, second) = await PostAsync(path + "/deployments", new { releaseId = Text(first, "releaseId") });
        Assert.Equal(("2", "Settings"), (Text(second, "release"), Text(second, "reason")));
        build = await NextAsync(TaskKinds.Build);
        Assert.Equal("https://new.example.com", Text(build.GetProperty("instructions").GetProperty("web"), "authority"));
    }

    [Fact]
    public async Task A5_an_application_is_removed_when_its_name_is_typed_again_and_its_short_name_is_free_when_the_removal_has_finished()
    {
        var path = await ApplicationAsync("tickets");
        await DeployAsync(path);
        await RunAsync();

        var wrong = await PostAsync(path + "/actions/remove", new { name = "ticket" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.Status);
        Assert.Equal("Running", Text((await GetAsync(path)), "wantedState"));

        var removed = await PostAsync(path + "/actions/remove", new { name = "tickets" });
        Assert.Equal(HttpStatusCode.Accepted, removed.Status);
        Assert.Equal("Removed", Text(removed.Body, "wantedState"));
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(path + "/actions/remove", new { name = "tickets" })).Status);

        // The name is not free before the task has finished, and nothing about the application changes any more.
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = "again", slug = "tickets" })).Status);
        Refused(HttpStatusCode.Conflict, "Applications.Applications.Removed", await PostAsync(path + "/actions/stop"));

        var task = await NextAsync(TaskKinds.Remove);
        Assert.Equal("tickets", Text(task.GetProperty("instructions"), "application"));
        await DoneAsync(task);
        await NothingElseAsync();
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = "again", slug = "tickets" })).Status);
    }

    [Fact]
    public async Task C5_the_removal_of_a_hosted_application_deletes_its_project_and_a_provider_that_did_not_answer_is_asked_again_by_the_upkeep()
    {
        _host.SignIn.Available = true;
        var first = await ApplicationAsync("tickets");
        var second = await ApplicationAsync("orders");
        Assert.Equal(2, _host.SignIn.Projects.Count);
        foreach (var path in new[] { first, second })
        {
            await DeployAsync(path);
            await RunAsync();
        }

        // The provider answers: the project goes with the application.
        await PostAsync(first + "/actions/remove", new { name = "tickets" });
        await DoneAsync(await NextAsync(TaskKinds.Remove));
        Assert.Single(_host.SignIn.Projects);
        Assert.Equal("orders", Text(await GetAsync(second), "slug"));
        Assert.Equal("None", Text(await GetAsync(first), "observedState"));

        // The provider does not answer: the application is removed all the same, its project stays, and the upkeep deletes it later.
        _host.SignIn.Down = true;
        await PostAsync(second + "/actions/remove", new { name = "orders" });
        await DoneAsync(await NextAsync(TaskKinds.Remove));
        Assert.Single(_host.SignIn.Projects);
        _host.SignIn.Down = false;
        await _host.InTenantAsync(ApplicationsApiHost.TenantA, async services =>
        {
            _ = await services.GetRequiredService<SignInUpkeep>().RunAsync(default);
            return 0;
        });
        Assert.Empty(_host.SignIn.Projects);
    }

    [Fact]
    public async Task A5_a_removal_that_failed_is_asked_for_again_by_the_same_request()
    {
        var path = await ApplicationAsync("tickets");
        await DeployAsync(path);
        await RunAsync();
        await PostAsync(path + "/actions/remove", new { name = "tickets" });
        Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(await NextAsync(TaskKinds.Remove), "Failed", failureCode: "Operator.Engine.Failed")).Status);
        await NothingElseAsync();

        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(path + "/actions/remove", new { name = "tickets" })).Status);
        await DoneAsync(await NextAsync(TaskKinds.Remove));
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(_admin, HttpMethod.Post, "/api/v1/applications", new { name = "again", slug = "tickets" })).Status);
    }

    [Fact]
    public async Task A4_an_application_is_stopped_and_started_and_the_tasks_show_it()
    {
        var path = await ApplicationAsync("tickets");
        Refused(HttpStatusCode.Conflict, "Applications.Applications.NothingDeployed", await PostAsync(path + "/actions/stop"));
        await DeployAsync(path);
        await RunAsync();

        Assert.Equal("Stopped", Text((await PostAsync(path + "/actions/stop")).Body, "wantedState"));
        await PostAsync(path + "/actions/stop");
        await DoneAsync(await NextAsync(TaskKinds.Stop));
        await NothingElseAsync();
        Assert.Equal("Running", Text((await PostAsync(path + "/actions/start")).Body, "wantedState"));
        Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(await NextAsync(TaskKinds.Start), "Failed", failureCode: "Operator.Start.NotHealthy")).Status);

        var tasks = (await GetAsync(path + "/tasks")).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([TaskKinds.Start, TaskKinds.Stop, TaskKinds.Deploy, TaskKinds.Build], tasks.Select(static t => Text(t, "kind")).Where(static k => k != TaskKinds.Routing));
        Assert.Equal(("Failed", "Operator.Start.NotHealthy"), (Text(tasks[0], "state"), Text(tasks[0], "failureCode")));
    }

    [Fact]
    public async Task C3_L2_a_secret_is_in_the_instructions_and_nowhere_else()
    {
        const string secret = "s3cret-value-with-\"quotes\"";
        var path = await ApplicationAsync("tickets");
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(path + "/secrets", new { name = "Smtp__Password", value = secret })).Status);
        var deployment = await DeployAsync(path);
        var build = await NextAsync(TaskKinds.Build);
        Assert.DoesNotContain("s3cret", build.ToString(), StringComparison.Ordinal);
        await DoneAsync(build, Built());

        var run = await NextAsync(TaskKinds.Deploy);
        Assert.Equal(secret, Text(run.GetProperty("instructions").GetProperty("secrets"), "Smtp__Password"));
        var log = new StringBuilder().Append('x', 70_000).Append("\0 connecting with ").Append(secret).Append(" failed").ToString();
        Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(run, "Failed", failureCode: "Operator.Start.NotHealthy", logTail: log)).Status);
        var kept = Text(await DeploymentAsync(path, deployment), "logTail");
        Assert.EndsWith(" connecting with [Smtp__Password] failed", kept, StringComparison.Ordinal);
        Assert.Equal(64_000, kept.Length);

        foreach (var table in await ColumnAsync("select quote_ident(table_name) from information_schema.tables where table_schema = 'public'"))
        {
            Assert.DoesNotContain(await ColumnAsync($"select t::text from {table} t"), static row => row.Contains("s3cret", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task R4_U6_old_releases_unused_uploads_and_stray_files_are_given_up()
    {
        var path = await ApplicationAsync("tickets");
        var deployments = new List<JsonElement>();
        for (var i = 0; i < 8; i++)
        {
            deployments.Add(await DeployAsync(path, "number " + i));
            await RunAsync();
        }

        // Back to the first one: it and the eighth stay whatever their number.
        await PostAsync(path + "/deployments", new { releaseId = Text(deployments[0], "releaseId") });
        await DoneAsync(await NextAsync(TaskKinds.Deploy), Ran());
        var unused = await UploadAsync(path, "never deployed");
        var stray = Path.Combine(_host.Uploads, Guid.NewGuid().ToString("N") + ".tar.gz");
        await File.WriteAllTextAsync(stray, "left by a crash");
        File.SetLastWriteTimeUtc(stray, _host.Clock.GetUtcNow().UtcDateTime.AddDays(-2));
        foreach (var file in Directory.GetFiles(_host.Uploads).Where(f => f != stray))
        {
            File.SetLastWriteTimeUtc(file, _host.Clock.GetUtcNow().UtcDateTime);
        }

        await CleanAsync();
        Assert.Equal(["Built", "Pruned", "Pruned", "Built", "Built", "Built", "Built", "Built"], await ColumnAsync("""select "State" from applications_releases order by "Number" """));
        Assert.Equal([1, 4, 5, 6, 7, 8], (await NextAsync(TaskKinds.Prune)).GetProperty("instructions").GetProperty("keepReleases").EnumerateArray().Select(static n => n.GetInt32()));
        Assert.False(File.Exists(stray));
        Assert.Equal(9, Directory.GetFiles(_host.Uploads).Length);

        _host.Clock.Advance(TimeSpan.FromDays(2));
        await CleanAsync();
        Assert.Equal(6, Directory.GetFiles(_host.Uploads).Length);
        Assert.NotEqual(JsonValueKind.Null, (await GetAsync($"{path}/uploads/{unused}")).GetProperty("deletedAt").ValueKind);
        Refused(HttpStatusCode.Conflict, "Applications.Deployments.SourceGone", await PostAsync(path + "/deployments", new { uploadId = unused }));
        Refused(HttpStatusCode.Conflict, "Applications.Deployments.ReleaseNotBuilt", await PostAsync(path + "/deployments", new { releaseId = Text(deployments[1], "releaseId") }));

        _host.Clock.Advance(TimeSpan.FromDays(31));
        await CleanAsync();
        Assert.Empty(await ColumnAsync("""select "Id" from applications_tasks where "FinishedAt" is not null"""));
        Assert.Equal(9, (await ColumnAsync("""select "Id" from applications_deployments""")).Count);
    }

    [Fact]
    public async Task R4_a_clean_up_that_did_not_succeed_is_requested_again()
    {
        var path = await ApplicationAsync("tickets");
        for (var i = 0; i < 7; i++)
        {
            await DeployAsync(path, "number " + i);
            await RunAsync();
        }

        await CleanAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await ReportAsync(await NextAsync(TaskKinds.Prune), "Failed", failureCode: "Operator.Images.NotDeleted")).Status);

        // No release is over the limit any more, and the images are still there. While one is queued, no second one is added.
        await CleanAsync();
        await CleanAsync();
        var again = await NextAsync(TaskKinds.Prune);
        Assert.Equal([3, 4, 5, 6, 7], again.GetProperty("instructions").GetProperty("keepReleases").EnumerateArray().Select(static n => n.GetInt32()));
        await NothingElseAsync();

        // Lost, and so long ago that the same run deletes its record.
        _host.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(1, await EndLostAsync());
        _host.Clock.Advance(TimeSpan.FromDays(31));
        await CleanAsync();
        await DoneAsync(await NextAsync(TaskKinds.Prune));

        await CleanAsync();
        await NothingElseAsync();
    }

    [Fact]
    public async Task R1_a_source_that_vanished_fails_the_deployment_and_not_the_queue()
    {
        var path = await ApplicationAsync("tickets");
        var deployment = await DeployAsync(path);
        foreach (var file in Directory.GetFiles(_host.Uploads))
        {
            File.Delete(file);
        }

        var other = await ApplicationAsync("other");
        await DeployAsync(other);
        Assert.Equal("other", Text((await NextAsync(TaskKinds.Build)).GetProperty("instructions"), "application"));
        var failed = await DeploymentAsync(path, deployment);
        Assert.Equal(("Failed", "Applications.Deployments.SourceGone"), (Text(failed, "state"), Text(failed, "failureCode")));
    }

    [Fact]
    public async Task X1_another_tenant_and_a_person_without_the_permission_get_nothing()
    {
        var path = await ApplicationAsync("tickets");
        var deployment = await DeployAsync(path);
        var one = $"{path}/deployments/{Text(deployment, "id")}";
        using var adminB = _host.Client(ApplicationsApiHost.AdminB, ApplicationsApiHost.TenantB);
        foreach (var read in new[] { path + "/deployments", path + "/releases", path + "/tasks", one, $"{path}/releases/{Text(deployment, "releaseId")}" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(adminB, HttpMethod.Get, read)).Status);
        }

        using var reader = _host.Client(ApplicationsApiHost.ReaderA, ApplicationsApiHost.TenantA);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(reader, HttpMethod.Get, one)).Status);
        foreach (var change in new[] { path + "/deployments", one + "/actions/cancel", path + "/actions/start", path + "/actions/stop" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(adminB, HttpMethod.Post, change, new { uploadId = Guid.NewGuid() })).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(reader, HttpMethod.Post, change, new { uploadId = Guid.NewGuid() })).Status);
        }

        // An upload or a release of another application is as good as none.
        var other = await ApplicationAsync("other");
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(other + "/deployments", new { uploadId = await UploadAsync(path, "two") })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(other + "/deployments", new { releaseId = Text(deployment, "releaseId") })).Status);

        // The operator serves both tenants, and each record stays in its own.
        var foreign = await ApplicationAsync("foreign", adminB);
        await DeployAsync(foreign, client: adminB);
        Assert.NotNull(await ClaimAsync());
        Assert.NotNull(await ClaimAsync());
        Assert.Equal(["1", "1"], await ColumnAsync("""select count(*) from applications_deployments where "State" = 'Running' group by "TenantId" """));
    }
}
