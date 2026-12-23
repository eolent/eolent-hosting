using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Infrastructure;

namespace EolentHosting.Applications.Tests;

/// <summary>The requests the Console sends to the identity provider (plan HOSTING-APP-SIGN-IN-PLAN, section 9): checked against a stand-in that answers like ZITADEL did in the spike.</summary>
public sealed class ZitadelSignInClientsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("signin-clients").FullName;
    private readonly Stand _stand = new();

    public void Dispose()
    {
        _stand.Dispose();
        Directory.Delete(_folder, true);
    }

    private ZitadelSignInClients Make()
    {
        File.WriteAllText(Path.Combine(_folder, "id"), "machine\n");
        File.WriteAllText(Path.Combine(_folder, "secret"), "not-a-real-secret\n");
        var http = new HttpClient(_stand) { BaseAddress = new Uri("http://zitadel:8080") };
        return new ZitadelSignInClients(http, new SignInClientsOptions { Url = "http://zitadel:8080", InstanceHost = "auth.example.test", OrganizationId = "org1", ClientIdFile = Path.Combine(_folder, "id"), ClientSecretFile = Path.Combine(_folder, "secret"), Authority = "https://auth.example.test" }, TimeProvider.System);
    }

    [Fact]
    public async Task A_client_is_made_in_the_dedicated_organisation_with_exactly_the_addresses_of_the_web_project()
    {
        using var clients = Make();
        var id = Guid.NewGuid();
        var made = await clients.EnsureAsync(id, ["shop.apps.example.test"], default);
        Assert.Equal("proj-1", made.ProjectId);
        Assert.Equal("C1", made.ClientId);

        var create = _stand.Calls.Find(static c => c.Path.EndsWith("/apps/oidc", StringComparison.Ordinal))!;
        Assert.Equal("org1", create.Org);
        Assert.Equal("auth.example.test", create.InstanceHost);
        Assert.Equal("https://shop.apps.example.test/callback", create.Body!["redirectUris"]![0]!.GetValue<string>());
        Assert.Equal("https://shop.apps.example.test", create.Body["postLogoutRedirectUris"]![0]!.GetValue<string>());
        Assert.Equal("OIDC_GRANT_TYPE_REFRESH_TOKEN", create.Body["grantTypes"]![1]!.GetValue<string>());
        Assert.Equal("OIDC_AUTH_METHOD_TYPE_NONE", create.Body["authMethodType"]!.GetValue<string>());
        Assert.Equal("app-" + id.ToString("D"), _stand.Calls.Find(static c => c.Path == "/management/v1/projects")!.Body!["name"]!.GetValue<string>());

        // A second call finds what the first made.
        _stand.Calls.Clear();
        _ = await clients.EnsureAsync(id, ["shop.apps.example.test"], default);
        Assert.DoesNotContain(_stand.Calls, static c => c.Method == "POST" && (c.Path == "/management/v1/projects" || c.Path.EndsWith("/apps/oidc", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_project_that_is_gone_counts_as_deleted_and_any_other_failure_is_not_hidden()
    {
        using var clients = Make();
        _stand.DeleteStatus = HttpStatusCode.NotFound;
        Assert.True(await clients.DeleteAsync("proj-9", default));
        _stand.DeleteStatus = HttpStatusCode.InternalServerError;
        _ = await Assert.ThrowsAsync<HttpRequestException>(() => clients.DeleteAsync("proj-9", default));
    }

    private sealed class Stand : HttpMessageHandler
    {
        public List<Call> Calls { get; } = [];

        private bool _projectMade;
        private bool _appMade;

        public HttpStatusCode DeleteStatus { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content?.Headers.ContentType?.MediaType == "application/json" ? JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken)) : null;
            var path = request.RequestUri!.AbsolutePath;
            request.Headers.TryGetValues("x-zitadel-orgid", out var org);
            request.Headers.TryGetValues("x-zitadel-instance-host", out var host);
            Calls.Add(new Call(request.Method.Method, path, body, org?.FirstOrDefault(), host?.FirstOrDefault()));
            string answer;
            var status = HttpStatusCode.OK;
            if (path == "/oauth/v2/token")
            {
                answer = """{"access_token":"t","expires_in":3600}""";
            }
            else if (request.Method == HttpMethod.Delete)
            {
                answer = "{}";
                status = DeleteStatus;
            }
            else if (path == "/management/v1/projects/_search")
            {
                answer = _projectMade ? """{"result":[{"id":"proj-1"}]}""" : """{"result":[]}""";
            }
            else if (path == "/management/v1/projects")
            {
                _projectMade = true;
                answer = """{"id":"proj-1"}""";
            }
            else if (path.EndsWith("/apps/_search", StringComparison.Ordinal))
            {
                answer = _appMade ? """{"result":[{"id":"A1","name":"web","oidcConfig":{"clientId":"C1"}}]}""" : """{"result":[]}""";
            }
            else
            {
                _appMade = true;
                answer = """{"appId":"A1","clientId":"C1"}""";
            }

            return new HttpResponseMessage(status) { Content = new StringContent(answer, System.Text.Encoding.UTF8, "application/json") };
        }
    }

    private sealed record Call(string Method, string Path, JsonNode? Body, string? Org, string? InstanceHost);
}

