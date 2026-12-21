using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Login.SignIn;
using EolentHosting.Login.Tenants;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EolentHosting.Login.Tests;

/// <summary>A customer's tenant is made before the sign-in is finished, once, and a failure means "try again", never a token without a tenant.</summary>
public sealed class TenantsTests
{
    private const string Alice = "alice@example.test";
    private const string Net = "203.0.113.7";
    private const string TenantId = "11111111-2222-3333-4444-555555555555";

    private sealed class Routes : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        public string? Metadata { get; set; }

        public HttpStatusCode ConsoleStatus { get; set; } = HttpStatusCode.Created;

        public string? Authorization { get; private set; }

        public string? ConsoleBody { get; private set; }

        public string? IdempotencyKey { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Calls.Add(request.Method + " " + path);
            if (path == "/oauth/v2/token")
            {
                return Json(HttpStatusCode.OK, new JsonObject { ["access_token"] = "tok", ["expires_in"] = 3600 });
            }

            if (path.StartsWith("/management/v1/users/", StringComparison.Ordinal))
            {
                if (request.Method == HttpMethod.Get)
                {
                    return Metadata is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(HttpStatusCode.OK, new JsonObject { ["metadata"] = new JsonObject { ["value"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(Metadata)) } });
                }

                Metadata = Encoding.UTF8.GetString(Convert.FromBase64String((string)JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!["value"]!));
                return Json(HttpStatusCode.OK, new JsonObject());
            }

            Authorization = request.Headers.Authorization?.ToString();
            IdempotencyKey = request.Headers.GetValues("Idempotency-Key").Single();
            ConsoleBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return ConsoleStatus == HttpStatusCode.Created ? Json(HttpStatusCode.Created, new JsonObject { ["id"] = TenantId }) : new HttpResponseMessage(ConsoleStatus);
        }

        private static HttpResponseMessage Json(HttpStatusCode code, JsonNode body) => new(code) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
    }

    private sealed class Clients(Routes routes) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(routes, disposeHandler: false) { BaseAddress = new Uri("http://backend.test") };
    }

    private static (ConsoleTenantProvisioner Provisioner, Routes Routes) Make(string? companyAddress = null)
    {
        var files = Path.Combine(Path.GetTempPath(), "tenants-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(files);
        File.WriteAllText(Path.Combine(files, "id"), "client\n");
        File.WriteAllText(Path.Combine(files, "secret"), "secret\n");
        File.WriteAllText(Path.Combine(files, "company"), "# company\n" + companyAddress + "\n");
        var options = new LoginOptions { TenantsEnabled = true, TenantsClientIdFile = Path.Combine(files, "id"), TenantsClientSecretFile = Path.Combine(files, "secret"), TenantsScope = "openid", TenantsCompanyFile = Path.Combine(files, "company") };
        var routes = new Routes();
        return (new ConsoleTenantProvisioner(new Clients(routes), Options.Create(options), TimeProvider.System, NullLogger<ConsoleTenantProvisioner>.Instance), routes);
    }

    [Fact]
    public async Task A_new_customer_gets_a_tenant_with_their_address_as_administrator_and_the_id_is_kept_at_the_provider()
    {
        var (provisioner, routes) = Make();

        await provisioner.EnsureAsync("u1", Alice, default);

        Assert.Equal(TenantId, routes.Metadata);
        Assert.Equal("Bearer tok", routes.Authorization);
        Assert.Equal("signup-" + ConsoleTenantProvisioner.Slug("u1"), routes.IdempotencyKey);
        var body = JsonNode.Parse(routes.ConsoleBody!)!;
        Assert.Equal(ConsoleTenantProvisioner.Slug("u1"), (string)body["slug"]!);
        Assert.Equal(Alice, (string)body["administrator"]!["email"]!);
    }

    [Fact]
    public async Task A_customer_who_has_a_tenant_is_left_alone()
    {
        var (provisioner, routes) = Make();
        routes.Metadata = TenantId;

        await provisioner.EnsureAsync("u1", Alice, default);

        Assert.DoesNotContain(routes.Calls, static c => c.Contains("/api/v1/tenants", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_company_person_gets_no_tenant_of_their_own()
    {
        var (provisioner, routes) = Make(companyAddress: "ALICE@example.test");

        await provisioner.EnsureAsync("u1", Alice, default);

        Assert.Empty(routes.Calls);
    }

    [Fact]
    public async Task A_refusal_by_the_console_leaves_no_metadata_and_says_unavailable()
    {
        var (provisioner, routes) = Make();
        routes.ConsoleStatus = HttpStatusCode.Forbidden;

        await Assert.ThrowsAsync<TenantUnavailableException>(() => provisioner.EnsureAsync("u1", Alice, default));

        Assert.Null(routes.Metadata);
    }

    [Fact]
    public async Task A_missing_credential_file_is_unavailable_not_a_crash()
    {
        var options = new LoginOptions { TenantsEnabled = true, TenantsClientIdFile = "/no/such/file", TenantsClientSecretFile = "/no/such/file" };
        var missing = new ConsoleTenantProvisioner(new Clients(new Routes()), Options.Create(options), TimeProvider.System, NullLogger<ConsoleTenantProvisioner>.Instance);
        await Assert.ThrowsAsync<TenantUnavailableException>(() => missing.EnsureAsync("u1", Alice, default));
    }

    private sealed class Failing : ITenantProvisioner
    {
        public Task EnsureAsync(string userId, string email, CancellationToken cancellationToken) => throw new TenantUnavailableException();
    }

    [Fact]
    public async Task A_sign_in_without_a_tenant_is_not_finished_and_can_be_tried_again()
    {
        var zitadel = new FakeZitadel();
        zitadel.AddUser(Alice);
        var mailer = new FakeMailer();
        var options = new LoginOptions { PublicUrl = "https://login.example.test" };
        var service = new SignInService(zitadel, mailer, new LoginMetrics(), Options.Create(options), zitadel.Time, NullLogger<SignInService>.Instance, null, new Failing());
        var started = await service.StartAsync(Alice, new SignInContext(ContextKind.AuthRequest, "V2_abc"), Net, default);
        Assert.True((await service.VerifyAsync(started.AttemptId, mailer.Sent.Single().Code, Net, default)).Ok);

        var done = await service.CompleteAsync(started.AttemptId, default);

        Assert.False(done.Ok);
        Assert.Null(done.RedirectUrl);
    }
}
