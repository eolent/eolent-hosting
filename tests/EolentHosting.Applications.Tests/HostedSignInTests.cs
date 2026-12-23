using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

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
        _admin = _host.Client(ApplicationsApiHost.AdminA, ApplicationsApiHost.TenantA);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _admin.Dispose();
        await _host.DisposeAsync();
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> CreateAsync(string slug, string signIn = "Hosted", HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/v1/applications", UriKind.Relative)) { Content = ApplicationsApiHost.Json(new { name = slug, slug, signInMode = signIn }) };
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
}
