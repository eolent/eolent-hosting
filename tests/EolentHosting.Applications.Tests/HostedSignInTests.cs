using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Eolent.Kernel.Settings;
using EolentHosting.Applications.Application;
using Microsoft.Extensions.DependencyInjection;

namespace EolentHosting.Applications.Tests;

/// <summary>The sign-in client of a hosted application (plan HOSTING-APP-SIGN-IN-PLAN, C1): made when the application is made, and never left half-done.</summary>
[Collection("postgresql")]
public sealed class HostedSignInTests(PostgreSql database) : IAsyncLifetime
{
    private ApplicationsApiHost _host = null!;
    private HttpClient _admin = null!;

    public Task InitializeAsync()
    {
        _host = database.Host();
        _host.SignIn.Available = true;
        _admin = _host.Client(ApplicationsApiHost.AdminA, ApplicationsApiHost.TenantA);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _admin.Dispose();
        await _host.DisposeAsync();
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> CreateAsync(string slug, string? signIn = "Hosted", HttpClient? client = null, string? administratorEmail = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/applications", UriKind.Relative)) { Content = ApplicationsApiHost.Json(new { name = slug, slug, signInMode = signIn, administratorEmail }) };
        using var response = await (client ?? _admin).SendAsync(request);
        return (response.StatusCode, await ApplicationsApiHost.ReadAsync(response));
    }

    [Fact]
    public async Task C1_a_hosted_application_gets_a_project_and_a_client_and_the_response_names_them()
    {
        var (status, body) = await CreateAsync("shop");
        Assert.Equal(HttpStatusCode.Created, status);
        var client = body.GetProperty("signInClient");
        var project = _host.SignIn.Projects.Single();
        Assert.Equal(project.Key, client.GetProperty("projectId").GetString());
        Assert.Equal(project.Value.ClientId, client.GetProperty("clientId").GetString());
        Assert.Equal("app-" + body.GetProperty("id").GetString(), project.Value.Name);

        // Until the installation has an address the client holds a name that cannot resolve, and never an empty list.
        Assert.Equal(["shop.invalid"], project.Value.Hosts);
    }

    [Fact]
    public async Task C1_an_application_of_another_mode_gets_no_client()
    {
        var (status, body) = await CreateAsync("plain", "Oidc");
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("signInClient").ValueKind);
        Assert.Empty(_host.SignIn.Projects);
    }

    [Fact]
    public async Task C1_without_an_identity_provider_or_when_it_does_not_answer_nothing_is_saved()
    {
        _host.SignIn.Available = false;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await CreateAsync("shop")).Status);
        _host.SignIn.Available = true;
        _host.SignIn.Down = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await CreateAsync("shop")).Status);
        _host.SignIn.Down = false;

        // Nothing was left: the short name is free, and the provider holds nothing.
        Assert.Empty(_host.SignIn.Projects);
        Assert.Equal(HttpStatusCode.Created, (await CreateAsync("shop")).Status);
    }

    [Fact]
    public async Task C1_a_refused_short_name_leaves_no_project_behind()
    {
        Assert.Equal(HttpStatusCode.Created, (await CreateAsync("shop")).Status);
        using var other = _host.Client(ApplicationsApiHost.AdminB, ApplicationsApiHost.TenantB);
        Assert.Equal(HttpStatusCode.Conflict, (await CreateAsync("shop", client: other)).Status);
        Assert.Single(_host.SignIn.Projects);
    }

    [Fact]
    public async Task C1_the_mode_does_not_change_to_or_from_hosted()
    {
        var (_, plain) = await CreateAsync("plain", "Oidc");
        var (_, hosted) = await CreateAsync("shop");
        foreach (var (body, target) in new[] { (plain, "Hosted"), (hosted, "Oidc") })
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, new Uri("/api/v1/applications/" + body.GetProperty("id").GetString(), UriKind.Relative)) { Content = ApplicationsApiHost.Json(new { signInMode = target }, "application/merge-patch+json") };
            request.Headers.TryAddWithoutValidation("If-Match", $"\"{body.GetProperty("version").GetString()}\"");
            using var response = await _admin.SendAsync(request);
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        }
    }

    private async Task<JsonElement> ConfigurationAsync(string id)
    {
        using var response = await _admin.GetAsync(new Uri($"/api/v1/applications/{id}/configuration", UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ApplicationsApiHost.ReadAsync(response);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> ValueAsync(HttpMethod method, string id, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri($"/api/v1/applications/{id}/{path}", UriKind.Relative)) { Content = body is null ? null : ApplicationsApiHost.Json(body) };
        using var response = await _admin.SendAsync(request);
        return (response.StatusCode, response.StatusCode == HttpStatusCode.NoContent ? default : await ApplicationsApiHost.ReadAsync(response));
    }

    [Fact]
    public async Task C2_an_application_made_without_a_mode_is_hosted_when_the_installation_can_make_clients_and_oidc_when_it_cannot()
    {
        var (_, hosted) = await CreateAsync("shop", signIn: null);
        Assert.Equal("Hosted", hosted.GetProperty("signInMode").GetString());
        _host.SignIn.Available = false;
        var (_, plain) = await CreateAsync("plain", signIn: null);
        Assert.Equal("Oidc", plain.GetProperty("signInMode").GetString());
    }

    [Fact]
    public async Task C2_the_identity_settings_come_from_the_client_and_only_the_administrator_is_missing_without_a_verified_address()
    {
        var (_, body) = await CreateAsync("shop");
        var id = body.GetProperty("id").GetString()!;
        var configuration = await ConfigurationAsync(id);
        var settings = configuration.GetProperty("settings").EnumerateArray().Select(static e => e.GetString()!).ToList();
        Assert.Contains("AUTHENTICATION_AUTHORITY", settings);
        Assert.Contains("AUTHENTICATION_AUDIENCE", settings);
        Assert.Contains("WEB_CLIENT_ID", settings);
        Assert.Contains("WEB_SCOPE", settings);
        Assert.Equal(["ADMINISTRATOR_EMAIL"], configuration.GetProperty("missing").EnumerateArray().Select(static e => e.GetString()!).ToArray());

        var (_, withAdmin) = await CreateAsync("shop2", administratorEmail: "boss@example.test");
        Assert.Empty((await ConfigurationAsync(withAdmin.GetProperty("id").GetString()!)).GetProperty("missing").EnumerateArray());
    }

    [Fact]
    public async Task C2_nobody_sets_changes_or_clears_the_identity_settings_by_hand_in_a_hosted_application()
    {
        var (_, body) = await CreateAsync("shop", administratorEmail: "boss@example.test");
        var id = body.GetProperty("id").GetString()!;
        foreach (var name in new[] { "AUTHENTICATION_AUTHORITY", "AUTHENTICATION_AUDIENCE", "WEB_CLIENT_ID", "WEB_SCOPE" })
        {
            Assert.Equal(HttpStatusCode.Conflict, (await ValueAsync(HttpMethod.Post, id, "secrets", new { name, value = "x" })).Status);
            Assert.Equal(HttpStatusCode.Conflict, (await ValueAsync(HttpMethod.Post, id, "settings", new { name, value = "x" })).Status);
        }

        // A setting of the same name that exists (the system wrote it) cannot be changed or removed either.
        var list = await ValueAsync(HttpMethod.Get, id, "settings");
        var item = list.Body.GetProperty("items").EnumerateArray().First(static e => e.GetProperty("name").GetString() == "WEB_CLIENT_ID");
        using var delete = new HttpRequestMessage(HttpMethod.Delete, new Uri($"/api/v1/applications/{id}/settings/{item.GetProperty("id").GetString()}", UriKind.Relative));
        delete.Headers.TryAddWithoutValidation("If-Match", $"\"{item.GetProperty("version").GetString()}\"");
        using var deleted = await _admin.SendAsync(delete);
        Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);

        // The administrator is an ordinary setting.
        var admin = list.Body.GetProperty("items").EnumerateArray().First(static e => e.GetProperty("name").GetString() == "ADMINISTRATOR_EMAIL");
        Assert.Equal("boss@example.test", admin.GetProperty("value").GetString());
    }

    private Task<int> UpkeepAsync() => _host.InTenantAsync(ApplicationsApiHost.TenantA, async services => await services.GetRequiredService<SignInUpkeep>().RunAsync(default));

    [Fact]
    public async Task C3_the_upkeep_sets_the_exact_addresses_when_the_root_domain_comes_and_when_they_drift_and_otherwise_leaves_them()
    {
        await CreateAsync("shop");
        var client = _host.SignIn.Projects.Single().Value;
        Assert.Equal(["shop.invalid"], client.Hosts);

        // The root domain is set later: the placeholder gives way to the real address.
        await _host.InTenantAsync(ApplicationsApiHost.TenantA, async services =>
        {
            await services.GetRequiredService<ISettings>().SetAsync(InstallationSettings.RootDomain, SettingLevel.Tenant, "apps.example.test", new SettingContext(ApplicationsApiHost.TenantA, null));
            return 0;
        });
        Assert.Equal(1, await UpkeepAsync());
        Assert.Equal(["shop.apps.example.test"], client.Hosts);
        var state = await _host.SignIn.GetAsync(new SignInClient(_host.SignIn.Projects.Single().Key, client.ClientId), default);
        Assert.Equal(["https://shop.apps.example.test/callback"], state!.RedirectUris);
        Assert.Equal(["https://shop.apps.example.test"], state.PostLogoutRedirectUris);

        // Nothing differs: nothing is sent.
        Assert.Equal(0, await UpkeepAsync());

        // Somebody changed the client at the provider: it is put back.
        client.Hosts = ["shop.apps.example.test", "evil.example.test"];
        Assert.Equal(1, await UpkeepAsync());
        Assert.Equal(["shop.apps.example.test"], client.Hosts);

        // A provider that does not answer is not an error of the job, and the next run does it.
        client.Hosts = [];
        _host.SignIn.Down = true;
        Assert.Equal(0, await UpkeepAsync());
        _host.SignIn.Down = false;
        Assert.Equal(1, await UpkeepAsync());
    }

    private Task<SignInFindings?> ReconcileAsync() => _host.InTenantAsync(ApplicationsApiHost.TenantA, async services => await services.GetRequiredService<SignInReconciler>().RunAsync(default));

    [Fact]
    public async Task C5_the_reconciler_finds_orphans_and_people_and_the_upkeep_makes_a_lost_client_again()
    {
        var (_, body) = await CreateAsync("shop", administratorEmail: "boss@example.test");
        var id = body.GetProperty("id").GetString()!;
        var oldClient = _host.SignIn.Projects.Single();
        Assert.True((await ReconcileAsync())!.IsClean);

        // A project that no application owns, and a person in the organisation.
        _host.SignIn.Projects["stray"] = new FakeSignInClients.FakeClient("app-" + Guid.NewGuid().ToString("D"), "cstray");
        _host.SignIn.People.Add("somebody");
        var found = (await ReconcileAsync())!;
        Assert.Equal(["stray"], found.Orphans);
        Assert.Equal(["somebody", "members:2"], found.Strangers);
        _ = _host.SignIn.Projects.Remove("stray");
        _host.SignIn.People.Clear();

        // The client is lost at the provider: it is reported, the upkeep makes it again with a new id and the settings follow.
        _ = _host.SignIn.Projects.Remove(oldClient.Key);
        Assert.Single((await ReconcileAsync())!.Missing);
        Assert.Equal(1, await UpkeepAsync());
        var made = _host.SignIn.Projects.Single();
        Assert.NotEqual(oldClient.Key, made.Key);
        Assert.True((await ReconcileAsync())!.IsClean);
        var settings = await ValueAsync(HttpMethod.Get, id, "settings");
        var clientId = settings.Body.GetProperty("items").EnumerateArray().First(static e => e.GetProperty("name").GetString() == "WEB_CLIENT_ID").GetProperty("value").GetString();
        Assert.Equal(made.Value.ClientId, clientId);
        using var response = await _admin.GetAsync(new Uri("/api/v1/applications/" + id, UriKind.Relative));
        var application = await ApplicationsApiHost.ReadAsync(response);
        Assert.Equal(made.Key, application.GetProperty("signInClient").GetProperty("projectId").GetString());
    }
}
