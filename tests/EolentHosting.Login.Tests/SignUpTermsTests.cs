using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using EolentHosting.Login.SignIn;
using EolentHosting.Login.SignUp;
using EolentHosting.Login.Zitadel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EolentHosting.Login.Tests;

/// <summary>The terms and the two statements: what is asked, what is stored, and when it is asked again.</summary>
public sealed class SignUpTermsTests
{
    private const string Net = "203.0.113.7";

    private readonly FakeZitadel _zitadel = new();
    private readonly FakeMailer _mailer = new();
    private readonly LoginMetrics _metrics = new();
    private readonly InMemorySignUpStore _store;
    private readonly FixedBlocked _blocked = new();
    private readonly FixedTerms _terms = new(FixedTerms.Document);
    private readonly LoginOptions _options = new() { PublicUrl = "https://login.example.test", SignUpOpen = true, Issuer = "https://id.example.test" };

    public SignUpTermsTests() => _store = new InMemorySignUpStore(_zitadel.Time);

    private SignUpService SignUps() => new(_store, _store, new FixedIpCountry("DE"), _blocked, _terms, Options.Create(_options), _zitadel.Time, NullLogger<SignUpService>.Instance);

    private SignInService Service() => new(_zitadel, _mailer, _metrics, Options.Create(_options), _zitadel.Time, NullLogger<SignInService>.Instance, SignUps()) { MinimumStartTime = TimeSpan.Zero };

    private static readonly Ticks All = new(true, true, true);

    private async Task<(SignInService Service, string Attempt)> VerifiedExistingAsync(string email = "old@example.test")
    {
        if (!_zitadel.HasUser(email))
        {
            _zitadel.AddUser(email);
        }

        var service = Service();
        var attempt = (await service.StartAsync(email, SignInContext.None, Net, default)).AttemptId!;
        Assert.True((await service.VerifyAsync(attempt, _mailer.Sent.Last().Code, Net, default)).Ok);
        return (service, attempt);
    }

    [Fact]
    public void The_terms_come_from_a_file_and_an_empty_or_missing_file_means_no_terms_in_force()
    {
        var path = Path.Combine(Path.GetTempPath(), "terms-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            Assert.Null(new FileTermsSource(path, string.Empty, _zitadel.Time).Current);

            File.WriteAllText(path, "  \n ");
            Assert.Null(new FileTermsSource(path, string.Empty, _zitadel.Time).Current);

            File.WriteAllText(path, "Terms one.");
            var one = new FileTermsSource(path, "build-stage", _zitadel.Time).Current!;
            Assert.Equal("Terms one.", one.Text);
            Assert.StartsWith("build-stage-", one.Version, StringComparison.Ordinal);

            File.Delete(path);
            Assert.Null(new FileTermsSource(path, "build-stage", _zitadel.Time).Current);

            File.WriteAllText(path, "Terms two.");
            Assert.NotEqual(one.Version, new FileTermsSource(path, "build-stage", _zitadel.Time).Current!.Version);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_statements_carry_the_plans_words_and_the_second_names_the_list_and_its_version()
    {
        Assert.Equal("To the best of my knowledge, neither I nor the organisation I sign up for is on an EU, UK or US sanctions list, and the organisation is not owned or controlled by anyone who is.", Statements.First);

        var list = new BlockedList(["RU", "CN"], ["crimea"]);
        var second = Statements.Second(list);
        Assert.StartsWith("The organisation is not established in, and I will not use the service in or for, any of the countries listed here: ", second, StringComparison.Ordinal);
        Assert.Contains("China", second, StringComparison.Ordinal);
        Assert.Contains("Russia", second, StringComparison.Ordinal);
        Assert.Contains("occupied regions of Ukraine", second, StringComparison.Ordinal);
        Assert.Contains(list.Version, Statements.Version(list), StringComparison.Ordinal);
        Assert.NotEqual(Statements.Version(list), Statements.Version(new BlockedList(["RU"], ["crimea"])));
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task A_sign_up_without_the_terms_or_without_either_statement_is_refused_and_creates_nobody(bool terms, bool s1, bool s2)
    {
        var request = new SignUpRequest(new SignUpFacts("Eva", "Acme", "CZ", null), IPAddress.Parse(Net), "DE", new Ticks(terms, s1, s2));

        Assert.Equal(SignUpVerdict.NotAccepted, SignUps().Evaluate(request));
        await Service().StartAsync("eva@example.test", SignInContext.None, Net, default, request);
        Assert.False(_zitadel.HasUser("eva@example.test"));
    }

    [Fact]
    public async Task Nobody_signs_up_while_no_terms_are_in_force()
    {
        _terms.Current = null;
        var request = new SignUpRequest(new SignUpFacts("Eva", "Acme", "CZ", null), IPAddress.Parse(Net), "DE", All);

        Assert.False(SignUps().IsOpen);
        Assert.Equal(SignUpVerdict.NoTerms, SignUps().Evaluate(request));
        await Service().StartAsync("eva@example.test", SignInContext.None, Net, default, request);
        Assert.False(_zitadel.HasUser("eva@example.test"));
    }

    [Fact]
    public async Task The_acceptance_is_stored_with_the_exact_texts_the_answers_the_time_the_address_and_the_identity()
    {
        var request = new SignUpRequest(new SignUpFacts("Eva", "Acme", "CZ", null), IPAddress.Parse(Net), "DE", All);
        await Service().StartAsync("eva@example.test", SignInContext.None, Net, default, request);

        var record = Assert.Single(_store.Records);
        Assert.Equal(FixedTerms.Document.Version, record.TermsVersion);
        Assert.Equal(Statements.Version(_blocked.Current!), record.StatementsVersion);
        Assert.Equal(_zitadel.Time.GetUtcNow(), record.TermsAcceptedAt);

        var entry = _store.Log.Single(static e => e.Kind == "acceptance");
        using var json = JsonDocument.Parse(entry.Json);
        var root = json.RootElement;
        Assert.Equal(FixedTerms.Document.Version, root.GetProperty("termsVersion").GetString());
        Assert.Equal(Statements.First, root.GetProperty("statement1").GetProperty("text").GetString());
        Assert.True(root.GetProperty("statement1").GetProperty("answer").GetBoolean());
        Assert.Equal(Statements.Second(_blocked.Current!), root.GetProperty("statement2").GetProperty("text").GetString());
        Assert.True(root.GetProperty("statement2").GetProperty("answer").GetBoolean());
        Assert.Equal(("eva@example.test", Net, "DE", "https://id.example.test"), (root.GetProperty("email").GetString(), root.GetProperty("ip").GetString(), root.GetProperty("ipCountry").GetString(), root.GetProperty("issuer").GetString()));
        Assert.Equal(_zitadel.UserId("eva@example.test"), entry.UserId);
        Assert.Equal(_zitadel.Time.GetUtcNow(), entry.At);
    }

    [Fact]
    public async Task Sign_up_stays_closed_without_the_issuer_that_every_acceptance_names()
    {
        var signUps = SignUps();
        Assert.True(signUps.IsOpen);

        _options.Issuer = string.Empty;

        Assert.False(signUps.IsOpen);
        Assert.Equal(SignUpVerdict.NoTerms, signUps.Evaluate(new SignUpRequest(new SignUpFacts("Eva", "Acme", "CZ", null), IPAddress.Parse(Net), "DE", All)));
        var facts = new SignUpFacts("Old Timer", null, "CZ", null);
        Assert.Equal(AcceptOutcome.Incomplete, await signUps.AcceptAsync("u1", "old@example.test", Pending.Facts | Pending.Terms | Pending.Statements, facts, All, IPAddress.Parse(Net), "DE", default));
    }

    [Fact]
    public async Task A_device_approval_waits_for_the_acceptance_like_the_browser_sign_in()
    {
        _zitadel.AddUser("dev@example.test");
        var service = Service();
        var attempt = (await service.StartAsync("dev@example.test", new SignInContext(ContextKind.Device, "ABCD-EFGH"), Net, default)).AttemptId!;
        Assert.True((await service.VerifyAsync(attempt, _mailer.Sent.Last().Code, Net, default)).Ok);

        Assert.Equal(Refusal.AcceptancePending, (await service.DecideDeviceAsync(attempt, "ABCD-EFGH", true, default)).Reason);
    }

    [Fact]
    public async Task A_person_with_no_facts_is_asked_for_them_with_the_terms_and_the_statements_before_the_sign_in_finishes()
    {
        var (service, attempt) = await VerifiedExistingAsync();

        Assert.Equal(Pending.Facts | Pending.Terms | Pending.Statements, service.PendingFor(attempt));
        Assert.Equal(Refusal.AcceptancePending, (await service.CompleteAsync(attempt, default)).Reason);

        var facts = new SignUpFacts("Old Timer", null, "CZ", null);
        Assert.Equal(AcceptOutcome.Incomplete, (await service.AcceptAsync(attempt, facts, new Ticks(true, true, false), IPAddress.Parse(Net), "DE", default)).Outcome);
        Assert.Equal(AcceptOutcome.Incomplete, (await service.AcceptAsync(attempt, null, All, IPAddress.Parse(Net), "DE", default)).Outcome);
        Assert.Empty(_store.Records);
        Assert.False((await service.CompleteAsync(attempt, default)).Ok);

        Assert.Equal(AcceptOutcome.Accepted, (await service.AcceptAsync(attempt, facts, All, IPAddress.Parse(Net), "DE", default)).Outcome);
        Assert.True((await service.CompleteAsync(attempt, default)).Ok);
        var record = Assert.Single(_store.Records);
        Assert.Equal(("old@example.test", "Old Timer", "CZ", FixedTerms.Document.Version), (record.Email, record.Name, record.Country, record.TermsVersion));
        Assert.Contains(_store.Log, static e => e.Kind == "facts_added");
        Assert.Contains(_store.Log, static e => e.Kind == "acceptance");
    }

    [Fact]
    public async Task A_new_version_of_the_terms_or_of_the_statements_or_the_list_is_asked_again_and_only_that()
    {
        var (first, attempt) = await VerifiedExistingAsync();
        await first.AcceptAsync(attempt, new SignUpFacts("Old Timer", null, "CZ", null), All, IPAddress.Parse(Net), "DE", default);
        Assert.True((await first.CompleteAsync(attempt, default)).Ok);

        // Nothing changed: not asked.
        var (same, sameAttempt) = await VerifiedExistingAsync();
        Assert.Equal(Pending.None, same.PendingFor(sameAttempt));

        // New terms: the terms only.
        _terms.Current = new TermsDocument("New terms.", "build-stage-2");
        var (newTerms, a2) = await VerifiedExistingAsync();
        Assert.Equal(Pending.Terms, newTerms.PendingFor(a2));
        Assert.Equal(AcceptOutcome.Incomplete, (await newTerms.AcceptAsync(a2, null, new Ticks(false, true, true), IPAddress.Parse(Net), "DE", default)).Outcome);
        Assert.Equal(AcceptOutcome.Accepted, (await newTerms.AcceptAsync(a2, null, new Ticks(true, false, false), IPAddress.Parse(Net), "DE", default)).Outcome);
        Assert.Equal("build-stage-2", _store.Records.Single().TermsVersion);

        // A changed list: the statements only (the list is part of what the person confirmed).
        _blocked.Current = new BlockedList(["RU", "CN", "CU"], ["crimea"]);
        var (newList, a3) = await VerifiedExistingAsync();
        Assert.Equal(Pending.Statements, newList.PendingFor(a3));
    }

    [Fact]
    public async Task No_terms_in_force_means_nobody_is_asked_to_accept_anything()
    {
        _terms.Current = null;
        var (service, attempt) = await VerifiedExistingAsync();

        Assert.Equal(Pending.None, service.PendingFor(attempt));
        Assert.True((await service.CompleteAsync(attempt, default)).Ok);
    }

    [Fact]
    public async Task A_stated_country_that_is_blocked_at_the_acceptance_step_holds_the_account()
    {
        var (service, attempt) = await VerifiedExistingAsync();

        var outcome = await service.AcceptAsync(attempt, new SignUpFacts("Ivan", null, "RU", null), All, IPAddress.Parse(Net), "DE", default);

        Assert.Equal(AcceptOutcome.Held, outcome.Outcome);
        Assert.Equal(HoldKind.Full, _store.Records.Single().Hold);
        Assert.Equal(Refusal.Held, (await service.CompleteAsync(attempt, default)).Reason);
    }
}

/// <summary>The sign-up and acceptance pages over HTTP.</summary>
public sealed class SignUpTermsPageTests : IAsyncLifetime
{
    private const string Origin = "https://login.example.test";
    private readonly FakeZitadel _zitadel = new();
    private readonly FakeMailer _mailer = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("terms-page").FullName;
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        File.WriteAllText(Path.Combine(_dir, "blocked.json"), "{\"countries\":[\"RU\",\"CN\"],\"regions\":[\"crimea\"]}");
        File.WriteAllText(Path.Combine(_dir, "terms.txt"), "The build-stage terms.\nSecond line <b>not html</b>.");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Login:PublicUrl"] = Origin,
            ["Login:CookieSecure"] = "false",
            ["Login:SignUpOpen"] = "true",
            ["Login:Issuer"] = "https://id.example.test",
            ["Login:BlockedCountriesFile"] = Path.Combine(_dir, "blocked.json"),
            ["Login:TermsFile"] = Path.Combine(_dir, "terms.txt"),
        });
        builder.Services.AddLoginPage(builder.Configuration);
        builder.Services.AddOpenScreening();
        builder.Services.AddSingleton<IZitadelApi>(_zitadel);
        builder.Services.AddSingleton<ICodeMailer>(_mailer);
        builder.Services.AddSingleton<TimeProvider>(_zitadel.Time);
        _app = builder.Build();
        _app.Services.GetRequiredService<SignInService>().MinimumStartTime = TimeSpan.Zero;
        _app.UseLoginPage();
        await _app.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        Directory.Delete(_dir, true);
    }

    private HttpClient Browser() => _app.GetTestServer().CreateClient();

    private static HttpRequestMessage Post(string path, Dictionary<string, string> form, string? cookie = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Add("Origin", Origin);
        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        return request;
    }

    private static string CookieOf(HttpResponseMessage response) => response.Headers.GetValues("Set-Cookie").First().Split(';')[0];

    private static Dictionary<string, string> Form(params string[] without)
    {
        var form = new Dictionary<string, string> { ["email"] = "eva@example.test", ["name"] = "Eva", ["organisation"] = "Acme", ["country"] = "CZ", ["terms"] = "yes", ["s1"] = "yes", ["s2"] = "yes" };
        foreach (var key in without)
        {
            form.Remove(key);
        }

        return form;
    }

    [Fact]
    public async Task The_form_shows_the_terms_link_and_both_statements_as_boxes_that_are_not_ticked()
    {
        var html = await Browser().GetStringAsync("/signup");

        Assert.Contains("href=\"/terms\"", html, StringComparison.Ordinal);
        Assert.Contains(Statements.First, html, StringComparison.Ordinal);
        Assert.Contains("any of the countries listed here: China, Russia", html, StringComparison.Ordinal);
        foreach (var name in new[] { "terms", "s1", "s2" })
        {
            var box = html[html.IndexOf($"name=\"{name}\"", StringComparison.Ordinal)..];
            Assert.DoesNotContain("checked", box[..box.IndexOf('>', StringComparison.Ordinal)], StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("terms")]
    [InlineData("s1")]
    [InlineData("s2")]
    public async Task A_sign_up_with_one_box_missing_is_refused_keeps_what_was_typed_and_creates_nobody(string missing)
    {
        var response = await Browser().SendAsync(Post("/signup", Form(missing)));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("value=\"Eva\"", body, StringComparison.Ordinal);
        Assert.False(_zitadel.HasUser("eva@example.test"));
        Assert.Equal(1, _app.Services.GetRequiredService<LoginMetrics>().Value(Refusal.NotAccepted));
    }

    [Fact]
    public async Task The_terms_page_shows_the_text_escaped()
    {
        var html = await Browser().GetStringAsync("/terms");

        Assert.Contains("The build-stage terms.", html, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;not html&lt;/b&gt;", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_person_who_signs_in_with_no_facts_is_sent_to_the_acceptance_page_and_only_a_ticked_form_finishes_the_sign_in()
    {
        _zitadel.AddUser("old@example.test");
        var http = Browser();
        var start = await http.SendAsync(Post("/start", new() { ["email"] = "old@example.test", ["kind"] = "auth", ["value"] = "V2_abc" }));
        var cookie = CookieOf(start);

        // The code alone does not finish it: the browser is sent to the acceptance page.
        var verified = await http.SendAsync(Post("/code", new() { ["code"] = _mailer.Sent.Single().Code }, cookie));
        Assert.Equal(HttpStatusCode.Redirect, verified.StatusCode);
        Assert.Equal("/accept", verified.Headers.Location?.OriginalString);

        using var get = new HttpRequestMessage(HttpMethod.Get, "/accept");
        get.Headers.Add("Cookie", cookie);
        var page = await (await http.SendAsync(get)).Content.ReadAsStringAsync();
        Assert.Contains("name=\"country\"", page, StringComparison.Ordinal);
        Assert.Contains(Statements.First, page, StringComparison.Ordinal);

        // Other routes cannot stand in for it, whatever fields they are sent.
        var sneaky = await http.SendAsync(Post("/code", new() { ["code"] = _mailer.Sent.Single().Code, ["terms"] = "yes", ["s1"] = "yes", ["s2"] = "yes", ["country"] = "CZ", ["name"] = "X" }, cookie));
        Assert.NotEqual("https://console.example.test/callback?code=abc", sneaky.Headers.Location?.OriginalString);
        Assert.Empty(_app.Services.GetRequiredService<InMemorySignUpStore>().Records);

        var half = await http.SendAsync(Post("/accept", new() { ["name"] = "Old Timer", ["individual"] = "yes", ["country"] = "CZ", ["terms"] = "yes", ["s1"] = "yes" }, cookie));
        Assert.Equal(HttpStatusCode.BadRequest, half.StatusCode);

        var done = await http.SendAsync(Post("/accept", new() { ["name"] = "Old Timer", ["individual"] = "yes", ["country"] = "CZ", ["terms"] = "yes", ["s1"] = "yes", ["s2"] = "yes" }, cookie));
        Assert.Equal(HttpStatusCode.Redirect, done.StatusCode);
        Assert.Equal("https://console.example.test/callback?code=abc", done.Headers.Location?.OriginalString);
        Assert.Equal("CZ", _app.Services.GetRequiredService<InMemorySignUpStore>().Records.Single().Country);
    }

    [Fact]
    public async Task The_acceptance_page_is_not_there_without_a_confirmed_sign_in_and_refuses_a_form_from_elsewhere()
    {
        var http = Browser();
        Assert.Equal("/", (await http.GetAsync("/accept")).Headers.Location?.OriginalString);

        _zitadel.AddUser("old@example.test");
        var cookie = CookieOf(await http.SendAsync(Post("/start", new() { ["email"] = "old@example.test", ["kind"] = "none", ["value"] = string.Empty })));
        // The code was not entered yet.
        Assert.Equal("/", (await http.SendAsync(Post("/accept", new() { ["terms"] = "yes" }, cookie))).Headers.Location?.OriginalString);

        using var foreign = Post("/accept", new() { ["terms"] = "yes" }, cookie);
        foreign.Headers.Remove("Origin");
        foreign.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(foreign)).StatusCode);
    }
}
