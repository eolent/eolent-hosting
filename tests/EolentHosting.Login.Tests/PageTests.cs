using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using EolentHosting.Login.SignIn;
using EolentHosting.Login.Zitadel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EolentHosting.Login.Tests;

/// <summary>The page over HTTP: the browser's cookie, where a form may come from, the link and the headers.</summary>
public sealed class PageTests : IAsyncLifetime
{
    private const string Origin = "https://login.example.test";
    private readonly FakeZitadel _zitadel = new();
    private readonly FakeMailer _mailer = new();
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Login:PublicUrl"] = Origin, ["Login:CookieSecure"] = "false" });
        builder.Services.AddLoginPage(builder.Configuration);
        builder.Services.AddSingleton<IZitadelApi>(_zitadel);
        builder.Services.AddSingleton<ICodeMailer>(_mailer);
        builder.Services.AddSingleton<TimeProvider>(_zitadel.Time);
        _app = builder.Build();
        _app.Services.GetRequiredService<SignInService>().MinimumStartTime = TimeSpan.Zero;
        _app.UseLoginPage();
        await _app.StartAsync();
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    // Each "browser" has its own cookie jar.
    private HttpClient Browser() => _app.GetTestServer().CreateClient();

    private static async Task<HttpResponseMessage> PostAsync(HttpClient http, string path, Dictionary<string, string> form, string? origin = Origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) };
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        // The test server has no cookie container: carry the cookie by hand (see Jar).
        return await http.SendAsync(Jar.Attach(http, request));
    }

    private static class Jar
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HttpClient, string[]> Cookies = new();

        public static HttpRequestMessage Attach(HttpClient http, HttpRequestMessage request)
        {
            if (Cookies.TryGetValue(http, out var c) && c[0] is { Length: > 0 } cookie)
            {
                request.Headers.Add("Cookie", cookie);
            }

            return request;
        }

        public static void Remember(HttpClient http, HttpResponseMessage response)
        {
            if (response.Headers.TryGetValues("Set-Cookie", out var values) && values.FirstOrDefault(static v => v.StartsWith("login_attempt=", StringComparison.Ordinal)) is { } set)
            {
                var pair = set.Split(';')[0];
                Cookies.AddOrUpdate(http, [pair.EndsWith('=') ? string.Empty : pair]);
            }
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpMethod method, string path)
    {
        using var request = Jar.Attach(http, new HttpRequestMessage(method, path));
        return await http.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> Remember(HttpClient http, Task<HttpResponseMessage> call)
    {
        var response = await call;
        Jar.Remember(http, response);
        return response;
    }

    [Fact]
    public async Task Every_page_carries_the_security_headers_and_no_script_is_allowed()
    {
        var response = await Browser().GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.DoesNotContain("script-src", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("same-origin", response.Headers.GetValues("Referrer-Policy").Single()); // never no-referrer: browsers then send "Origin: null" on a form post
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task A_form_from_another_site_or_with_no_origin_is_refused()
    {
        var http = Browser();
        var form = new Dictionary<string, string> { ["email"] = "alice@example.test", ["kind"] = "none", ["value"] = string.Empty };

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, "/start", form, "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, "/start", form, origin: null)).StatusCode);
        Assert.Equal(2, _app.Services.GetRequiredService<LoginMetrics>().Value(Refusal.BadOrigin));
        Assert.Empty(_zitadel.Calls);
    }

    [Fact]
    public async Task The_whole_sign_in_with_the_code_in_the_tab_that_asked_ends_at_the_callback()
    {
        _zitadel.AddUser("alice@example.test");
        var http = Browser();

        var start = await Remember(http, PostAsync(http, "/start", new() { ["email"] = "alice@example.test", ["kind"] = "auth", ["value"] = "V2_abc" }));
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.Equal("/code", start.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(http, HttpMethod.Get, "/code")).StatusCode);

        var done = await PostAsync(http, "/code", new() { ["code"] = _mailer.Sent.Single().Code });

        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
        Assert.Equal("https://console.example.test/callback?code=abc", done.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task The_link_shows_a_button_and_changes_nothing_until_it_is_pressed_in_the_same_browser()
    {
        _zitadel.AddUser("alice@example.test");
        var asker = Browser();
        await Remember(asker, PostAsync(asker, "/start", new() { ["email"] = "alice@example.test", ["kind"] = "auth", ["value"] = "V2_abc" }));
        var link = new Uri(_mailer.Sent.Single().Link);
        var path = link.PathAndQuery;

        // Another browser (a phone, a mail scanner): refused, nothing is done.
        var stranger = Browser();
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(stranger, HttpMethod.Get, path)).StatusCode);
        var token = link.Query[3..];
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(stranger, "/confirm", new() { ["l"] = token })).StatusCode);
        Assert.DoesNotContain("check", _zitadel.Calls);

        // The browser that asked: opening the link only shows the button.
        var page = await SendAsync(asker, HttpMethod.Get, path);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("<button", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.DoesNotContain("check", _zitadel.Calls);

        var pressed = await PostAsync(asker, "/confirm", new() { ["l"] = token });
        Assert.Equal(HttpStatusCode.Redirect, pressed.StatusCode);
        Assert.Contains("check", _zitadel.Calls);
    }

    [Fact]
    public async Task The_answer_after_the_address_is_the_same_whether_it_is_known_or_not()
    {
        _zitadel.AddUser("alice@example.test");
        var known = await PostAsync(Browser(), "/start", new() { ["email"] = "alice@example.test", ["kind"] = "none", ["value"] = string.Empty });
        var unknown = await PostAsync(Browser(), "/start", new() { ["email"] = "nobody@example.test", ["kind"] = "none", ["value"] = string.Empty });

        Assert.Equal(known.StatusCode, unknown.StatusCode);
        Assert.Equal(known.Headers.Location, unknown.Headers.Location);
        Assert.Equal(known.Headers.GetValues("Set-Cookie").Single().Split('=')[0], unknown.Headers.GetValues("Set-Cookie").Single().Split('=')[0]);
    }

    [Fact]
    public async Task A_bad_authorization_request_id_or_device_code_is_refused_before_anything_is_called()
    {
        var http = Browser();

        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/login?authRequest=%3Cscript%3E")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/device?user_code=%3Cb%3E")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(http, "/start", new() { ["email"] = "a@example.test", ["kind"] = "auth", ["value"] = "a b" })).StatusCode);
        Assert.Empty(_zitadel.Calls);
    }

    [Fact]
    public async Task The_metrics_text_names_every_counter_and_nothing_personal()
    {
        _zitadel.AddUser("alice@example.test");
        await PostAsync(Browser(), "/start", new() { ["email"] = "alice@example.test", ["kind"] = "none", ["value"] = string.Empty });

        var text = await Browser().GetStringAsync("/metrics");

        foreach (var name in new[] { "signups_started_total", "signups_completed_total", "logins_total{kind=\"code\"}", "logins_total{kind=\"device\"}", "logins_total{kind=\"staff\"}", "refused_total{reason=\"wrong_code\"}", "mail_queue_failed_total" })
        {
            Assert.Contains(name, text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("alice", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_metrics_are_served_only_on_the_metrics_port_when_one_is_set()
    {
        // The test server reports no local port (0), so with a port set the public side answers 404.
        var options = _app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<LoginOptions>>().Value;
        options.MetricsPort = 9100;

        Assert.Equal(HttpStatusCode.NotFound, (await Browser().GetAsync("/metrics")).StatusCode);
        options.MetricsPort = 0;
        Assert.Equal(HttpStatusCode.OK, (await Browser().GetAsync("/metrics")).StatusCode);
    }

    [Fact]
    public async Task The_device_page_asks_for_a_sign_in_first_and_then_for_the_approval()
    {
        _zitadel.AddUser("alice@example.test");
        _zitadel.DeviceCodes.Add("ABCD-EFGH");
        var http = Browser();

        var first = await SendAsync(http, HttpMethod.Get, "/device?user_code=ABCD-EFGH");
        Assert.Contains("name=\"email\"", await first.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        await Remember(http, PostAsync(http, "/start", new() { ["email"] = "alice@example.test", ["kind"] = "device", ["value"] = "ABCD-EFGH" }));
        var verified = await PostAsync(http, "/code", new() { ["code"] = _mailer.Sent.Single().Code });
        Assert.Equal("/device?user_code=ABCD-EFGH", verified.Headers.Location?.OriginalString);

        var second = await SendAsync(http, HttpMethod.Get, "/device?user_code=ABCD-EFGH");
        Assert.Contains("Eolent command line", await second.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(_zitadel.Approved);

        var approved = await PostAsync(http, "/device/approve", new() { ["user_code"] = "ABCD-EFGH", ["decision"] = "approve" });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(["d-ABCD-EFGH"], _zitadel.Approved);
    }
}
