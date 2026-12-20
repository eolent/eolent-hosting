using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EolentHosting.LoginGate.Tests;

internal sealed class FakeTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class FakeReader : ISessionReader
{
    public SessionFacts? Session { get; set; }

    public PersonFacts? Person { get; set; }

    public bool Down { get; set; }

    public int Reads { get; private set; }

    public Task<SessionFacts?> GetSessionAsync(string sessionId, string sessionToken, CancellationToken cancellationToken)
    {
        Reads++;
        return Down ? throw new ReaderUnavailableException() : Task.FromResult(Session);
    }

    public Task<PersonFacts?> GetPersonAsync(string userId, string idpId, CancellationToken cancellationToken)
        => Down ? throw new ReaderUnavailableException() : Task.FromResult(Person);
}

/// <summary>The second lock: a token whose sign-in has no confirmed e-mail code is refused, whatever the login page did.</summary>
public sealed class GateTests
{
    private static readonly JsonObject WithSession = new() { ["authRequestId"] = "V2_x", ["session"] = new JsonObject { ["sessionId"] = "s1", ["sessionToken"] = "t1" } };

    private readonly FakeTime _time = new();
    private readonly FakeReader _reader = new();
    private readonly GateOptions _options = new() { StaffIdpId = "idp-company", StaffDomains = ["company.test"] };

    private ApprovalGate Gate() => new(_reader, Options.Create(_options), _time, NullLogger<ApprovalGate>.Instance);

    private static JsonNode Request() => JsonNode.Parse(WithSession.ToJsonString())!;

    [Fact]
    public async Task A_session_with_a_fresh_confirmed_code_is_allowed()
    {
        _reader.Session = new SessionFacts("u1", _time.Now.AddSeconds(-20), null, _time.Now.AddMinutes(10));

        Assert.True((await Gate().DecideAsync(Request(), default)).Allowed);
    }

    [Fact]
    public async Task A_session_with_only_the_user_check_and_no_code_at_all_is_refused()
    {
        _reader.Session = new SessionFacts("u1", null, null, _time.Now.AddMinutes(10));

        var decision = await Gate().DecideAsync(Request(), default);

        Assert.False(decision.Allowed);
        Assert.Equal(GateRefusal.NoConfirmedCode, decision.Reason);
    }

    [Fact]
    public async Task A_confirmed_code_that_is_too_old_an_expired_session_and_a_session_with_no_person_are_refused()
    {
        _reader.Session = new SessionFacts("u1", _time.Now.AddMinutes(-6), null, _time.Now.AddMinutes(10));
        Assert.Equal(GateRefusal.CodeTooOld, (await Gate().DecideAsync(Request(), default)).Reason);

        _reader.Session = new SessionFacts("u1", _time.Now, null, _time.Now.AddSeconds(-1));
        Assert.Equal(GateRefusal.SessionExpired, (await Gate().DecideAsync(Request(), default)).Reason);

        _reader.Session = new SessionFacts(null, _time.Now, null, null);
        Assert.Equal(GateRefusal.NoPerson, (await Gate().DecideAsync(Request(), default)).Reason);
    }

    [Fact]
    public async Task A_session_that_cannot_be_read_and_a_provider_that_is_down_are_refused()
    {
        _reader.Session = null;
        Assert.Equal(GateRefusal.SessionUnreadable, (await Gate().DecideAsync(Request(), default)).Reason);

        _reader.Down = true;
        Assert.Equal(GateRefusal.Unavailable, (await Gate().DecideAsync(Request(), default)).Reason);
    }

    [Fact]
    public async Task A_request_with_no_session_is_refused_unless_it_only_denies_or_reports_an_error()
    {
        Assert.Equal(GateRefusal.NoSession, (await Gate().DecideAsync(JsonNode.Parse("{\"authRequestId\":\"V2_x\"}"), default)).Reason);
        Assert.Equal(GateRefusal.NoSession, (await Gate().DecideAsync(null, default)).Reason);
        Assert.Equal(GateRefusal.NoSession, (await Gate().DecideAsync(JsonNode.Parse("{\"session\":{\"sessionId\":\"s\"}}"), default)).Reason);
        Assert.True((await Gate().DecideAsync(JsonNode.Parse("{\"deviceAuthorizationId\":\"d\",\"deny\":{}}"), default)).Allowed);
        Assert.True((await Gate().DecideAsync(JsonNode.Parse("{\"authRequestId\":\"V2_x\",\"error\":{\"error\":\"ACCESS_DENIED\"}}"), default)).Allowed);
        Assert.Equal(0, _reader.Reads);
    }

    [Fact]
    public async Task An_external_sign_in_is_allowed_for_staff_of_the_company_provider_and_domain_only()
    {
        _reader.Session = new SessionFacts("u1", null, _time.Now, _time.Now.AddMinutes(10));

        _reader.Person = new PersonFacts("Anna@Company.test", true);
        Assert.True((await Gate().DecideAsync(Request(), default)).Allowed);

        // An intent from another provider (the person is not linked to the company's one).
        _reader.Person = new PersonFacts("anna@company.test", false);
        Assert.Equal(GateRefusal.ExternalNotAllowed, (await Gate().DecideAsync(Request(), default)).Reason);

        // An external sign-in older than the freshness is refused like an old code.
        _reader.Session = new SessionFacts("u1", null, _time.Now.AddMinutes(-6), _time.Now.AddMinutes(10));
        _reader.Person = new PersonFacts("anna@company.test", true);
        Assert.Equal(GateRefusal.NoConfirmedCode, (await Gate().DecideAsync(Request(), default)).Reason);
        _reader.Session = new SessionFacts("u1", null, _time.Now, _time.Now.AddMinutes(10));

        // The company's provider is not the person's only link (the intent could have come from the other one): the reader reports not linked.
        // An address the provider does not mark verified.
        _reader.Person = new PersonFacts("anna@company.test", true, false);
        Assert.Equal(GateRefusal.ExternalNotAllowed, (await Gate().DecideAsync(Request(), default)).Reason);

        // An address in a foreign domain, even through the right provider.
        _reader.Person = new PersonFacts("anna@evil.test", true);
        Assert.Equal(GateRefusal.ExternalNotAllowed, (await Gate().DecideAsync(Request(), default)).Reason);
        _reader.Person = new PersonFacts("anna@company.test.evil.test", true);
        Assert.Equal(GateRefusal.ExternalNotAllowed, (await Gate().DecideAsync(Request(), default)).Reason);

        _reader.Person = null;
        Assert.Equal(GateRefusal.ExternalNotAllowed, (await Gate().DecideAsync(Request(), default)).Reason);

        // Nothing configured: no external sign-in is approved.
        _options.StaffIdpId = string.Empty;
        _reader.Person = new PersonFacts("anna@company.test", true);
        Assert.Equal(GateRefusal.ExternalNotAllowed, (await Gate().DecideAsync(Request(), default)).Reason);
    }

    [Fact]
    public async Task The_counters_move_and_hold_no_personal_data()
    {
        var gate = Gate();
        _reader.Session = new SessionFacts("u1", null, null, null);
        await gate.DecideAsync(Request(), default);
        _reader.Session = new SessionFacts("u1", _time.Now, null, null);
        await gate.DecideAsync(Request(), default);

        Assert.Equal(1, gate.Allowed);
        Assert.Equal(1, gate.Refused(GateRefusal.NoConfirmedCode));
        Assert.Contains("gate_refused_total{reason=\"no_confirmed_code\"} 1", gate.Render(), StringComparison.Ordinal);
        Assert.DoesNotContain("u1", gate.Render(), StringComparison.Ordinal);
    }

    // --- the signature ---

    private static string Sign(string body, string key, DateTimeOffset at)
    {
        var t = at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return $"t={t},v1={Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(t + "." + body)))}";
    }

    [Fact]
    public void The_signature_is_checked_against_the_key_the_body_and_the_clock()
    {
        const string body = "{\"request\":{}}";
        var now = _time.Now;
        var tolerance = TimeSpan.FromMinutes(5);
        var good = Sign(body, "key", now);

        Assert.True(SignatureVerifier.IsValid(good, Encoding.UTF8.GetBytes(body), "key", now, tolerance));
        Assert.False(SignatureVerifier.IsValid(good, Encoding.UTF8.GetBytes(body), "other", now, tolerance));
        Assert.False(SignatureVerifier.IsValid(good, Encoding.UTF8.GetBytes(body + " "), "key", now, tolerance));
        Assert.False(SignatureVerifier.IsValid(Sign(body, "key", now.AddMinutes(-6)), Encoding.UTF8.GetBytes(body), "key", now, tolerance));
        Assert.False(SignatureVerifier.IsValid(Sign(body, "key", now.AddMinutes(6)), Encoding.UTF8.GetBytes(body), "key", now, tolerance));
        foreach (var bad in new[] { null, "", "garbage", "t=abc,v1=00", "t=1", "v1=00", "t=" + now.ToUnixTimeSeconds() + ",v1=zz", "t=-5,v1=00" })
        {
            Assert.False(SignatureVerifier.IsValid(bad, Encoding.UTF8.GetBytes(body), "key", now, tolerance));
        }

        Assert.False(SignatureVerifier.IsValid(good, Encoding.UTF8.GetBytes(body), string.Empty, now, tolerance));
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }

    [Fact]
    public async Task A_body_the_reader_cannot_parse_is_refused_through_the_gates_own_path()
    {
        using var http = new HttpClient(new StubHandler(HttpStatusCode.OK, "<html>not json</html>")) { BaseAddress = new Uri("http://zitadel.test") };
        var gate = new ApprovalGate(new ZitadelReader(http), Options.Create(_options), _time, NullLogger<ApprovalGate>.Instance);

        var decision = await gate.DecideAsync(Request(), default);

        Assert.False(decision.Allowed);
        Assert.Equal(GateRefusal.Unavailable, decision.Reason);
    }

    // --- over HTTP ---

    private async Task<(WebApplication App, HttpClient Http)> HostAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Gate:ZitadelUrl"] = "http://zitadel.test", ["Gate:ReaderKey"] = "r", ["Gate:SigningKey"] = "signing" });
        builder.Services.AddGate(builder.Configuration);
        builder.Services.AddSingleton<ISessionReader>(_reader);
        builder.Services.AddSingleton<TimeProvider>(_time);
        var app = builder.Build();
        app.MapGate();
        await app.StartAsync();
        return (app, app.GetTestServer().CreateClient());
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, string body, string? signature)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/gate/approval") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (signature is not null)
        {
            request.Headers.Add("Zitadel-Signature", signature);
        }

        return await http.SendAsync(request);
    }

    [Fact]
    public async Task Over_http_a_body_over_the_cap_is_refused_while_it_is_read()
    {
        var (app, http) = await HostAsync();
        await using var _ = app;
        var body = new string('a', 300 * 1024);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await PostAsync(http, body, Sign(body, "signing", _time.Now))).StatusCode);
        Assert.Equal(0, _reader.Reads);
    }

    [Fact]
    public async Task Over_http_an_unsigned_or_wrongly_signed_call_is_refused_before_anything_is_read()
    {
        var (app, http) = await HostAsync();
        await using var _ = app;
        var body = "{\"fullMethod\":\"/zitadel.oidc.v2.OIDCService/CreateCallback\",\"request\":" + WithSession.ToJsonString() + "}";
        _reader.Session = new SessionFacts("u1", _time.Now, null, null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, body, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(http, body, Sign(body, "not-the-key", _time.Now))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "not json", Sign("not json", "signing", _time.Now))).StatusCode);
        Assert.Equal(0, _reader.Reads);
    }

    [Fact]
    public async Task Over_http_a_confirmed_code_gets_the_request_back_unchanged_and_no_code_gets_403()
    {
        var (app, http) = await HostAsync();
        await using var _ = app;
        var request = WithSession.ToJsonString();
        var body = "{\"fullMethod\":\"/zitadel.oidc.v2.OIDCService/CreateCallback\",\"request\":" + request + "}";

        _reader.Session = new SessionFacts("u1", _time.Now.AddSeconds(-5), null, _time.Now.AddMinutes(5));
        var allowed = await PostAsync(http, body, Sign(body, "signing", _time.Now));
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(request), JsonNode.Parse(await allowed.Content.ReadAsStringAsync())));

        _reader.Session = new SessionFacts("u1", null, null, _time.Now.AddMinutes(5));
        var refused = await PostAsync(http, body, Sign(body, "signing", _time.Now));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("forwardedStatusCode", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        _reader.Down = true;
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, body, Sign(body, "signing", _time.Now))).StatusCode);
    }
}
