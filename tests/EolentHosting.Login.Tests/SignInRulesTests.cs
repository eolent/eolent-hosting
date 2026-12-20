using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using EolentHosting.Login.SignIn;
using EolentHosting.Login.SignUp;
using EolentHosting.Login.Zitadel;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EolentHosting.Login.Tests;

/// <summary>The five rules of the login page (magic link only) against a provider that, like the real one, does not insist on the code.</summary>
public sealed class SignInRulesTests
{
    private const string Alice = "alice@example.test";
    private const string Net = "203.0.113.7";
    private static readonly SignInContext Auth = new(ContextKind.AuthRequest, "V2_abc");

    private readonly FakeZitadel _zitadel = new();
    private readonly FakeMailer _mailer = new();
    private readonly LoginMetrics _metrics = new();
    private readonly CapturingLogger<SignInService> _log = new();
    private readonly LoginOptions _options = new() { PublicUrl = "https://login.example.test" };

    private readonly InMemorySignUpStore _store;
    private readonly FixedTerms _terms = new();

    public SignInRulesTests() => _store = new InMemorySignUpStore(_zitadel.Time);

    private static SignUpRequest SignUp() => new(new SignUpFacts("Fresh Person", "Fresh s.r.o.", "CZ", null), IPAddress.Parse(Net), "CZ", new Ticks(true, true, true));

    private SignInService Service()
        => new(_zitadel, _mailer, _metrics, Options.Create(_options), _zitadel.Time, _log, new SignUpService(_store, _store, new FixedIpCountry("CZ"), new FixedBlocked(), _terms, Options.Create(_options), _zitadel.Time, NullLogger<SignUpService>.Instance)) { MinimumStartTime = TimeSpan.Zero };

    private async Task<(SignInService Service, string Attempt)> StartedAsync(string email = Alice, SignInContext? context = null, SignUpRequest? signUp = null)
    {
        var service = Service();
        var started = await service.StartAsync(email, context ?? Auth, Net, default, signUp);
        return (service, started.AttemptId!);
    }

    [Fact]
    public async Task A_correct_code_signs_in_and_finishes_the_authorization_request()
    {
        _zitadel.AddUser(Alice);
        var (service, attempt) = await StartedAsync();
        var code = _mailer.Sent.Single().Code;

        Assert.True((await service.VerifyAsync(attempt, code, Net, default)).Ok);
        var done = await service.CompleteAsync(attempt, default);

        Assert.True(done.Ok);
        Assert.Equal("https://console.example.test/callback?code=abc", done.RedirectUrl);
        Assert.Equal(1, _metrics.Value("logins_total{kind=\"code\"}"));
    }

    [Fact]
    public async Task A_person_without_a_registered_code_gets_it_registered_and_receives_the_mail()
    {
        _zitadel.AddUser(Alice);
        _zitadel.UsersWithoutCode.Add(_zitadel.UserId(Alice));

        await StartedAsync();

        Assert.Contains("ensure-otp", _zitadel.Calls);
        Assert.Single(_mailer.Sent);
    }

    [Fact]
    public async Task A_missing_code_is_refused()
    {
        _zitadel.AddUser(Alice);
        var (service, attempt) = await StartedAsync();

        var result = await service.VerifyAsync(attempt, "  ", Net, default);

        Assert.Equal(Refusal.MissingCode, result.Reason);
        Assert.False((await service.CompleteAsync(attempt, default)).Ok);
        Assert.DoesNotContain("finalize", _zitadel.Calls);
    }

    [Fact]
    public async Task A_wrong_code_is_refused_and_a_fifth_wrong_code_ends_the_attempt()
    {
        _zitadel.AddUser(Alice);
        var (service, attempt) = await StartedAsync();
        var good = _mailer.Sent.Single().Code;
        var wrong = good == "12345678" ? "87654321" : "12345678";

        for (var i = 0; i < _options.MaxWrongCodes; i++)
        {
            Assert.Equal(Refusal.WrongCode, (await service.VerifyAsync(attempt, wrong, Net, default)).Reason);
        }

        // Even the right code does not help any more.
        Assert.Equal(Refusal.TooManyTries, (await service.VerifyAsync(attempt, good, Net, default)).Reason);
        Assert.False((await service.CompleteAsync(attempt, default)).Ok);
        Assert.Equal(_options.MaxWrongCodes, _metrics.Value(Refusal.WrongCode));
    }

    [Fact]
    public async Task A_code_that_was_used_cannot_sign_in_a_second_time()
    {
        _zitadel.AddUser(Alice);
        var (service, attempt) = await StartedAsync();
        var code = _mailer.Sent.Single().Code;
        Assert.True((await service.VerifyAsync(attempt, code, Net, default)).Ok);
        Assert.True((await service.CompleteAsync(attempt, default)).Ok);

        Assert.Equal(Refusal.Used, (await service.VerifyAsync(attempt, code, Net, default)).Reason);
        Assert.Equal(Refusal.Used, (await service.CompleteAsync(attempt, default)).Reason);
        Assert.Equal(1, _zitadel.Calls.Count(static c => c == "finalize"));
    }

    [Fact]
    public async Task An_old_attempt_and_a_stale_confirmed_code_are_refused()
    {
        _zitadel.AddUser(Alice);
        var (service, attempt) = await StartedAsync();
        var code = _mailer.Sent.Single().Code;
        _zitadel.Time.Advance(_options.AttemptLifetime + TimeSpan.FromSeconds(1));
        Assert.Equal(Refusal.Expired, (await service.VerifyAsync(attempt, code, Net, default)).Reason);

        // A confirmed code that waits too long before the sign-in is finished.
        var (second, attempt2) = await StartedAsync();
        Assert.True((await second.VerifyAsync(attempt2, _mailer.Sent.Last().Code, Net, default)).Ok);
        _zitadel.Time.Advance(_options.VerifiedLifetime + TimeSpan.FromSeconds(1));
        Assert.Equal(Refusal.Expired, (await second.CompleteAsync(attempt2, default)).Reason);
        Assert.DoesNotContain("finalize", _zitadel.Calls);
    }

    [Fact]
    public async Task A_confirmed_code_older_than_the_freshness_limit_is_refused_at_the_read_back()
    {
        _zitadel.AddUser(Alice);
        _options.CodeFreshness = TimeSpan.FromSeconds(30);
        _options.VerifiedLifetime = TimeSpan.FromMinutes(10);
        var (service, attempt) = await StartedAsync();
        Assert.True((await service.VerifyAsync(attempt, _mailer.Sent.Single().Code, Net, default)).Ok);
        _zitadel.Time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(Refusal.Expired, (await service.CompleteAsync(attempt, default)).Reason);
    }

    [Fact]
    public async Task A_session_that_belongs_to_somebody_else_is_refused_even_with_a_confirmed_code()
    {
        _zitadel.AddUser(Alice);
        var (service, attempt) = await StartedAsync();
        // The provider answers the read-back with another person's session (a bug or a swapped token).
        _zitadel.ReadBackOverride = id => new SessionState(id, "someone-else", _zitadel.Time.GetUtcNow(), null, null);

        Assert.Equal(Refusal.ForeignSession, (await service.VerifyAsync(attempt, _mailer.Sent.Single().Code, Net, default)).Reason);
        Assert.False((await service.CompleteAsync(attempt, default)).Ok);
        Assert.DoesNotContain("finalize", _zitadel.Calls);
    }

    [Fact]
    public async Task A_session_with_no_confirmed_code_at_all_is_refused_although_the_provider_would_issue_a_token()
    {
        _zitadel.AddUser(Alice);
        var (service, attempt) = await StartedAsync();
        // Only the user check was done: the provider's own session is valid, as it would be (it does not insist on the code).
        _zitadel.ReadBackOverride = id => new SessionState(id, _zitadel.UserId(Alice), null, null, null);

        var result = await service.VerifyAsync(attempt, _mailer.Sent.Single().Code, Net, default);

        Assert.Equal(Refusal.NoCodeInSession, result.Reason);
        Assert.False((await service.CompleteAsync(attempt, default)).Ok);
        Assert.DoesNotContain("finalize", _zitadel.Calls);
        Assert.DoesNotContain("approve", _zitadel.Calls);
    }

    [Fact]
    public async Task Finishing_without_ever_entering_a_code_is_refused()
    {
        _zitadel.AddUser(Alice);
        var (service, attempt) = await StartedAsync();

        Assert.Equal(Refusal.NoCodeInSession, (await service.CompleteAsync(attempt, default)).Reason);
        Assert.DoesNotContain("finalize", _zitadel.Calls);
    }

    [Fact]
    public async Task A_session_whose_code_was_withdrawn_between_the_check_and_the_finish_is_refused_again()
    {
        _zitadel.AddUser(Alice);
        var (service, attempt) = await StartedAsync();
        Assert.True((await service.VerifyAsync(attempt, _mailer.Sent.Single().Code, Net, default)).Ok);
        _zitadel.ReadBackOverride = id => new SessionState(id, _zitadel.UserId(Alice), null, null, null);

        Assert.Equal(Refusal.NoCodeInSession, (await service.CompleteAsync(attempt, default)).Reason);
    }

    [Fact]
    public async Task Known_and_unknown_addresses_get_the_same_answer_and_the_unknown_one_gets_no_mail()
    {
        _zitadel.AddUser(Alice);
        var service = Service();

        var known = await service.StartAsync(Alice, Auth, Net, default);
        var unknown = await service.StartAsync("nobody@example.test", Auth, Net, default);

        Assert.NotNull(known.AttemptId);
        Assert.NotNull(unknown.AttemptId);
        Assert.False(known.NetworkLimited || unknown.NetworkLimited);
        Assert.True(service.IsWaitingForCode(known.AttemptId));
        Assert.True(service.IsWaitingForCode(unknown.AttemptId));
        Assert.Single(_mailer.Sent);
        // Any code at all is wrong for the unknown address, with the same refusal as a wrong code for a known one.
        Assert.Equal(Refusal.WrongCode, (await service.VerifyAsync(unknown.AttemptId, "12345678", Net, default)).Reason);
        Assert.Equal(Refusal.WrongCode, (await service.VerifyAsync(known.AttemptId, "00000000", Net, default)).Reason);
        Assert.False(_zitadel.HasUser("nobody@example.test"));
    }

    [Fact]
    public async Task An_unusable_address_and_a_provider_that_is_down_look_the_same_as_a_good_start()
    {
        var service = Service();
        Assert.NotNull((await service.StartAsync("not an address", Auth, Net, default)).AttemptId);

        _zitadel.AddUser(Alice);
        _zitadel.Down = true;
        var down = await service.StartAsync(Alice, Auth, Net, default);

        Assert.NotNull(down.AttemptId);
        Assert.True(service.IsWaitingForCode(down.AttemptId));
        Assert.Equal(1, _metrics.Value("upstream_errors_total"));
    }

    [Fact]
    public async Task Starts_are_limited_per_address_in_silence_and_per_network_openly()
    {
        _zitadel.AddUser(Alice);
        var service = Service();
        for (var i = 0; i < _options.StartsPerAddress + 2; i++)
        {
            Assert.NotNull((await service.StartAsync(Alice, Auth, Net, default)).AttemptId);
        }

        // The answers did not change, but no more mail went out and the refusal was counted.
        Assert.Equal(_options.StartsPerAddress, _mailer.Sent.Count);
        Assert.Equal(2, _metrics.Value(Refusal.RateAddress));

        var other = Service();
        StartResult last = new(null, false);
        for (var i = 0; i < _options.StartsPerNetwork + 1; i++)
        {
            last = await other.StartAsync($"person{i}@example.test", Auth, "198.51.100.9", default);
        }

        Assert.True(last.NetworkLimited);
        Assert.True(_metrics.Value(Refusal.RateNetwork) >= 1);

        // The window slides: later the address may ask again.
        _zitadel.Time.Advance(_options.AddressWindow + TimeSpan.FromSeconds(1));
        var before = _mailer.Sent.Count;
        await service.StartAsync(Alice, Auth, Net, default);
        Assert.Equal(before + 1, _mailer.Sent.Count);
    }

    [Fact]
    public async Task Code_entries_are_limited_per_network()
    {
        _options.VerifiesPerNetwork = 3;
        var service = Service();
        var attempt = (await service.StartAsync("nobody@example.test", Auth, Net, default)).AttemptId;
        for (var i = 0; i < 3; i++)
        {
            await service.VerifyAsync(attempt, "11111111", Net, default);
        }

        Assert.Equal(Refusal.RateNetwork, (await service.VerifyAsync(attempt, "11111111", Net, default)).Reason);
    }

    [Fact]
    public async Task The_link_only_works_in_the_browser_that_asked()
    {
        _zitadel.AddUser(Alice);
        var (service, attempt) = await StartedAsync();
        var link = _mailer.Sent.Single().Link;
        var token = link[(link.IndexOf("l=", StringComparison.Ordinal) + 2)..];

        Assert.True(service.LinkBelongsTo(token, attempt));
        Assert.False(service.LinkBelongsTo(token, "another-browsers-cookie"));
        Assert.False(service.LinkBelongsTo(token, null));
        Assert.Equal(2, _metrics.Value(Refusal.ForeignBrowser));
        // The link carries no code and no address.
        Assert.DoesNotContain(_mailer.Sent.Single().Code, link, StringComparison.Ordinal);
        Assert.DoesNotContain("example.test/confirm?l=" + Alice, link, StringComparison.Ordinal);
        Assert.Equal(_mailer.Sent.Single().Code, service.CodeForLink(attempt));
    }

    [Fact]
    public async Task A_new_person_is_created_only_when_sign_up_is_open_and_is_counted_once_when_the_first_code_is_confirmed()
    {
        var closed = Service();
        await closed.StartAsync("new@example.test", Auth, Net, default);
        Assert.False(_zitadel.HasUser("new@example.test"));
        Assert.Equal(0, _metrics.Value("signups_started_total"));

        _options.SignUpOpen = true;
        _options.Issuer = "https://id.example.test";
        _terms.Current = FixedTerms.Document;
        // Without the facts of the sign-up form nobody is created, even while sign-up is open.
        await StartedAsync("new@example.test");
        Assert.False(_zitadel.HasUser("new@example.test"));
        Assert.Empty(_store.Records);

        var (service, attempt) = await StartedAsync("new@example.test", signUp: SignUp());
        Assert.True(_zitadel.HasUser("new@example.test"));
        Assert.Equal(1, _metrics.Value("signups_started_total"));
        Assert.Equal(0, _metrics.Value("signups_completed_total"));
        Assert.Single(_mailer.Sent);

        Assert.True((await service.VerifyAsync(attempt, _mailer.Sent.Single().Code, Net, default)).Ok);
        Assert.Equal(1, _metrics.Value("signups_completed_total"));
        var line = Assert.Single(_log.Lines, static l => l.Contains("signup_completed", StringComparison.Ordinal));
        Assert.Contains(_zitadel.UserId("new@example.test"), line, StringComparison.Ordinal);

        // A known person signing in again is not a sign-up.
        var (again, attempt2) = await StartedAsync("new@example.test");
        Assert.True((await again.VerifyAsync(attempt2, _mailer.Sent.Last().Code, Net, default)).Ok);
        Assert.Equal(1, _metrics.Value("signups_completed_total"));
    }

    [Fact]
    public async Task A_failed_mail_queue_is_counted_and_changes_nothing_for_the_person()
    {
        _zitadel.AddUser(Alice);
        _mailer.Fail = true;

        var (service, attempt) = await StartedAsync();

        Assert.True(service.IsWaitingForCode(attempt));
        Assert.Equal(1, _metrics.Value("mail_queue_failed_total"));
    }

    [Fact]
    public async Task The_mail_key_holds_no_address_and_no_log_line_or_counter_holds_one()
    {
        _zitadel.AddUser(Alice);
        _options.SignUpOpen = true;
        _options.Issuer = "https://id.example.test";
        _terms.Current = FixedTerms.Document;
        var (service, attempt) = await StartedAsync();
        await service.VerifyAsync(attempt, "00000000", Net, default);
        await service.VerifyAsync(attempt, _mailer.Sent.Single().Code, Net, default);
        var (_, fresh) = await StartedAsync("fresh.person@sub.example.test", signUp: SignUp());

        Assert.DoesNotContain("alice", _mailer.Sent[0].Key, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("example", _mailer.Sent[0].Key, StringComparison.OrdinalIgnoreCase);
        var everything = string.Join('\n', _log.Lines) + string.Join('\n', _metrics.Keys) + _metrics.Render();
        foreach (var secret in new[] { "alice", "example.test", "fresh.person", Net, _mailer.Sent[0].Code, fresh })
        {
            Assert.DoesNotContain(secret, everything, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Every_path_moves_its_counter()
    {
        _zitadel.AddUser(Alice);
        var (service, attempt) = await StartedAsync();
        await service.VerifyAsync(null, "1", Net, default);
        Assert.Equal(1, _metrics.Value(Refusal.NoAttempt));
        await service.VerifyAsync(attempt, "", Net, default);
        Assert.Equal(1, _metrics.Value(Refusal.MissingCode));
        await service.VerifyAsync(attempt, "00000000", Net, default);
        Assert.Equal(1, _metrics.Value(Refusal.WrongCode));
        await service.VerifyAsync(attempt, _mailer.Sent.Single().Code, Net, default);
        await service.CompleteAsync(attempt, default);
        Assert.Equal(1, _metrics.Value("logins_total{kind=\"code\"}"));
        await service.CompleteAsync(attempt, default);
        Assert.Equal(1, _metrics.Value(Refusal.Used));
        Assert.Contains("refused_total{reason=\"wrong_code\"} 1", _metrics.Render(), StringComparison.Ordinal);
        Assert.Contains("signups_started_total 0", _metrics.Render(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_device_is_approved_only_after_a_confirmed_code_and_only_once()
    {
        _zitadel.AddUser(Alice);
        _zitadel.DeviceCodes.Add("ABCD-EFGH");
        var (service, attempt) = await StartedAsync(context: new SignInContext(ContextKind.Device, "ABCD-EFGH"));

        Assert.Equal(Refusal.NoCodeInSession, (await service.DecideDeviceAsync(attempt, "ABCD-EFGH", true, default)).Reason);
        Assert.Empty(_zitadel.Approved);

        Assert.True((await service.VerifyAsync(attempt, _mailer.Sent.Single().Code, Net, default)).Ok);
        Assert.True(service.IsConfirmedForDevice(attempt, "ABCD-EFGH"));
        Assert.False(service.IsConfirmedForDevice(attempt, "WXYZ-WXYZ"));
        _zitadel.DeviceCodes.Add("WXYZ-WXYZ");
        Assert.Equal(Refusal.BadContext, (await service.DecideDeviceAsync(attempt, "WXYZ-WXYZ", true, default)).Reason);
        Assert.True((await service.DecideDeviceAsync(attempt, "ABCD-EFGH", true, default)).Ok);
        Assert.Equal(["d-ABCD-EFGH"], _zitadel.Approved);
        Assert.Equal(1, _metrics.Value("logins_total{kind=\"device\"}"));
        Assert.Equal(Refusal.Used, (await service.DecideDeviceAsync(attempt, "ABCD-EFGH", true, default)).Reason);
    }

    [Fact]
    public async Task A_device_approval_re_reads_the_session_and_an_unknown_device_code_is_refused()
    {
        _zitadel.AddUser(Alice);
        _zitadel.DeviceCodes.Add("ABCD-EFGH");
        var (service, attempt) = await StartedAsync(context: new SignInContext(ContextKind.Device, "ABCD-EFGH"));
        Assert.True((await service.VerifyAsync(attempt, _mailer.Sent.Single().Code, Net, default)).Ok);

        Assert.Equal(Refusal.BadContext, (await service.DecideDeviceAsync(attempt, "ZZZZ-ZZZZ", true, default)).Reason);
        _zitadel.ReadBackOverride = id => new SessionState(id, _zitadel.UserId(Alice), null, null, null);
        Assert.Equal(Refusal.NoCodeInSession, (await service.DecideDeviceAsync(attempt, "ABCD-EFGH", true, default)).Reason);
        Assert.Empty(_zitadel.Approved);
    }

    [Fact]
    public async Task A_denied_device_cannot_be_approved_afterwards()
    {
        _zitadel.AddUser(Alice);
        _zitadel.DeviceCodes.Add("ABCD-EFGH");
        var (service, attempt) = await StartedAsync(context: new SignInContext(ContextKind.Device, "ABCD-EFGH"));
        Assert.True((await service.VerifyAsync(attempt, _mailer.Sent.Single().Code, Net, default)).Ok);

        Assert.True((await service.DecideDeviceAsync(attempt, "ABCD-EFGH", false, default)).Ok);

        Assert.Equal(Refusal.Used, (await service.DecideDeviceAsync(attempt, "ABCD-EFGH", true, default)).Reason);
        Assert.Empty(_zitadel.Approved);
    }
}
