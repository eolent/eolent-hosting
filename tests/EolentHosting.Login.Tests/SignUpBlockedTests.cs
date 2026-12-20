using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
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

/// <summary>The blocked countries: the list, the refusals at sign-up, and the recheck of existing accounts when the list changes.</summary>
public sealed class SignUpBlockedTests
{
    private const string Net = "203.0.113.7";
    private static readonly string[] NotBlocked = ["RS", "BA", "XK", "ME", "MK", "AL", "UA", "CZ", "US", "GB"];

    private readonly FakeZitadel _zitadel = new();
    private readonly FakeMailer _mailer = new();
    private readonly LoginMetrics _metrics = new();
    private readonly InMemorySignUpStore _store;
    private readonly FixedBlocked _blocked = new();
    private readonly LoginOptions _options = new() { PublicUrl = "https://login.example.test", SignUpOpen = true, Issuer = "https://id.example.test" };
    private string? _ipCountry = "DE";

    public SignUpBlockedTests() => _store = new InMemorySignUpStore(_zitadel.Time);

    private SignUpService SignUps() => new(_store, _store, new FixedIpCountry(_ipCountry), _blocked, new FixedTerms(FixedTerms.Document), Options.Create(_options), _zitadel.Time, NullLogger<SignUpService>.Instance);

    private SignInService Service() => new(_zitadel, _mailer, _metrics, Options.Create(_options), _zitadel.Time, NullLogger<SignInService>.Instance, SignUps()) { MinimumStartTime = TimeSpan.Zero };

    private static SignUpRequest Request(string country, string? region = null, string? ipCountry = "DE") => new(new SignUpFacts("Eva", "Acme", country, region), IPAddress.Parse(Net), ipCountry, new Ticks(true, true, true));

    [Fact]
    public void A_list_file_is_read_and_a_typo_or_a_broken_file_gives_no_list()
    {
        Assert.Equal(["CN", "RU"], FileBlockedCountries.Parse("{\"countries\":[\"ru\",\"CN\"],\"regions\":[\"Crimea\"]}")!.Countries.Order());
        Assert.Null(FileBlockedCountries.Parse("{\"countries\":[\"RU\",\"XX\"]}"));
        Assert.Null(FileBlockedCountries.Parse("{\"countries\":[\"RU\"],\"regions\":[\"narnia\"]}"));
        Assert.Null(FileBlockedCountries.Parse("{\"countries\":[\"RU\"],\"regions\":[\"other\"]}"));
        Assert.Null(FileBlockedCountries.Parse("{\"regions\":[]}"));
        Assert.Null(FileBlockedCountries.Parse("not json"));
        Assert.Null(FileBlockedCountries.Parse("{\"countries\":[1]}"));
        Assert.Null(FileBlockedCountries.Parse("{\"countries\":[\"RU\"],\"regions\":[{}]}"));
    }

    [Fact]
    public void The_shipped_list_holds_the_agreed_countries_and_the_occupied_regions()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "deploy", "login", "blocked-countries.json")))
        {
            directory = directory.Parent;
        }

        var list = FileBlockedCountries.Parse(File.ReadAllText(Path.Combine(directory!.FullName, "deploy", "login", "blocked-countries.json")))!;

        string[] expected = ["RU", "BY", "IR", "KP", "CN", "HK", "MO", "AF", "MM", "CF", "CU", "CD", "ET", "IQ", "LB", "LY", "ML", "NI", "SO", "SS", "SD", "SY", "VE", "YE"];
        Assert.Equal(expected.Order(), list.Countries.Order());
        Assert.Equal(["crimea", "donetsk", "kherson", "luhansk", "sevastopol", "zaporizhzhia"], list.Regions.Order());
        // The Western Balkans and Ukraine itself are not blocked.
        Assert.Empty(list.Countries.Intersect(NotBlocked));
    }

    [Fact]
    public void The_version_follows_the_content_and_nothing_else()
    {
        var a = new BlockedList(["RU", "CN"], ["crimea"]);
        Assert.Equal(a.Version, new BlockedList(["cn", "ru"], ["Crimea"]).Version);
        Assert.NotEqual(a.Version, new BlockedList(["RU", "CN", "CU"], ["crimea"]).Version);
        Assert.NotEqual(a.Version, new BlockedList(["RU", "CN"], []).Version);
    }

    [Fact]
    public async Task The_file_is_read_again_when_it_changes_without_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), "blocked-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, "{\"countries\":[\"RU\"]}");
            var file = new FileBlockedCountries(path, _zitadel.Time);
            Assert.Equal(["RU"], file.Current!.Countries);

            File.WriteAllText(path, "{\"countries\":[\"RU\",\"CU\"]}");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            _zitadel.Time.Advance(TimeSpan.FromSeconds(11));
            Assert.Equal(["CU", "RU"], file.Current!.Countries.Order());

            // A file that breaks keeps the list that was loaded.
            File.WriteAllText(path, "oops");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
            _zitadel.Time.Advance(TimeSpan.FromSeconds(11));
            Assert.Equal(["CU", "RU"], file.Current!.Countries.Order());
        }
        finally
        {
            File.Delete(path);
            await Task.CompletedTask;
        }
    }

    [Fact]
    public void The_stated_country_the_occupied_regions_and_the_ip_country_are_each_refused_and_the_rest_allowed()
    {
        var signUps = SignUps();

        Assert.Equal(SignUpVerdict.BlockedCountry, signUps.Evaluate(Request("RU")));
        Assert.Equal(SignUpVerdict.BlockedRegion, signUps.Evaluate(Request("UA", "crimea")));
        Assert.Equal(SignUpVerdict.BlockedRegion, signUps.Evaluate(Request("UA", "donetsk")));
        Assert.Equal(SignUpVerdict.Allowed, signUps.Evaluate(Request("UA", "other")));
        Assert.Equal(SignUpVerdict.BlockedIp, signUps.Evaluate(Request("CZ", ipCountry: "CN")));
        Assert.Equal(SignUpVerdict.Allowed, signUps.Evaluate(Request("CZ", ipCountry: null)));
        Assert.Equal(SignUpVerdict.Allowed, signUps.Evaluate(Request("CZ")));

        _blocked.Current = null;
        Assert.Equal(SignUpVerdict.NoList, signUps.Evaluate(Request("CZ")));
        Assert.False(signUps.IsOpen);
    }

    [Fact]
    public async Task A_refusal_is_recorded_with_the_country_and_the_address_but_no_name()
    {
        var verdict = await SignUps().CheckAsync(Request("RU", ipCountry: "RU"), default);

        Assert.Equal(SignUpVerdict.BlockedCountry, verdict);
        var entry = Assert.Single(_store.Log);
        Assert.Equal("refused", entry.Kind);
        Assert.Contains("\"country\":\"RU\"", entry.Json, StringComparison.Ordinal);
        Assert.Contains(Net, entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("Eva", entry.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("Acme", entry.Json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_sign_in_itself_creates_nobody_from_a_blocked_country_even_if_the_form_check_was_skipped()
    {
        await Service().StartAsync("eva@example.test", SignInContext.None, Net, default, Request("RU"));

        Assert.False(_zitadel.HasUser("eva@example.test"));
        Assert.Empty(_store.Records);
    }

    [Fact]
    public async Task Adding_a_country_holds_the_existing_accounts_from_it_once_and_a_held_account_cannot_sign_in()
    {
        await Service().StartAsync("eva@example.test", SignInContext.None, Net, default, Request("CZ"));
        await Service().StartAsync("li@example.test", SignInContext.None, Net, default, Request("CZ"));
        _store.Records.Single(r => r.Email == "li@example.test").Country = "SG";
        var signUps = SignUps();

        // The list as it is does not hold anybody; the first pass records that it was applied.
        Assert.Equal(0, await signUps.RecheckBlockedAsync(default));
        Assert.Equal(-1, await signUps.RecheckBlockedAsync(default));

        _blocked.Current = new BlockedList(["RU", "CN", "CZ"], ["crimea", "donetsk"]);
        Assert.Equal(1, await signUps.RecheckBlockedAsync(default));
        Assert.Equal(-1, await signUps.RecheckBlockedAsync(default));

        var held = _store.Records.Single(r => r.Email == "eva@example.test");
        Assert.Equal((HoldKind.Full, "blocked_country"), (held.Hold, held.HoldReason));
        Assert.Equal(HoldKind.None, _store.Records.Single(r => r.Email == "li@example.test").Hold);
        Assert.Contains(_store.Log, e => e.Kind == "held" && e.UserId == held.UserId);

        // The held person gets the code, but the sign-in is refused at the end.
        var service = Service();
        var attempt = (await service.StartAsync("eva@example.test", SignInContext.None, Net, default)).AttemptId!;
        Assert.True((await service.VerifyAsync(attempt, _mailer.Sent.Last().Code, Net, default)).Ok);
        var done = await service.CompleteAsync(attempt, default);
        Assert.False(done.Ok);
        Assert.Equal(Refusal.Held, done.Reason);

        // The other account is not held. The list changed, so the statements (which name the list) are asked again before it signs in.
        var other = (await service.StartAsync("li@example.test", SignInContext.None, Net, default)).AttemptId!;
        Assert.True((await service.VerifyAsync(other, _mailer.Sent.Last().Code, Net, default)).Ok);
        Assert.Equal(Pending.Statements, service.PendingFor(other));
        Assert.Equal(Refusal.AcceptancePending, (await service.CompleteAsync(other, default)).Reason);
        Assert.Equal(AcceptOutcome.Accepted, (await service.AcceptAsync(other, null, new Ticks(false, true, true), IPAddress.Parse(Net), "DE", default)).Outcome);
        Assert.True((await service.CompleteAsync(other, default)).Ok);
    }
}

/// <summary>The refusals over HTTP.</summary>
public sealed class SignUpBlockedPageTests : IAsyncLifetime
{
    private const string Origin = "https://login.example.test";
    private readonly FakeZitadel _zitadel = new();
    private readonly FakeMailer _mailer = new();
    private readonly string _file = Path.Combine(Path.GetTempPath(), "blocked-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly string _terms = Path.Combine(Path.GetTempPath(), "terms-" + Guid.NewGuid().ToString("N") + ".txt");
    private WebApplication _app = null!;

    public async Task InitializeAsync()
    {
        File.WriteAllText(_file, "{\"countries\":[\"RU\",\"CN\"],\"regions\":[\"crimea\"]}");
        File.WriteAllText(_terms, "The build-stage terms.");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Login:PublicUrl"] = Origin, ["Login:CookieSecure"] = "false", ["Login:SignUpOpen"] = "true", ["Login:Issuer"] = "https://id.example.test", ["Login:BlockedCountriesFile"] = _file, ["Login:ContactAddress"] = "hello@example.test", ["Login:TermsFile"] = _terms });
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
        File.Delete(_file);
        File.Delete(_terms);
    }

    private async Task<HttpResponseMessage> PostAsync(string country, string? region = null)
    {
        var form = new Dictionary<string, string> { ["email"] = "eva@example.test", ["name"] = "Eva", ["organisation"] = "Acme", ["country"] = country, ["terms"] = "yes", ["s1"] = "yes", ["s2"] = "yes" };
        if (region is not null)
        {
            form["region"] = region;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "/signup") { Content = new FormUrlEncodedContent(form) };
        request.Headers.Add("Origin", Origin);
        return await _app.GetTestServer().CreateClient().SendAsync(request);
    }

    [Theory]
    [InlineData("RU", null)]
    [InlineData("CN", null)]
    [InlineData("UA", "crimea")]
    public async Task A_blocked_country_or_region_is_refused_with_a_plain_text_and_creates_nothing(string country, string? region)
    {
        var response = await PostAsync(country, region);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("We cannot provide the service", body, StringComparison.Ordinal);
        Assert.Contains("hello@example.test", body, StringComparison.Ordinal);
        Assert.False(_zitadel.HasUser("eva@example.test"));
        Assert.Empty(_mailer.Sent);
        Assert.Equal(1, _app.Services.GetRequiredService<LoginMetrics>().Value(Refusal.BlockedCountry));
        Assert.Contains(_app.Services.GetRequiredService<InMemorySignUpStore>().Log, static e => e.Kind == "refused");
    }

    [Fact]
    public async Task An_allowed_country_signs_up()
    {
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("CZ")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync("UA", "other")).StatusCode);
    }
}
