using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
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

/// <summary>An IP list that gives every address the same country.</summary>
internal sealed class FixedIpCountry(string? country) : IIpCountryLookup
{
    public string? CountryOf(IPAddress address) => country;
}

/// <summary>Terms in force (or none) that the tests set.</summary>
internal sealed class FixedTerms(TermsDocument? terms = null) : ITermsSource
{
    public static TermsDocument Document { get; } = new("The build-stage terms.", "build-stage-1");

    public TermsDocument? Current { get; set; } = terms;
}

/// <summary>A blocked list the tests set.</summary>
internal sealed class FixedBlocked(BlockedList? list = null) : IBlockedCountries
{
    public BlockedList? Current { get; set; } = list ?? new BlockedList(["RU", "CN"], ["crimea", "donetsk"]);
}

/// <summary>S1: the facts a sign-up asks for, the IP country list, and where the facts are kept.</summary>
public sealed class SignUpTests
{
    private const string Net = "203.0.113.7";

    private readonly FakeZitadel _zitadel = new();
    private readonly FakeMailer _mailer = new();
    private readonly LoginMetrics _metrics = new();
    private readonly InMemorySignUpStore _store;
    private readonly LoginOptions _options = new() { PublicUrl = "https://login.example.test", SignUpOpen = true, Issuer = "https://id.example.test" };

    public SignUpTests() => _store = new InMemorySignUpStore(_zitadel.Time);

    private SignInService Service()
        => new(_zitadel, _mailer, _metrics, Options.Create(_options), _zitadel.Time, NullLogger<SignInService>.Instance, new SignUpService(_store, _store, new FixedIpCountry("DE"), new FixedBlocked(), new FixedTerms(FixedTerms.Document), Options.Create(_options), _zitadel.Time, NullLogger<SignUpService>.Instance)) { MinimumStartTime = TimeSpan.Zero };

    [Fact]
    public void Facts_need_a_name_an_organisation_or_individual_and_a_country_on_the_list()
    {
        Assert.Equal(FactsError.Name, SignUpFactsParser.Parse(" ", "Acme", false, "CZ", null).Error);
        Assert.Equal(FactsError.Organisation, SignUpFactsParser.Parse("Eva", null, false, "CZ", null).Error);
        Assert.Equal(FactsError.Organisation, SignUpFactsParser.Parse("Eva", "Acme", true, "CZ", null).Error);
        Assert.Equal(FactsError.NoCountry, SignUpFactsParser.Parse("Eva", "Acme", false, "", null).Error);
        Assert.Equal(FactsError.NoCountry, SignUpFactsParser.Parse("Eva", "Acme", false, null, null).Error);
        Assert.Equal(FactsError.BadCountry, SignUpFactsParser.Parse("Eva", "Acme", false, "ZZ", null).Error);
        Assert.Equal(FactsError.Name, SignUpFactsParser.Parse(new string('x', 121), "Acme", false, "CZ", null).Error);
        Assert.Equal(FactsError.Name, SignUpFactsParser.Parse("Eva\u0007", "Acme", false, "CZ", null).Error);

        var ok = SignUpFactsParser.Parse("  Eva   Nováková ", "Acme  s.r.o.", false, "cz", "crimea").Facts!;
        Assert.Equal(new SignUpFacts("Eva Nováková", "Acme s.r.o.", "CZ", null), ok);
        Assert.Equal("Acme s.r.o.", ok.SubjectName);

        var individual = SignUpFactsParser.Parse("Eva", null, true, "CZ", null).Facts!;
        Assert.Null(individual.Organisation);
        Assert.Equal("Eva", individual.SubjectName);
    }

    [Fact]
    public void Ukraine_needs_a_region()
    {
        Assert.Equal(FactsError.BadRegion, SignUpFactsParser.Parse("Eva", "Acme", false, "UA", null).Error);
        Assert.Equal(FactsError.BadRegion, SignUpFactsParser.Parse("Eva", "Acme", false, "UA", "narnia").Error);
        Assert.Equal("kherson", SignUpFactsParser.Parse("Eva", "Acme", false, "UA", "Kherson").Facts!.Region);
    }

    [Fact]
    public void Every_listed_country_has_a_code_and_a_name_and_the_plans_countries_are_there()
    {
        Assert.True(Countries.All.Count >= 249);
        Assert.All(Countries.All, static c => Assert.Matches("^[A-Z]{2}$", c.Code));
        foreach (var code in new[] { "RU", "BY", "IR", "KP", "CN", "HK", "MO", "AF", "MM", "CF", "CU", "CD", "ET", "IQ", "LB", "LY", "ML", "NI", "SO", "SS", "SD", "SY", "VE", "YE", "UA", "CZ", "US", "GB", "XK" })
        {
            Assert.NotNull(Countries.Normalize(code));
        }
    }

    [Fact]
    public void The_ip_list_finds_the_country_of_v4_v6_and_mapped_addresses_and_nothing_for_a_gap()
    {
        var csv = string.Join('\n', "1.0.0.0,1.0.0.255,AU", "\"1.0.1.0\",\"1.0.3.255\",\"CN\"", "10.0.0.0,10.255.255.255,ZZ", "2001:db8::,2001:db8:ffff:ffff:ffff:ffff:ffff:ffff,CZ", "not a line", "203.0.113.0,203.0.113.255,DE");
        var tables = FileIpCountry.Read(new StringReader(csv));

        Assert.Equal("AU", tables.Lookup(IPAddress.Parse("1.0.0.7")));
        Assert.Equal("CN", tables.Lookup(IPAddress.Parse("1.0.2.1")));
        Assert.Equal("DE", tables.Lookup(IPAddress.Parse("203.0.113.7")));
        Assert.Equal("DE", tables.Lookup(IPAddress.Parse("::ffff:203.0.113.7")));
        Assert.Equal("CZ", tables.Lookup(IPAddress.Parse("2001:db8:1::5")));
        Assert.Null(tables.Lookup(IPAddress.Parse("1.0.4.1")));
        Assert.Null(tables.Lookup(IPAddress.Parse("0.0.0.1")));
        Assert.Null(tables.Lookup(IPAddress.Parse("10.1.1.1")));
        Assert.Null(tables.Lookup(IPAddress.Parse("2001:db9::1")));
    }

    [Fact]
    public void The_ip_list_is_read_from_a_gzip_file_and_a_missing_file_means_no_country()
    {
        var directory = Directory.CreateTempSubdirectory("iplist");
        try
        {
            var path = Path.Combine(directory.FullName, "list.csv.gz");
            using (var file = File.Create(path))
            using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            {
                gzip.Write(Encoding.UTF8.GetBytes("198.51.100.0,198.51.100.255,JP\n"));
            }

            Assert.Equal("JP", new FileIpCountry(path, TimeProvider.System).CountryOf(IPAddress.Parse("198.51.100.9")));
            Assert.Null(new FileIpCountry(Path.Combine(directory.FullName, "missing.csv"), TimeProvider.System).CountryOf(IPAddress.Parse("198.51.100.9")));
            var corrupt = Path.Combine(directory.FullName, "corrupt.csv.gz");
            File.WriteAllText(corrupt, "this is not gzip");
            Assert.Null(new FileIpCountry(corrupt, TimeProvider.System).CountryOf(IPAddress.Parse("198.51.100.9")));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task A_new_account_keeps_the_facts_and_the_sign_up_address_with_its_country()
    {
        var facts = new SignUpFacts("Eva Nováková", "Acme s.r.o.", "CZ", null);
        var started = await Service().StartAsync("eva@example.test", SignInContext.None, Net, default, new SignUpRequest(facts, IPAddress.Parse(Net), "DE", new Ticks(true, true, true)));

        Assert.NotNull(started.AttemptId);
        var record = Assert.Single(_store.Records);
        Assert.Equal(_zitadel.UserId("eva@example.test"), record.UserId);
        Assert.Equal("eva@example.test", record.Email);
        Assert.Equal(("Eva Nováková", "Acme s.r.o.", "CZ"), (record.Name, record.Organisation, record.Country));
        Assert.Equal((Net, "DE"), (record.SignUpIp, record.IpCountry));
        Assert.Equal(["acceptance", "signup"], _store.Log.Select(static e => e.Kind));
        Assert.All(_store.Log, e => Assert.Equal(record.UserId, e.UserId));
        Assert.Equal((FixedTerms.Document.Version, true), (record.TermsVersion, record.StatementsVersion is not null));
    }

    [Fact]
    public async Task A_known_address_on_the_sign_up_form_signs_in_and_changes_no_facts()
    {
        _zitadel.AddUser("eva@example.test");
        var facts = new SignUpFacts("Someone Else", null, "FR", null);

        var started = await Service().StartAsync("eva@example.test", SignInContext.None, Net, default, new SignUpRequest(facts, IPAddress.Parse(Net), null, new Ticks(true, true, true)));

        Assert.NotNull(started.AttemptId);
        Assert.Single(_mailer.Sent);
        Assert.Empty(_store.Records);
        Assert.DoesNotContain("create-person", _zitadel.Calls);
    }

    [Fact]
    public async Task When_the_facts_cannot_be_kept_no_code_is_mailed_for_the_new_account()
    {
        var failing = new FailingStore(_zitadel.Time);
        var service = new SignInService(_zitadel, _mailer, _metrics, Options.Create(_options), _zitadel.Time, NullLogger<SignInService>.Instance, new SignUpService(failing, failing, new FixedIpCountry("DE"), new FixedBlocked(), new FixedTerms(FixedTerms.Document), Options.Create(_options), _zitadel.Time, NullLogger<SignUpService>.Instance)) { MinimumStartTime = TimeSpan.Zero };

        var started = await service.StartAsync("eva@example.test", SignInContext.None, Net, default, new SignUpRequest(new SignUpFacts("Eva", null, "CZ", null), IPAddress.Parse(Net), "DE", new Ticks(true, true, true)));

        Assert.NotNull(started.AttemptId);
        Assert.Empty(_mailer.Sent);
    }

    [Fact]
    public async Task No_account_is_created_while_sign_up_is_closed_even_with_the_facts()
    {
        _options.SignUpOpen = false;
        await Service().StartAsync("eva@example.test", SignInContext.None, Net, default, new SignUpRequest(new SignUpFacts("Eva", null, "CZ", null), IPAddress.Parse(Net), null, new Ticks(true, true, true)));

        Assert.False(_zitadel.HasUser("eva@example.test"));
        Assert.Empty(_store.Records);
    }
}

/// <summary>The sign-up form over HTTP.</summary>
public sealed class SignUpPageTests : IAsyncLifetime
{
    private const string Origin = "https://login.example.test";
    private readonly FakeZitadel _zitadel = new();
    private readonly FakeMailer _mailer = new();
    private static readonly string BlockedFile = WriteBlockedFile();
    private static readonly string TermsFile = WriteTermsFile();

    private static string WriteTermsFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "terms-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, "The build-stage terms.");
        return path;
    }
    private WebApplication _app = null!;

    private static string WriteBlockedFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "blocked-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{\"countries\":[\"RU\",\"CN\"],\"regions\":[\"crimea\",\"sevastopol\",\"donetsk\",\"luhansk\",\"zaporizhzhia\",\"kherson\"]}");
        return path;
    }

    public async Task InitializeAsync() => _app = await StartAsync(open: true);

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private async Task<WebApplication> StartAsync(bool open)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Login:PublicUrl"] = Origin, ["Login:CookieSecure"] = "false", ["Login:SignUpOpen"] = open ? "true" : "false", ["Login:Issuer"] = "https://id.example.test", ["Login:BlockedCountriesFile"] = BlockedFile, ["Login:TermsFile"] = TermsFile });
        builder.Services.AddLoginPage(builder.Configuration);
        builder.Services.AddOpenScreening();
        builder.Services.AddSingleton<IZitadelApi>(_zitadel);
        builder.Services.AddSingleton<ICodeMailer>(_mailer);
        builder.Services.AddSingleton<TimeProvider>(_zitadel.Time);
        var app = builder.Build();
        app.Services.GetRequiredService<SignInService>().MinimumStartTime = TimeSpan.Zero;
        app.UseLoginPage();
        await app.StartAsync();
        return app;
    }

    private static async Task<HttpResponseMessage> PostAsync(WebApplication app, string path, Dictionary<string, string> form)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) };
        request.Headers.Add("Origin", Origin);
        return await app.GetTestServer().CreateClient().SendAsync(request);
    }

    private static Dictionary<string, string> Form(string country = "CZ") => new() { ["email"] = "eva@example.test", ["name"] = "Eva", ["organisation"] = "Acme", ["country"] = country, ["terms"] = "yes", ["s1"] = "yes", ["s2"] = "yes" };

    [Fact]
    public async Task A_sign_up_without_a_country_is_refused_and_creates_nothing()
    {
        var response = await PostAsync(_app, "/signup", Form(country: string.Empty));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(_zitadel.HasUser("eva@example.test"));
        Assert.Empty(_mailer.Sent);
    }

    [Fact]
    public async Task A_complete_sign_up_creates_the_account_and_mails_the_code()
    {
        var response = await PostAsync(_app, "/signup", Form());

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/code", response.Headers.Location?.OriginalString);
        Assert.True(_zitadel.HasUser("eva@example.test"));
        Assert.Single(_mailer.Sent);
    }

    [Fact]
    public async Task The_form_is_not_there_while_sign_up_is_closed()
    {
        await using var closed = await StartAsync(open: false);

        Assert.Equal(HttpStatusCode.NotFound, (await closed.GetTestServer().CreateClient().GetAsync("/signup")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync(closed, "/signup", Form())).StatusCode);
        Assert.False(_zitadel.HasUser("eva@example.test"));
    }

    [Theory]
    [InlineData("crimea")]
    [InlineData("sevastopol")]
    [InlineData("donetsk")]
    [InlineData("luhansk")]
    [InlineData("zaporizhzhia")]
    [InlineData("kherson")]
    public async Task An_occupied_region_of_ukraine_is_refused_before_anything_is_created(string region)
    {
        var form = Form(country: "UA");
        form["region"] = region;

        var response = await PostAsync(_app, "/signup", form);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.False(_zitadel.HasUser("eva@example.test"));
        Assert.Empty(_mailer.Sent);

        form["region"] = "other";
        Assert.Equal(HttpStatusCode.Redirect, (await PostAsync(_app, "/signup", form)).StatusCode);
    }

    [Fact]
    public async Task The_plain_sign_in_start_never_creates_an_account()
    {
        await PostAsync(_app, "/start", new() { ["email"] = "eva@example.test", ["kind"] = "none", ["value"] = string.Empty });

        Assert.False(_zitadel.HasUser("eva@example.test"));
    }
}

/// <summary>A store that cannot save.</summary>
internal sealed class FailingStore(TimeProvider time) : ISignUpStore, IComplianceLog
{
    private readonly InMemorySignUpStore _inner = new(time);

    public Task SaveAsync(SignUpRecord record, System.Threading.CancellationToken cancellationToken) => throw new InvalidOperationException("down");

    public Task<SignUpRecord?> FindAsync(string userId, System.Threading.CancellationToken cancellationToken) => _inner.FindAsync(userId, cancellationToken);

    public Task AppendAsync(string kind, string? userId, object details, System.Threading.CancellationToken cancellationToken) => throw new InvalidOperationException("down");

    public Task<IReadOnlyList<SignUpRecord>> ListAsync(CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    public Task<bool> SetHoldAsync(string userId, HoldKind hold, string? reason, DateTimeOffset at, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    public Task<ComplianceRecord?> LatestAsync(string kind, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    public Task<IReadOnlyList<ComplianceRecord>> ForAsync(string? userId, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    public Task<bool> SetAcceptanceAsync(string userId, string? termsVersion, string? statementsVersion, DateTimeOffset at, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }
}
