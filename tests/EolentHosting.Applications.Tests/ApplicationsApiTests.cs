using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Eolent.Kernel.Settings;
using EolentHosting.Applications.Api;
using EolentHosting.Applications.Application;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace EolentHosting.Applications.Tests;

/// <summary>The module over HTTP on PostgreSQL. Each test is named after the requirement of docs/prd/applications.md it checks.</summary>
[Collection("postgresql")]
public sealed class ApplicationsApiTests(PostgreSql database) : IAsyncLifetime
{
    private ApplicationsApiHost _host = null!;
    private HttpClient _admin = null!;

    public Task InitializeAsync()
    {
        _host = database.Host();
        _admin = _host.Client(ApplicationsApiHost.AdminA, ApplicationsApiHost.TenantA);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _admin.Dispose();
        await _host.DisposeAsync();
    }

    private static Uri At(string path) => new("/api/v1/applications" + path, UriKind.Relative);

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null, string? version = null, string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, At(path));
        if (body is not null)
        {
            request.Content = ApplicationsApiHost.Json(body);
        }

        if (version is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        using var response = await client.SendAsync(request);
        return (response.StatusCode, response.StatusCode == HttpStatusCode.NoContent ? default : await ApplicationsApiHost.ReadAsync(response));
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string path, object body, string? key = null) => SendAsync(_admin, HttpMethod.Post, path, body, idempotencyKey: key);

    private async Task<JsonElement> GetAsync(string path)
    {
        var (status, body) = await SendAsync(_admin, HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    private async Task<JsonElement> CreatedAsync(string path, object body)
    {
        var (status, created) = await PostAsync(path, body);
        Assert.True(status == HttpStatusCode.Created, created.ToString());
        return created;
    }

    private async Task<string> ApplicationAsync(string slug = "tickets", string signIn = "Oidc")
        => "/" + (await CreatedAsync(string.Empty, new { name = "Tickets", slug, signInMode = signIn })).GetProperty("id").GetString();

    private static string Text(JsonElement body, string name) => body.GetProperty(name).GetString()!;

    private static List<string> Names(JsonElement list, string property = "name") => [.. list.GetProperty("items").EnumerateArray().Select(i => Text(i, property))];

    private static void Refused(HttpStatusCode status, string code, (HttpStatusCode Status, JsonElement Body) answer)
    {
        Assert.Equal(status, answer.Status);
        Assert.Equal(code, Text(answer.Body, "code"));
    }

    private Task<int> SetOwnDomainsAsync(bool value) => _host.InTenantAsync(ApplicationsApiHost.TenantA, async services =>
    {
        await services.GetRequiredService<ISettings>().SetAsync(InstallationSettings.OwnDomains, SettingLevel.Tenant, value, new SettingContext(ApplicationsApiHost.TenantA, null));
        return 0;
    });

    private Task<int> SetRootDomainAsync(string value) => _host.InTenantAsync(ApplicationsApiHost.TenantA, async services =>
    {
        await services.GetRequiredService<ISettings>().SetAsync(InstallationSettings.RootDomain, SettingLevel.Tenant, value, new SettingContext(ApplicationsApiHost.TenantA, null));
        return 0;
    });

    private async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_host.Connection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task A1_A2_A3_A6_a_new_application_is_stopped_with_the_default_modes_and_limit()
    {
        var created = await CreatedAsync(string.Empty, new { name = "Tickets", slug = "tickets" });
        Assert.Equal(("Single", "Oidc", "Stopped", "None"), (Text(created, "tenancyMode"), Text(created, "signInMode"), Text(created, "wantedState"), Text(created, "observedState")));
        Assert.Equal(512, created.GetProperty("memoryMegabytes").GetInt32());
        Assert.False(created.GetProperty("hasUndeployedChanges").GetBoolean());
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (created.GetProperty("address").ValueKind, created.GetProperty("observedAt").ValueKind));
        Assert.Equal(1, await CountAsync("""select count(*) from eolent_outbox where "Type" = 'applications.application.created'"""));
    }

    [Theory]
    [InlineData("console")]
    [InlineData("Tickets")]
    [InlineData("")]
    public async Task A1_a_reserved_or_malformed_short_name_is_refused(string slug)
    {
        Refused(HttpStatusCode.BadRequest, "Eolent.Validation", await PostAsync(string.Empty, new { name = "Tickets", slug }));
        Assert.Empty(Names(await GetAsync(string.Empty)));
    }

    [Fact]
    public async Task A1_the_short_name_never_changes()
    {
        var path = await ApplicationAsync();
        var version = Text(await GetAsync(path), "version");
        Refused(HttpStatusCode.BadRequest, "Eolent.Validation", await SendAsync(_admin, HttpMethod.Patch, path, new { slug = "other" }, version));
        Assert.Equal("tickets", Text(await GetAsync(path), "slug"));
    }

    [Fact]
    public async Task X2_of_many_requests_for_one_short_name_exactly_one_succeeds()
    {
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostAsync(string.Empty, new { name = "Tickets", slug = "tickets" })));
        Assert.Single(answers, static a => a.Status == HttpStatusCode.Created);
        Assert.All(answers.Where(static a => a.Status != HttpStatusCode.Created), static a => Refused(HttpStatusCode.Conflict, ApplicationErrors.SlugTaken, a));
        Assert.Equal(1, await CountAsync("select count(*) from applications_secrets"));
    }

    [Fact]
    public async Task X1_creating_an_application_again_with_the_same_key_gives_the_first_answer()
    {
        var first = await PostAsync(string.Empty, new { name = "Tickets", slug = "tickets" }, "key-1");
        var again = await PostAsync(string.Empty, new { name = "Tickets", slug = "tickets" }, "key-1");
        Assert.Equal(HttpStatusCode.Created, again.Status);
        Assert.Equal(Text(first.Body, "id"), Text(again.Body, "id"));
    }

    [Fact]
    public async Task X1_a_change_needs_the_current_version()
    {
        var path = await ApplicationAsync();
        var version = Text(await GetAsync(path), "version");
        Assert.Equal((HttpStatusCode)428, (await SendAsync(_admin, HttpMethod.Patch, path, new { name = "New" })).Status);
        var changed = await SendAsync(_admin, HttpMethod.Patch, path, new { name = "New", memoryMegabytes = 1024 }, version);
        Assert.Equal(("New", 1024), (Text(changed.Body, "name"), changed.Body.GetProperty("memoryMegabytes").GetInt32()));
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await SendAsync(_admin, HttpMethod.Patch, path, new { name = "Newer" }, version)).Status);
    }

    [Theory]
    [InlineData(127)]
    [InlineData(16385)]
    public async Task A6_a_memory_limit_outside_the_range_is_refused(int memoryMegabytes)
        => Refused(HttpStatusCode.BadRequest, "Eolent.Validation", await PostAsync(string.Empty, new { name = "Tickets", slug = "tickets", memoryMegabytes }));

    [Fact]
    public async Task A2_C3_the_generated_secrets_follow_the_sign_in_mode()
    {
        var path = await ApplicationAsync();
        Assert.Equal(["POSTGRES_PASSWORD"], Names(await GetAsync(path + "/secrets")));
        var own = await SendAsync(_admin, HttpMethod.Patch, path, new { signInMode = "Own" }, Text(await GetAsync(path), "version"));
        Assert.Equal(HttpStatusCode.OK, own.Status);
        Assert.Equal(["POSTGRES_PASSWORD", "TOKENS_SIGNINGKEY"], Names(await GetAsync(path + "/secrets")));
        await SendAsync(_admin, HttpMethod.Patch, path, new { signInMode = "Oidc" }, Text(own.Body, "version"));
        Assert.Equal(["POSTGRES_PASSWORD"], Names(await GetAsync(path + "/secrets")));
    }

    [Fact]
    public async Task A2_the_modes_are_fixed_after_the_first_deployment_and_C5_a_later_change_waits_for_the_next()
    {
        var path = await ApplicationAsync();
        await CountAsync("""update applications_applications set "SettingsDeployedAt" = now() + interval '1 day' returning 1""");
        var application = await GetAsync(path);
        Assert.False(application.GetProperty("hasUndeployedChanges").GetBoolean());
        Refused(HttpStatusCode.Conflict, ApplicationErrors.ModesFixed, await SendAsync(_admin, HttpMethod.Patch, path, new { tenancyMode = "Multi" }, Text(application, "version")));
        await CountAsync("""update applications_applications set "SettingsDeployedAt" = "SettingsChangedAt" returning 1""");
        await CreatedAsync(path + "/settings", new { name = "Cnb__BaseAddress", value = "https://example.com" });
        Assert.True((await GetAsync(path)).GetProperty("hasUndeployedChanges").GetBoolean());
        Assert.True((await GetAsync(path + "/configuration")).GetProperty("hasUndeployedChanges").GetBoolean());
    }

    [Fact]
    public async Task C2_the_configuration_names_what_is_missing_and_shows_no_value()
    {
        var path = await ApplicationAsync();
        await CreatedAsync(path + "/settings", new { name = "authentication_authority", value = "https://idp.example.com" });
        var configuration = await GetAsync(path + "/configuration");
        Assert.Equal(["AUTHENTICATION_AUDIENCE", "WEB_CLIENT_ID", "WEB_SCOPE", "ADMINISTRATOR_EMAIL"], configuration.GetProperty("missing").EnumerateArray().Select(static m => m.GetString()!));
        Assert.DoesNotContain("idp.example.com", configuration.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task C1_a_setting_is_added_changed_and_cleared()
    {
        var path = await ApplicationAsync();
        var setting = await CreatedAsync(path + "/settings", new { name = "Cnb__BaseAddress", value = "a" });
        var one = path + "/settings/" + Text(setting, "id");
        Assert.Equal((HttpStatusCode)428, (await SendAsync(_admin, HttpMethod.Patch, one, new { value = "b" })).Status);
        var changed = await SendAsync(_admin, HttpMethod.Patch, one, new { value = "b" }, Text(setting, "version"));
        Assert.Equal("b", Text(changed.Body, "value"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await SendAsync(_admin, HttpMethod.Delete, one, version: Text(setting, "version"))).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(_admin, HttpMethod.Delete, one, version: Text(changed.Body, "version"))).Status);
        Assert.Empty(Names(await GetAsync(path + "/settings")));
    }

    [Fact]
    public async Task C1_C3_no_secret_value_is_in_an_answer_the_audit_log_an_event_or_any_column()
    {
        const string first = "plain-secret-one-8c1f", second = "plain-secret-two-77ab";
        var path = await ApplicationAsync(signIn: "Own");
        var answers = new List<string>();
        var secret = await CreatedAsync(path + "/secrets", new { name = "Mail__Password", value = first });
        answers.Add(secret.ToString());
        var changed = await SendAsync(_admin, HttpMethod.Patch, path + "/secrets/" + Text(secret, "id"), new { value = second }, Text(secret, "version"));
        answers.Add(changed.Body.ToString());
        answers.Add((await PostAsync(path + "/secrets", new { name = "Mail__Password", value = first })).Body.ToString());
        answers.Add((await PostAsync(path + "/secrets", new { name = "bad name", value = first })).Body.ToString());
        foreach (var read in new[] { string.Empty, path, path + "/secrets", path + "/settings", path + "/configuration" })
        {
            answers.Add((await GetAsync(read)).ToString());
        }

        var plain = await _host.InTenantAsync(ApplicationsApiHost.TenantA, async services =>
        {
            var reader = services.GetRequiredService<RecordSecret>();
            var rows = await services.GetRequiredService<IApplicationPartsStore>().SecretsAsync(Guid.Parse(path[1..]), default);
            return rows.ToDictionary(static r => r.Name, r => reader.Reveal(ApplicationSecrets.Value, r.Id, r.ValueSecret)!);
        });
        Assert.Equal(second, plain["Mail__Password"]);
        Assert.Equal(64, plain["POSTGRES_PASSWORD"].Length);
        Assert.NotEqual(plain["POSTGRES_PASSWORD"], plain["TOKENS_SIGNINGKEY"]);

        // Every row of every table as text, the audit log and the outbox among them. The log must have the change, only not the value.
        await using var connection = new NpgsqlConnection(_host.Connection);
        await connection.OpenAsync();
        var tables = new List<string>();
        await using (var command = new NpgsqlCommand("select table_name from information_schema.tables where table_schema = 'public'", connection))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                tables.Add(reader.GetString(0));
            }
        }

        var stored = new List<string>();
        foreach (var table in tables)
        {
            await using var command = new NpgsqlCommand($"select t::text from \"{table}\" t", connection);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                stored.Add(reader.GetString(0));
            }
        }

        Assert.Contains(stored, static row => row.Contains("redacted", StringComparison.OrdinalIgnoreCase));
        foreach (var value in plain.Values.Append(first))
        {
            Assert.DoesNotContain(answers, a => a.Contains(value, StringComparison.Ordinal));
            Assert.DoesNotContain(stored, s => s.Contains(value, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task C3_C4_a_value_of_the_system_is_neither_set_changed_nor_cleared_by_hand()
    {
        var path = await ApplicationAsync();
        foreach (var kind in new[] { "/settings", "/secrets" })
        {
            Refused(HttpStatusCode.Conflict, ApplicationErrors.Reserved, await PostAsync(path + kind, new { name = "POSTGRES_PASSWORD", value = "x" }));
            Refused(HttpStatusCode.Conflict, ApplicationErrors.Reserved, await PostAsync(path + kind, new { name = "app_connection", value = "x" }));
        }

        var generated = (await GetAsync(path + "/secrets")).GetProperty("items")[0];
        Assert.True(generated.GetProperty("generated").GetBoolean());
        var one = path + "/secrets/" + Text(generated, "id");
        Refused(HttpStatusCode.Conflict, ApplicationErrors.Reserved, await SendAsync(_admin, HttpMethod.Patch, one, new { value = "x" }, Text(generated, "version")));
        Refused(HttpStatusCode.Conflict, ApplicationErrors.Reserved, await SendAsync(_admin, HttpMethod.Delete, one, version: Text(generated, "version")));
    }

    [Theory]
    [InlineData("Oidc")]
    [InlineData("Own")]
    public async Task C1_a_setting_that_any_mode_requires_is_never_a_secret_because_the_modes_can_still_change(string signIn)
        => Refused(HttpStatusCode.BadRequest, "Eolent.Validation", await PostAsync(await ApplicationAsync(signIn: signIn) + "/secrets", new { name = "WEB_CLIENT_ID", value = "x" }));

    [Fact]
    public async Task X1_two_values_changed_or_cleared_at_once_are_saved_or_can_be_repeated()
    {
        var path = await ApplicationAsync();
        var busy = 0;
        for (var i = 0; i < 100 && busy < 3; i++)
        {
            var setting = await CreatedAsync(path + "/settings", new { name = "S__" + i, value = "x" });
            var secret = await CreatedAsync(path + "/secrets", new { name = "T__" + i, value = "x" });
            var answers = await Task.WhenAll(
                SendAsync(_admin, HttpMethod.Patch, path + "/settings/" + Text(setting, "id"), new { value = "y" }, Text(setting, "version")),
                SendAsync(_admin, HttpMethod.Delete, path + "/secrets/" + Text(secret, "id"), version: Text(secret, "version")));
            var refused = answers.Where(static a => a.Status is not (HttpStatusCode.OK or HttpStatusCode.NoContent)).ToList();
            Assert.True(refused.Count < 2);
            Assert.All(refused, static a => Refused(HttpStatusCode.Conflict, ApplicationErrors.Busy, a));
            busy += refused.Count;
        }

        Assert.True(busy > 0, "No two changes met; the test did not check anything.");
    }

    [Fact]
    public async Task C1_one_name_is_never_both_a_setting_and_a_secret_also_when_both_come_at_once()
    {
        var path = await ApplicationAsync();
        await CreatedAsync(path + "/settings", new { name = "Mail__User", value = "x" });
        Refused(HttpStatusCode.Conflict, ApplicationErrors.NameTaken, await PostAsync(path + "/secrets", new { name = "MAIL__USER", value = "x" }));

        for (var i = 0; i < 10; i++)
        {
            var name = "Race__" + i;
            var answers = await Task.WhenAll(PostAsync(path + "/settings", new { name, value = "x" }), PostAsync(path + "/secrets", new { name, value = "x" }));
            Assert.Single(answers, static a => a.Status == HttpStatusCode.Created);
            Assert.Contains(Text(answers.Single(static a => a.Status != HttpStatusCode.Created).Body, "code"), new[] { ApplicationErrors.NameTaken, ApplicationErrors.Busy });
        }
    }

    [Fact]
    public async Task N1_with_a_root_domain_every_application_has_an_address_under_it()
    {
        var path = await ApplicationAsync();
        await SetRootDomainAsync("Apps.Example.com");
        Assert.Equal("https://tickets.apps.example.com", Text(await GetAsync(path), "address"));
        Refused(HttpStatusCode.Conflict, ApplicationErrors.DomainUnderRoot, await PostAsync(path + "/domains", new { hostName = "other.apps.example.com" }));
        await SetRootDomainAsync("not a domain");
        Assert.Equal(JsonValueKind.Null, (await GetAsync(path)).GetProperty("address").ValueKind);
    }

    [Fact]
    public async Task K1_the_command_line_reads_its_configuration_without_a_token_once_the_installation_has_set_its_client()
    {
        var anonymous = _host.Anonymous();
        _host.Configure(CliConfigurationEndpoint.ClientIdKey, null);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(CliConfigurationEndpoint.Path)).StatusCode);

        _host.Configure("Authentication:Authority", "https://login.example.test/tenant/v2.0");
        _host.Configure("Authentication:Audience", "api-audience");
        _host.Configure(CliConfigurationEndpoint.ClientIdKey, "the-cli-client");
        var answer = await anonymous.GetAsync(CliConfigurationEndpoint.Path);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var body = JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("https://login.example.test/tenant/v2.0", body.GetProperty("authority").GetString());
        Assert.Equal("api-audience", body.GetProperty("audience").GetString());
        Assert.Equal("the-cli-client", body.GetProperty("clientId").GetString());
        Assert.Equal(CliConfigurationEndpoint.DefaultScope, body.GetProperty("scope").GetString());

        _host.Configure(CliConfigurationEndpoint.ScopeKey, "api://x/access_as_user offline_access");
        Assert.Equal("api://x/access_as_user offline_access", JsonDocument.Parse(await (await anonymous.GetAsync(CliConfigurationEndpoint.Path)).Content.ReadAsStringAsync()).RootElement.GetProperty("scope").GetString());

        // Nothing else of the API opens without a token.
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/applications")).StatusCode);
        _host.Configure(CliConfigurationEndpoint.ClientIdKey, null);
    }

    [Fact]
    public async Task N2_an_installation_that_does_not_allow_own_domains_refuses_one_and_allows_it_again_when_the_setting_is_on()
    {
        var path = await ApplicationAsync();
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(path + "/domains", new { hostName = "first.example.com" })).Status);
        await SetOwnDomainsAsync(false);
        Refused(HttpStatusCode.Conflict, ApplicationErrors.DomainsNotAllowed, await PostAsync(path + "/domains", new { hostName = "second.example.com" }));
        await SetOwnDomainsAsync(true);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(path + "/domains", new { hostName = "second.example.com" })).Status);
    }

    [Fact]
    public async Task N2_N3_a_new_domain_is_pending_and_belongs_to_one_application()
    {
        var (first, second) = (await ApplicationAsync(), await ApplicationAsync("other"));
        var domain = await CreatedAsync(first + "/domains", new { hostName = "Tickets.Example.com" });
        Assert.Equal(("tickets.example.com", "Pending"), (Text(domain, "hostName"), Text(domain, "state")));
        Assert.Equal(JsonValueKind.Null, domain.GetProperty("checkedAt").ValueKind);
        Assert.Equal(TimeSpan.FromDays(7), domain.GetProperty("checksEndAt").GetDateTimeOffset() - domain.GetProperty("createdAt").GetDateTimeOffset());
        await CreatedAsync(first + "/domains", new { hostName = "www.tickets.example.com" });
        Refused(HttpStatusCode.Conflict, ApplicationErrors.DomainTaken, await PostAsync(second + "/domains", new { hostName = "tickets.example.com" }));

        // The domain of one application is not found through another one.
        var id = "/domains/" + Text(domain, "id");
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(_admin, HttpMethod.Delete, second + id, version: Text(domain, "version"))).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(_admin, HttpMethod.Delete, first + id, version: Text(domain, "version"))).Status);
        await CreatedAsync(second + "/domains", new { hostName = "tickets.example.com" });
    }

    [Fact]
    public async Task X2_of_many_requests_for_one_domain_exactly_one_succeeds()
    {
        var paths = new[] { await ApplicationAsync(), await ApplicationAsync("other") };
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => PostAsync(paths[i % 2] + "/domains", new { hostName = "tickets.example.com" })));
        Assert.Single(answers, static a => a.Status == HttpStatusCode.Created);
        Assert.All(answers.Where(static a => a.Status != HttpStatusCode.Created), static a => Refused(HttpStatusCode.Conflict, ApplicationErrors.DomainTaken, a));
    }

    [Fact]
    public async Task A5_a_removed_application_does_not_change()
    {
        var path = await ApplicationAsync();
        var version = Text(await GetAsync(path), "version");
        await CountAsync("""update applications_applications set "WantedState" = 'Removed' returning 1""");
        Refused(HttpStatusCode.Conflict, ApplicationErrors.Removed, await SendAsync(_admin, HttpMethod.Patch, path, new { name = "New" }, version));
        Refused(HttpStatusCode.Conflict, ApplicationErrors.Removed, await PostAsync(path + "/settings", new { name = "A", value = "x" }));
        Refused(HttpStatusCode.Conflict, ApplicationErrors.Removed, await PostAsync(path + "/domains", new { hostName = "tickets.example.com" }));

        // The short name is free again only when the removal has finished.
        Refused(HttpStatusCode.Conflict, ApplicationErrors.SlugTaken, await PostAsync(string.Empty, new { name = "Tickets", slug = "tickets" }));
        await CountAsync("""update applications_applications set "RemovedAt" = now() returning 1""");
        await ApplicationAsync();
    }

    [Fact]
    public async Task The_permissions_of_section_6_are_checked_by_every_operation()
    {
        var path = await ApplicationAsync();
        var id = "/" + Guid.NewGuid();
        (HttpMethod Method, string Path, bool Reader)[] operations =
        [
            (HttpMethod.Get, string.Empty, true), (HttpMethod.Get, path, true), (HttpMethod.Get, path + "/configuration", true), (HttpMethod.Get, path + "/secrets", true), (HttpMethod.Get, path + "/domains", true),
            (HttpMethod.Get, path + "/settings", false), (HttpMethod.Post, string.Empty, false), (HttpMethod.Patch, path, false),
            (HttpMethod.Post, path + "/settings", false), (HttpMethod.Patch, path + "/settings" + id, false), (HttpMethod.Delete, path + "/settings" + id, false),
            (HttpMethod.Post, path + "/secrets", false), (HttpMethod.Patch, path + "/secrets" + id, false), (HttpMethod.Delete, path + "/secrets" + id, false),
            (HttpMethod.Post, path + "/domains", false), (HttpMethod.Delete, path + "/domains" + id, false),
        ];
        using var nobody = _host.Client(ApplicationsApiHost.NoRoleA, ApplicationsApiHost.TenantA);
        using var reader = _host.Client(ApplicationsApiHost.ReaderA, ApplicationsApiHost.TenantA);
        foreach (var (method, at, allowed) in operations)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(nobody, method, at, method == HttpMethod.Get ? null : new { })).Status);
            Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, (await SendAsync(reader, method, at, method == HttpMethod.Get ? null : new { })).Status);
        }
    }

    [Fact]
    public async Task Another_tenant_sees_nothing_and_cannot_take_a_short_name_that_is_used()
    {
        var path = await ApplicationAsync();
        using var other = _host.Client(ApplicationsApiHost.AdminB, ApplicationsApiHost.TenantB);
        Assert.Empty(Names((await SendAsync(other, HttpMethod.Get, string.Empty)).Body));
        foreach (var read in new[] { string.Empty, "/settings", "/secrets", "/domains", "/configuration" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(other, HttpMethod.Get, path + read)).Status);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(other, HttpMethod.Post, path + "/settings", new { name = "A", value = "x" })).Status);

        // The short name is the address, the container and the database login: it is unique across the tenants, and the other tenant is told the name is taken, nothing more.
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(other, HttpMethod.Post, string.Empty, new { name = "Tickets", slug = "tickets" })).Status);
        Assert.Equal(HttpStatusCode.Created, (await SendAsync(other, HttpMethod.Post, string.Empty, new { name = "Other tickets", slug = "tickets-b" })).Status);
    }

    [Fact]
    public async Task The_list_is_newest_first_in_pages_and_a_search_finds_the_name_and_the_short_name()
    {
        foreach (var slug in new[] { "one", "two", "three" })
        {
            await ApplicationAsync(slug);
        }

        var page = await GetAsync("?limit=2&includeTotal=true");
        Assert.Equal(["three", "two"], Names(page, "slug"));
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
        Assert.Equal(["one"], Names(await GetAsync("?limit=2&cursor=" + Uri.EscapeDataString(Text(page, "nextCursor"))), "slug"));
        Assert.Equal(["two"], Names(await GetAsync("?q=TWO"), "slug"));
        Assert.Equal(3, Names(await GetAsync("?q=tick")).Count);
    }
}
