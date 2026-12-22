using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using EolentHosting.Login.SignIn;
using EolentHosting.Login.SignUp;
using EolentHosting.Login.SignUp.Screening;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EolentHosting.Login.Tests;

internal sealed class FailingCases : IScreeningCases
{
    public Task<bool> AddAsync(ScreeningCase screeningCase, System.Threading.CancellationToken cancellationToken) => throw new InvalidOperationException("database down");

    public Task<ScreeningCase?> FindAsync(Guid id, System.Threading.CancellationToken cancellationToken) => throw new InvalidOperationException("database down");

    public Task<IReadOnlyList<ScreeningCase>> ListAsync(string? userId, System.Threading.CancellationToken cancellationToken) => throw new InvalidOperationException("database down");

    public Task<bool> ExistsAsync(string userId, string list, string entryId, System.Threading.CancellationToken cancellationToken) => throw new InvalidOperationException("database down");

    public Task<bool> DecideAsync(Guid id, CaseStatus status, string by, string? note, DateTimeOffset at, System.Threading.CancellationToken cancellationToken) => throw new InvalidOperationException("database down");
}

internal sealed class FixedLists(LoadedLists? lists) : IScreeningLists
{
    public LoadedLists? Current { get; set; } = lists;
}

/// <summary>Screening in the sign-up flow: the hold, the cases, the rechecks, the decisions and the queue.</summary>
public sealed class ScreeningFlowTests : IDisposable
{
    private const string Net = "203.0.113.7";

    private static readonly Ticks All = new(true, true, true);
    private readonly string _dir = Directory.CreateTempSubdirectory("screening-flow").FullName;
    private readonly FakeZitadel _zitadel = new();
    private readonly FakeMailer _mailer = new();
    private readonly LoginMetrics _metrics = new();
    private readonly InMemorySignUpStore _store;
    private readonly InMemoryScreeningCases _cases = new();
    private readonly FixedLists _lists;
    private readonly LoginOptions _options = new() { PublicUrl = "https://login.example.test", SignUpOpen = true, Issuer = "https://id.example.test" };

    public ScreeningFlowTests()
    {
        _store = new InMemorySignUpStore(_zitadel.Time);
        _lists = new FixedLists(Load());
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private ScreeningService Screening() => new(_store, _store, _cases, _lists, _metrics, _zitadel.Time, NullLogger<ScreeningService>.Instance);

    private SignUpService SignUps(ScreeningService? screening = null, PrivacyNotice? privacy = null)
        => new(_store, _store, new FixedIpCountry("DE"), new FixedBlocked(), new FixedTerms(FixedTerms.Document), Options.Create(_options), _zitadel.Time, NullLogger<SignUpService>.Instance, screening ?? Screening(), privacy);

    private SignInService Service(SignUpService signUps) => new(_zitadel, _mailer, _metrics, Options.Create(_options), _zitadel.Time, NullLogger<SignInService>.Instance, signUps) { MinimumStartTime = TimeSpan.Zero };

    private static SignUpRequest Request(string name, string? organisation = null, string country = "CZ") => new(new SignUpFacts(name, organisation, country, null), IPAddress.Parse(Net), "DE", All);

    private LoadedLists Load()
    {
        File.WriteAllText(Path.Combine(_dir, "uk.xml"), ScreeningTests.UkXml);
        File.WriteAllText(Path.Combine(_dir, "eu.xml"), ScreeningTests.EuXml);
        File.WriteAllText(Path.Combine(_dir, "sdn.csv"), ScreeningTests.SdnCsv);
        File.WriteAllText(Path.Combine(_dir, "alt.csv"), ScreeningTests.AltCsv);
        File.WriteAllText(Path.Combine(_dir, "add.csv"), ScreeningTests.AddCsv);
        return ListLoader.Load(_dir, new ListLoader.Minimums(1, 1, 1));
    }

    private async Task<SignUpRecord> AccountAsync(string id, string name, string? organisation = null, string country = "CZ")
    {
        var record = new SignUpRecord { UserId = id, Email = id + "@example.test", Name = name, Organisation = organisation, Country = country, SignUpIp = Net, CreatedAt = _zitadel.Time.GetUtcNow() };
        await _store.SaveAsync(record, default);
        return record;
    }

    [Fact]
    public async Task A_sign_up_with_a_listed_name_creates_the_account_held_fully_with_a_case_and_mails_no_code()
    {
        var signUps = SignUps();
        var service = Service(signUps);

        var result = await service.StartAsync("putin@example.test", SignInContext.None, Net, default, Request("Vladimir Putin"));

        Assert.NotNull(result.AttemptId);
        Assert.Empty(_mailer.Sent);
        var record = Assert.Single(await _store.ListAsync(default));
        Assert.Equal((HoldKind.Full, "screening_match"), (record.Hold, record.HoldReason));
        var cases = await _cases.ListAsync(record.UserId, default);
        Assert.NotEmpty(cases);
        Assert.All(cases, c => Assert.Equal(("person", CaseStatus.Open, "signup"), (c.Subject, c.Status, c.Stage)));
        Assert.Contains(cases, c => c.Exact);
        Assert.Contains(cases, c => c.SameCountry == false);
        Assert.Contains(await Records("screened"), r => r.UserId == record.UserId);
    }

    [Fact]
    public async Task A_screening_that_fails_at_sign_up_holds_the_account_and_mails_no_code_and_a_later_pass_screens_it()
    {
        var lists = new FixedLists(Load());
        var broken = new ScreeningService(_store, _store, new FailingCases(), lists, _metrics, _zitadel.Time, NullLogger<ScreeningService>.Instance);
        var service = Service(SignUps(broken));

        await service.StartAsync("putin@example.test", SignInContext.None, Net, default, Request("Vladimir Putin"));

        Assert.Empty(_mailer.Sent);
        var record = Assert.Single(await _store.ListAsync(default));
        Assert.Equal((HoldKind.Full, "screening_error"), Hold(record));
        var healthy = Screening();
        await healthy.RecheckAsync(default);
        Assert.Equal(HoldKind.Full, (await _store.FindAsync(record.UserId, default))!.Hold);
        Assert.NotEmpty(await healthy.QueueAsync(default));
    }

    [Fact]
    public async Task A_clean_sign_up_is_not_held_and_gets_its_code()
    {
        var service = Service(SignUps());

        await service.StartAsync("eva@example.test", SignInContext.None, Net, default, Request("Eva Novakova", "Acme Software Ltd"));

        Assert.Single(_mailer.Sent);
        Assert.Equal(HoldKind.None, Assert.Single(await _store.ListAsync(default)).Hold);
        Assert.Empty(await _cases.ListAsync(null, default));
    }

    [Fact]
    public async Task An_account_made_since_the_last_pass_is_screened_even_when_the_lists_did_not_change()
    {
        var screening = Screening();
        await screening.RecheckAsync(default);
        _zitadel.Time.Advance(TimeSpan.FromMinutes(1));
        await AccountAsync("late", "Vladimir Putin");

        Assert.Equal(1, await screening.RecheckAsync(default));
        Assert.Equal(HoldKind.Full, (await _store.FindAsync("late", default))!.Hold);
    }

    [Fact]
    public async Task A_failed_screening_hold_is_narrowed_by_a_possible_match_and_never_released_while_a_case_is_open()
    {
        var screening = Screening();
        await AccountAsync("e", "Vladimir Vladimirovic Putin");
        await AccountAsync("f", "Eva Novakova");
        var now = _zitadel.Time.GetUtcNow();
        await _store.SetHoldAsync("e", HoldKind.Full, "screening_error", now, default);
        await _store.SetHoldAsync("f", HoldKind.Full, "screening_error", now, default);

        await screening.RecheckAsync(default);
        await screening.RecheckAsync(default);

        Assert.Equal((HoldKind.NewDeployments, "screening_review"), Hold(await _store.FindAsync("e", default)));
        Assert.Equal(HoldKind.None, (await _store.FindAsync("f", default))!.Hold);
        var queue = await screening.QueueAsync(default);
        Assert.NotEmpty(queue);
        Assert.All(queue, static c => Assert.Equal("e", c.UserId));
    }

    [Fact]
    public async Task A_very_long_listing_is_cut_to_the_column_instead_of_losing_the_case()
    {
        var entry = new ListEntry(SanctionsList.Uk, "LONG1", PartyKind.Person, ["Zed Longlist"], [string.Join("; ", Enumerable.Repeat("Somewhere", 200))], [string.Join("; ", Enumerable.Repeat("1950-01-01", 200))]);
        var lists = new LoadedLists(new ScreeningIndex([entry]), [new ListInfo(SanctionsList.Uk, 1, "x", _zitadel.Time.GetUtcNow())]);
        var service = new ScreeningService(_store, _store, _cases, new FixedLists(lists), _metrics, _zitadel.Time, NullLogger<ScreeningService>.Instance);
        var record = await AccountAsync("long", "Zed Longlist");

        Assert.True(await service.ScreenNewAsync(record, default));

        var kept = Assert.Single(await _cases.ListAsync("long", default));
        Assert.True(kept.ListedCountries.Length <= 500 && kept.BirthDates.Length <= 500);
        Assert.Equal(HoldKind.Full, (await _store.FindAsync("long", default))!.Hold);
    }

    [Fact]
    public async Task An_organisation_is_compared_with_organisations_only()
    {
        var screening = Screening();
        var org = await AccountAsync("org1", "Eva Novakova", "Gazprombank Joint Stock Company");
        var person = await AccountAsync("per1", "Eva Novakova", "Vladimir Putin");

        Assert.True(await screening.ScreenNewAsync(org, default));
        Assert.All(await _cases.ListAsync("org1", default), c => Assert.Equal("organisation", c.Subject));
        Assert.False(await screening.ScreenNewAsync(person, default));
        Assert.Empty(await _cases.ListAsync("per1", default));
    }

    [Fact]
    public async Task A_different_country_never_clears_a_match_but_orders_the_queue()
    {
        var screening = Screening();
        await AccountAsync("other", "Vladimir Putin", country: "CZ");
        await AccountAsync("same", "Vladimir Putin", country: "RU");
        await screening.RecheckAsync(default);

        var queue = await screening.QueueAsync(default);
        Assert.Equal("same", queue[0].UserId);
        Assert.True(queue[0].SameCountry);
        Assert.Contains(queue, c => c.UserId == "other");
    }

    [Fact]
    public async Task A_recheck_after_a_list_change_holds_an_exact_match_fully_and_a_near_match_only_for_new_deployments()
    {
        var screening = Screening();
        await AccountAsync("exact", "Vladimir Putin");
        await AccountAsync("near", "Vladimir Vladimirovic Putin");
        await AccountAsync("clean", "Eva Novakova");

        Assert.Equal(2, await screening.RecheckAsync(default));

        Assert.Equal((HoldKind.Full, "screening_exact"), Hold(await _store.FindAsync("exact", default)));
        var near = await _store.FindAsync("near", default);
        Assert.Equal(HoldKind.NewDeployments, near!.Hold);
        Assert.Equal(HoldKind.None, (await _store.FindAsync("clean", default))!.Hold);

        // The same lists again: nothing new, and the open case did not turn into a stop.
        Assert.Equal(-1, await screening.RecheckAsync(default));
        Assert.Equal(HoldKind.NewDeployments, (await _store.FindAsync("near", default))!.Hold);
        Assert.True(_metrics.Gauge("screening_open_cases") >= 2);
    }

    [Fact]
    public async Task A_new_list_version_rechecks_everybody_again_but_not_a_decided_entry()
    {
        var screening = Screening();
        await AccountAsync("a", "Vladimir Putin");
        await screening.RecheckAsync(default);
        var open = (await screening.QueueAsync(default)).Select(static c => c.Id).ToList();
        foreach (var id in open)
        {
            Assert.True(await screening.DecideAsync(id, Decision.Clear, "David", "different person", default));
        }

        // A file changes: a new version, the account is looked at again, and the decided entries stay decided.
        File.WriteAllText(Path.Combine(_dir, "eu.xml"), ScreeningTests.EuXml + "\n<!-- updated -->");
        _lists.Current = Load();
        Assert.Equal(0, await screening.RecheckAsync(default));
        Assert.Empty(await screening.QueueAsync(default));
        Assert.Equal(HoldKind.None, (await _store.FindAsync("a", default))!.Hold);
    }

    [Fact]
    public async Task A_decision_is_recorded_and_clearing_the_last_case_releases_the_hold_while_confirming_holds_fully()
    {
        var screening = Screening();
        await AccountAsync("c", "Vladimir Putin");
        await AccountAsync("d", "Vladimir Putin");
        await screening.RecheckAsync(default);
        var cases = await screening.QueueAsync(default);
        var forC = cases.Where(static c => c.UserId == "c").ToList();
        var forD = cases.Where(static c => c.UserId == "d").ToList();

        foreach (var c in forC)
        {
            Assert.True(await screening.DecideAsync(c.Id, Decision.Clear, "David", "other person", default));
        }

        Assert.Equal(HoldKind.None, (await _store.FindAsync("c", default))!.Hold);
        Assert.True(await screening.DecideAsync(forD[0].Id, Decision.Confirm, "David", "same person", default));
        Assert.Equal((HoldKind.Full, "screening_confirmed"), Hold(await _store.FindAsync("d", default)));
        Assert.False(await screening.DecideAsync(forD[0].Id, Decision.Clear, "David", null, default));
        Assert.False(await screening.DecideAsync(Guid.NewGuid(), Decision.Clear, "David", null, default));
        Assert.False(await screening.DecideAsync(forD[1].Id, Decision.Clear, " ", null, default));

        var decisions = await Records("screening_decision");
        Assert.Contains(decisions, r => r.UserId == "d" && r.Json.Contains("Confirmed", StringComparison.Ordinal) && r.Json.Contains("David", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_screening_clearance_never_lifts_a_blocked_country_hold()
    {
        var screening = Screening();
        await AccountAsync("ru", "Vladimir Putin", country: "RU");
        await _store.SetHoldAsync("ru", HoldKind.Full, "blocked_country", _zitadel.Time.GetUtcNow(), default);
        await screening.RecheckAsync(default);

        Assert.Equal((HoldKind.Full, "blocked_country"), Hold(await _store.FindAsync("ru", default)));
        foreach (var c in await screening.QueueAsync(default))
        {
            await screening.DecideAsync(c.Id, Decision.Clear, "David", "other person", default);
        }

        Assert.Equal((HoldKind.Full, "blocked_country"), Hold(await _store.FindAsync("ru", default)));
    }

    [Fact]
    public async Task Sign_up_closes_without_lists_or_with_stale_lists_or_without_the_privacy_notice()
    {
        var screening = Screening();
        var signUps = SignUps(screening);
        Assert.True(signUps.IsOpen);
        Assert.Equal(SignUpVerdict.Allowed, signUps.Evaluate(Request("Eva Novakova")));

        _lists.Current = null;
        Assert.False(signUps.IsOpen);
        Assert.Equal(SignUpVerdict.NoScreening, signUps.Evaluate(Request("Eva Novakova")));
        _lists.Current = Load();

        var privacy = new FixedTerms(null);
        var withPrivacy = SignUps(screening, new PrivacyNotice(privacy));
        Assert.False(withPrivacy.IsOpen);
        Assert.Equal(SignUpVerdict.NoTerms, withPrivacy.Evaluate(Request("Eva Novakova")));
        privacy.Current = new TermsDocument("We keep your name.", "privacy");
        Assert.True(withPrivacy.IsOpen);
    }

    [Fact]
    public async Task Sign_up_opens_without_lists_when_name_screening_is_switched_off_and_nobody_is_screened()
    {
        _options.ScreeningEnabled = false;
        _lists.Current = null;
        var signUps = SignUps(Screening());
        Assert.True(signUps.IsOpen);
        Assert.Equal(SignUpVerdict.Allowed, signUps.Evaluate(Request("Vladimir Putin")));

        // The country checks stay: a blocked country is refused whether or not names are screened.
        Assert.NotEqual(SignUpVerdict.Allowed, signUps.Evaluate(Request("Eva Novakova", country: "RU")));
    }

    [Fact]
    public void The_lists_directory_loads_when_fresh_and_counts_as_not_there_when_stale_or_broken()
    {
        // The age of a list is read from the files' write time against the clock of the test: the files are stamped at the test's "now" (they were stamped with the real time, which made the test depend on the date it runs).
        foreach (var file in Directory.GetFiles(_dir))
        {
            File.SetLastWriteTimeUtc(file, _zitadel.Time.GetUtcNow().UtcDateTime);
        }

        var lists = new FileScreeningLists(_dir, TimeSpan.FromHours(72), new ListLoader.Minimums(1, 1, 1), _zitadel.Time);
        Assert.NotNull(lists.Current);

        _zitadel.Time.Advance(TimeSpan.FromHours(100));
        Assert.Null(lists.Current);

        Assert.Null(new FileScreeningLists(Path.Combine(_dir, "missing"), TimeSpan.FromHours(72), null, _zitadel.Time).Current);
    }

    [Fact]
    public async Task The_gauges_and_counters_hold_no_personal_data()
    {
        var screening = Screening();
        await AccountAsync("g", "Vladimir Putin");
        await screening.RecheckAsync(default);
        _zitadel.Time.Advance(TimeSpan.FromHours(5));
        await screening.RefreshGaugesAsync(default);

        var text = _metrics.Render();
        Assert.Contains("screening_open_cases", text, StringComparison.Ordinal);
        Assert.True(_metrics.Gauge("screening_oldest_open_case_seconds") >= 5 * 3600);
        Assert.DoesNotContain("Putin", text, StringComparison.Ordinal);
        Assert.DoesNotContain("example.test", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_cases_command_lists_the_queue_and_records_a_decision()
    {
        var screening = Screening();
        var services = new ServiceCollection();
        services.AddSingleton(screening);
        services.AddSingleton(SignUps(screening));
        await using var provider = services.BuildServiceProvider();
        await AccountAsync("h", "Vladimir Putin", country: "RU");
        await screening.RecheckAsync(default);

        var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(2, await CasesCommand.RunAsync(["--cases"], provider, output, error));
        Assert.Contains("EXACT", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("listed too", output.ToString(), StringComparison.Ordinal);

        var id = (await screening.QueueAsync(default))[0].Id;
        Assert.Equal(1, await CasesCommand.RunAsync(["--decide", id.ToString(), "clear"], provider, output, error));
        Assert.Equal(0, await CasesCommand.RunAsync(["--decide", id.ToString(), "clear", "--by", "David", "--note", "other"], provider, output, error));
        Assert.Equal(1, await CasesCommand.RunAsync(["--decide", id.ToString(), "clear", "--by", "David"], provider, output, error));
        Assert.Equal(1, await CasesCommand.RunAsync(["--decide"], provider, output, error));
        Assert.Contains("Usage", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_export_of_an_account_lists_its_facts_checks_holds_and_decisions_as_json()
    {
        var screening = Screening();
        var signUps = SignUps(screening);
        var service = Service(signUps);
        await service.StartAsync("putin@example.test", SignInContext.None, Net, default, Request("Vladimir Putin"));
        var userId = (await _store.ListAsync(default)).Single().UserId;
        var id = (await screening.QueueAsync(default))[0].Id;
        await screening.DecideAsync(id, Decision.Confirm, "David", "same person", default);
        await signUps.CheckAsync(Request("Ivan", country: "RU"), default);
        var services = new ServiceCollection();
        services.AddSingleton(screening);
        services.AddSingleton(signUps);
        services.AddSingleton<IComplianceLog>(_store);
        await using var provider = services.BuildServiceProvider();

        var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var error = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(0, await ExportCommand.RunAsync(["--export", userId], provider, output, error));
        using var json = System.Text.Json.JsonDocument.Parse(output.ToString());
        var kinds = json.RootElement.GetProperty("records").EnumerateArray().Select(static r => r.GetProperty("Kind").GetString()).ToList();
        Assert.Contains("signup", kinds);
        Assert.Contains("screening_case", kinds);
        Assert.Contains("held", kinds);
        Assert.Contains("screening_decision", kinds);
        Assert.Equal("Vladimir Putin", json.RootElement.GetProperty("account").GetProperty("Name").GetString());
        Assert.True(json.RootElement.GetProperty("cases").GetArrayLength() > 0);

        Assert.Equal(1, await ExportCommand.RunAsync(["--export", "nobody"], provider, output, error));
        var refused = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(0, await ExportCommand.RunAsync(["--export-unattached"], provider, refused, error));
        Assert.Contains("refused", refused.ToString(), StringComparison.Ordinal);
    }

    private static (HoldKind, string?) Hold(SignUpRecord? record) => (record!.Hold, record.HoldReason);

    private Task<ComplianceRecord[]> Records(string kind) => Task.FromResult<ComplianceRecord[]>([.. _store.Log.Where(r => r.Kind == kind)]);
}

/// <summary>Lets the page tests that open sign-up have lists and a privacy notice, as the deployment has.</summary>
internal static class ScreeningFixtures
{
    private static readonly Lazy<LoadedLists> Loaded = new(static () =>
    {
        var dir = Directory.CreateTempSubdirectory("screening-fixture").FullName;
        File.WriteAllText(Path.Combine(dir, "uk.xml"), ScreeningTests.UkXml);
        File.WriteAllText(Path.Combine(dir, "eu.xml"), ScreeningTests.EuXml);
        File.WriteAllText(Path.Combine(dir, "sdn.csv"), ScreeningTests.SdnCsv);
        File.WriteAllText(Path.Combine(dir, "alt.csv"), ScreeningTests.AltCsv);
        File.WriteAllText(Path.Combine(dir, "add.csv"), ScreeningTests.AddCsv);
        return ListLoader.Load(dir, new ListLoader.Minimums(1, 1, 1));
    });

    /// <summary>Loaded lists and a privacy notice.</summary>
    public static IServiceCollection AddOpenScreening(this IServiceCollection services)
        => services.AddSingleton<IScreeningLists>(new FixedLists(Loaded.Value)).AddSingleton(new PrivacyNotice(new FixedTerms(new TermsDocument("We keep what you give us.", "privacy"))));
}
