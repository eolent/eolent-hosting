using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Login.SignUp;
using EolentHosting.Login.Zitadel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EolentHosting.Login.SignIn;

/// <summary>The answer to a start. The attempt id goes into the browser's cookie; <see cref="NetworkLimited"/> is the only case that is told apart (it says nothing about the address).</summary>
public sealed record StartResult(string? AttemptId, bool NetworkLimited);

/// <summary>The answer to a code entry or to finishing a sign-in.</summary>
public sealed record SignInResult(bool Ok, Refusal? Reason, string? RedirectUrl = null, bool CanRetry = false)
{
    internal static SignInResult Success(string? redirect = null) => new(true, null, redirect);

    internal static SignInResult Refuse(Refusal reason, bool canRetry = false) => new(false, reason, null, canRetry);
}

/// <summary>
/// The rules of the login page (magic link only). A person is signed in only through the identity provider's session API, and the provider does not insist on the code, so this class does: before it finishes a sign-in
/// (an authorization request or a device approval) it reads the session back and refuses unless the session belongs to the person the attempt was made for and has a confirmed e-mail code that is not too old. Every refusal is
/// counted under a fixed reason and logs no personal data. An address that cannot sign in (unknown, limited) gets the same answers as one that can.
/// </summary>
public sealed partial class SignInService
{
    private static readonly Regex Email = EmailPattern();
    private static readonly Regex Digits = DigitsPattern();

    private readonly IZitadelApi _zitadel;
    private readonly ICodeMailer _mailer;
    private readonly LoginMetrics _metrics;
    private readonly LoginOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<SignInService> _logger;
    private readonly SignUpService? _signUps;
    private readonly Tenants.ITenantProvisioner? _tenants;
    private readonly byte[] _hashKey = RandomNumberGenerator.GetBytes(32);
    private readonly ConcurrentDictionary<string, Attempt> _attempts = new();
    private readonly ConcurrentDictionary<string, string> _byLink = new();
    private readonly SlidingLimiter _perAddress;
    private readonly SlidingLimiter _startsPerNetwork;
    private readonly SlidingLimiter _verifiesPerNetwork;

    /// <summary>Creates the service.</summary>
    public SignInService(IZitadelApi zitadel, ICodeMailer mailer, LoginMetrics metrics, IOptions<LoginOptions> options, TimeProvider time, ILogger<SignInService> logger, SignUpService? signUps = null, Tenants.ITenantProvisioner? tenants = null)
    {
        _signUps = signUps;
        _tenants = tenants;
        _zitadel = zitadel;
        _mailer = mailer;
        _metrics = metrics;
        _options = options.Value;
        _time = time;
        _logger = logger;
        _perAddress = new SlidingLimiter(_options.StartsPerAddress, _options.AddressWindow, time);
        _startsPerNetwork = new SlidingLimiter(_options.StartsPerNetwork, _options.NetworkWindow, time);
        _verifiesPerNetwork = new SlidingLimiter(_options.VerifiesPerNetwork, _options.NetworkWindow, time);
    }

    /// <summary>The shortest time a start takes, whatever happens: a known address (calls to the provider) and an unknown one (none) cannot be told apart by the time.</summary>
    internal TimeSpan MinimumStartTime { get; set; } = TimeSpan.FromMilliseconds(600);

    /// <summary>Starts a sign-in for an address: a session at the provider, a code, a mail. Whether the address is known, the limit is reached or the provider is down, the answer is the same attempt id and no hint. A person is created only when <paramref name="signUp"/> (the sign-up form's facts) is given.</summary>
    public async Task<StartResult> StartAsync(string? rawEmail, SignInContext context, string network, CancellationToken cancellationToken, SignUpRequest? signUp = null)
    {
        var clock = Stopwatch.StartNew();
        if (!_startsPerNetwork.TryAcquire(Hash("n:" + network)))
        {
            _metrics.Refused(Refusal.RateNetwork);
            return new StartResult(null, true);
        }

        Sweep();
        var attempt = new Attempt(Token(), Token(), context, _time.GetUtcNow());
        _attempts[attempt.Id] = attempt;
        _byLink[attempt.LinkToken] = attempt.Id;

        var email = Normalize(rawEmail);
        if (email is not null)
        {
            if (!_perAddress.TryAcquire(Hash("a:" + email)))
            {
                _metrics.Refused(Refusal.RateAddress);
            }
            else
            {
                try
                {
                    await PrepareAsync(attempt, email, signUp, cancellationToken);
                }
                catch (ZitadelUnavailableException)
                {
                    _metrics.UpstreamError();
                }
            }
        }

        var rest = MinimumStartTime - clock.Elapsed;
        if (rest > TimeSpan.Zero)
        {
            await Task.Delay(rest, _time, cancellationToken);
        }

        return new StartResult(attempt.Id, false);
    }

    /// <summary>Whether this browser has an attempt that is still waiting for its code (the code page shows only then).</summary>
    public bool IsWaitingForCode(string? attemptId) => Find(attemptId) is { Consumed: false, Dead: false, VerifiedAt: null } a && !Expired(a);

    /// <summary>The context of this browser's attempt, when it has one.</summary>
    public SignInContext? ContextOf(string? attemptId) => Find(attemptId)?.Context;

    /// <summary>Whether this browser's attempt was started for this device code, has a confirmed code and is not used or too old (the device page asks).</summary>
    public bool IsConfirmedForDevice(string? attemptId, string userCode)
        => Find(attemptId) is { Consumed: false, Dead: false, VerifiedAt: { } at, Context: { Kind: ContextKind.Device } context } && context.Value == userCode && _time.GetUtcNow() - at <= _options.VerifiedLifetime;

    /// <summary>Whether the link token belongs to the attempt of this browser. A link opened in another browser, or after the attempt ended, answers false and is counted.</summary>
    public bool LinkBelongsTo(string? linkToken, string? attemptId)
    {
        if (linkToken is not null && attemptId is not null && _byLink.TryGetValue(linkToken, out var id) && FixedEquals(id, attemptId) && Find(attemptId) is { Dead: false } a && !Expired(a))
        {
            return true;
        }

        _metrics.Refused(Refusal.ForeignBrowser);
        return false;
    }

    /// <summary>The code the e-mailed link carries for this browser's attempt (the link's button submits it); null when there is none.</summary>
    public string? CodeForLink(string? attemptId) => Find(attemptId)?.Code;

    /// <summary>Enters a code. On success the session has a confirmed code that was read back and checked (and the sign-in of a new person is counted).</summary>
    public async Task<SignInResult> VerifyAsync(string? attemptId, string? rawCode, string network, CancellationToken cancellationToken)
    {
        if (!_verifiesPerNetwork.TryAcquire(Hash("v:" + network)))
        {
            _metrics.Refused(Refusal.RateNetwork);
            return SignInResult.Refuse(Refusal.RateNetwork);
        }

        var attempt = Find(attemptId);
        if (attempt is null)
        {
            _metrics.Refused(Refusal.NoAttempt);
            return SignInResult.Refuse(Refusal.NoAttempt);
        }

        await attempt.Gate.WaitAsync(cancellationToken);
        try
        {
            return await VerifyLockedAsync(attempt, rawCode, cancellationToken);
        }
        catch (ZitadelUnavailableException)
        {
            _metrics.UpstreamError();
            return Refused(Refusal.Upstream, canRetry: true);
        }
        finally
        {
            attempt.Gate.Release();
        }
    }

    /// <summary>
    /// Finishes the sign-in of a browser: directly before it calls the provider it reads the session back again and refuses without a confirmed code. For an authorization request the answer holds the address to send the browser to;
    /// for a page that was opened by hand it is a plain success. A sign-in is used once.
    /// </summary>
    public async Task<SignInResult> CompleteAsync(string? attemptId, CancellationToken cancellationToken)
    {
        var attempt = Find(attemptId);
        if (attempt is null)
        {
            _metrics.Refused(Refusal.NoAttempt);
            return SignInResult.Refuse(Refusal.NoAttempt);
        }

        await attempt.Gate.WaitAsync(cancellationToken);
        try
        {
            if (await RequireConfirmedAsync(attempt, cancellationToken) is { } refusal)
            {
                return refusal;
            }

            if (await EnsureTenantAsync(attempt, cancellationToken) is { } noTenant)
            {
                return noTenant;
            }

            switch (attempt.Context.Kind)
            {
                case ContextKind.AuthRequest:
                    var callback = await _zitadel.FinalizeAuthRequestAsync(attempt.Context.Value, new SessionRef(attempt.SessionId!, attempt.SessionToken!), cancellationToken);
                    if (callback is null)
                    {
                        return Refused(Refusal.BadContext);
                    }

                    attempt.TryConsume();
                    _metrics.Login(LoginKind.Code);
                    return SignInResult.Success(callback);
                case ContextKind.None:
                    attempt.TryConsume();
                    return SignInResult.Success();
                default:
                    return Refused(Refusal.BadContext);
            }
        }
        catch (ZitadelUnavailableException)
        {
            _metrics.UpstreamError();
            return Refused(Refusal.Upstream, canRetry: true);
        }
        finally
        {
            attempt.Gate.Release();
        }
    }

    /// <summary>Shows what a device code asks for: the name of the client; null when the code is unknown. The code is checked for its form first.</summary>
    public async Task<DeviceRequest?> PreviewDeviceAsync(string userCode, CancellationToken cancellationToken)
    {
        try
        {
            return await _zitadel.GetDeviceRequestAsync(userCode, cancellationToken);
        }
        catch (ZitadelUnavailableException)
        {
            _metrics.UpstreamError();
            return null;
        }
    }

    /// <summary>Approves (or denies) a device code for the browser's confirmed sign-in. Like <see cref="CompleteAsync"/> it reads the session back first and uses the sign-in once.</summary>
    public async Task<SignInResult> DecideDeviceAsync(string? attemptId, string userCode, bool approve, CancellationToken cancellationToken)
    {
        var attempt = Find(attemptId);
        if (attempt is null)
        {
            _metrics.Refused(Refusal.NoAttempt);
            return SignInResult.Refuse(Refusal.NoAttempt);
        }

        await attempt.Gate.WaitAsync(cancellationToken);
        try
        {
            // A confirmed sign-in approves the device code it was started for, and no other.
            if (attempt.Context is not { Kind: ContextKind.Device } context || context.Value != userCode)
            {
                return Refused(Refusal.BadContext);
            }

            if (await RequireConfirmedAsync(attempt, cancellationToken) is { } refusal)
            {
                return refusal;
            }

            if (approve && await EnsureTenantAsync(attempt, cancellationToken) is { } noTenant)
            {
                return noTenant;
            }

            var request = await _zitadel.GetDeviceRequestAsync(userCode, cancellationToken);
            if (request is null)
            {
                return Refused(Refusal.BadContext);
            }

            if (!approve)
            {
                // A decision is final: a denied sign-in cannot approve afterwards.
                attempt.TryConsume();
                return await _zitadel.DenyDeviceAsync(request.Id, cancellationToken) ? SignInResult.Success() : Refused(Refusal.BadContext);
            }

            if (!await _zitadel.ApproveDeviceAsync(request.Id, new SessionRef(attempt.SessionId!, attempt.SessionToken!), cancellationToken))
            {
                return Refused(Refusal.BadContext);
            }

            attempt.TryConsume();
            _metrics.Login(LoginKind.Device);
            return SignInResult.Success();
        }
        catch (ZitadelUnavailableException)
        {
            _metrics.UpstreamError();
            return Refused(Refusal.Upstream, canRetry: true);
        }
        finally
        {
            attempt.Gate.Release();
        }
    }

    /// <summary>What this browser's confirmed sign-in still has to accept; <see cref="Pending.None"/> when nothing, or when there is no confirmed sign-in.</summary>
    public Pending PendingFor(string? attemptId) => Find(attemptId) is { Consumed: false, Dead: false, VerifiedAt: not null } a ? a.Pending : Pending.None;

    /// <summary>Whether this browser's sign-in is confirmed (the acceptance page shows only then).</summary>
    public bool IsConfirmed(string? attemptId) => Find(attemptId) is { Consumed: false, Dead: false, VerifiedAt: not null } a && _time.GetUtcNow() - a.VerifiedAt <= _options.VerifiedLifetime;

    /// <summary>
    /// Keeps what the person ticked (and the facts, when the account has none) for a confirmed sign-in, and lifts the pending step. Only a confirmed sign-in of this browser can do it. A form that is not complete is refused and can be sent again.
    /// </summary>
    public async Task<(SignInResult Result, AcceptOutcome Outcome)> AcceptAsync(string? attemptId, SignUpFacts? facts, Ticks ticks, System.Net.IPAddress ip, string? ipCountry, CancellationToken cancellationToken)
    {
        var attempt = Find(attemptId);
        if (attempt is null || _signUps is null)
        {
            _metrics.Refused(Refusal.NoAttempt);
            return (SignInResult.Refuse(Refusal.NoAttempt), AcceptOutcome.Incomplete);
        }

        await attempt.Gate.WaitAsync(cancellationToken);
        try
        {
            if (attempt.Consumed || attempt.Dead || attempt.VerifiedAt is not { } at || attempt.ExpectedUserId is null || attempt.Email is null || _time.GetUtcNow() - at > _options.VerifiedLifetime)
            {
                return (Refused(Refusal.NoCodeInSession), AcceptOutcome.Incomplete);
            }

            if (attempt.Pending == Pending.None)
            {
                return (SignInResult.Success(), AcceptOutcome.Accepted);
            }

            var outcome = await _signUps.AcceptAsync(attempt.ExpectedUserId, attempt.Email, attempt.Pending, facts, ticks, ip, ipCountry, cancellationToken);
            switch (outcome)
            {
                case AcceptOutcome.Accepted or AcceptOutcome.NothingToAccept:
                    attempt.Pending = Pending.None;
                    return (SignInResult.Success(), outcome);
                case AcceptOutcome.Held:
                    attempt.Pending = Pending.None;
                    return (SignInResult.Success(), outcome);
                default:
                    return (Refused(Refusal.NotAccepted, canRetry: true), outcome);
            }
        }
        finally
        {
            attempt.Gate.Release();
        }
    }

    /// <summary>The address in its one form (trimmed, lower case), or null when it cannot be an address.</summary>
    internal static string? Normalize(string? raw)
    {
        var email = raw?.Trim().ToLowerInvariant();
        return email is { Length: > 3 and <= 254 } && Email.IsMatch(email) ? email : null;
    }

    // A person gets no token before the Console has a tenant for them (and the provider knows it): the sign-in then is "try again", nothing half made.
    private async Task<SignInResult?> EnsureTenantAsync(Attempt attempt, CancellationToken cancellationToken)
    {
        if (_tenants is null || attempt.ExpectedUserId is not { Length: > 0 } userId || attempt.Email is not { Length: > 0 } email)
        {
            return null;
        }

        try
        {
            await _tenants.EnsureAsync(userId, email, cancellationToken);
            return null;
        }
        catch (Tenants.TenantUnavailableException)
        {
            _metrics.UpstreamError();
            return Refused(Refusal.Upstream, canRetry: true);
        }
    }

    private async Task PrepareAsync(Attempt attempt, string email, SignUpRequest? signUp, CancellationToken cancellationToken)
    {
        var session = await _zitadel.CreateSessionAsync(email, cancellationToken);
        var isNew = false;
        if (session is null)
        {
            // A person is created only from the sign-up form (which has asked for the facts and passed the checks), and only while sign-up is open.
            if (!_options.SignUpOpen || signUp is null || _signUps is null || _signUps.Evaluate(signUp) != SignUpVerdict.Allowed || await _zitadel.CreatePersonAsync(email, cancellationToken) is not { } created)
            {
                return;
            }

            _metrics.SignUpStarted();
            if (!await _signUps.RecordCreatedAsync(created, email, signUp, cancellationToken))
            {
                // An account without its facts gets no code from this attempt.
                return;
            }

            if (await _signUps.IsHeldFullyAsync(created, cancellationToken))
            {
                // A possible match with a sanctions list: the account waits for a person, and no code is mailed.
                return;
            }

            session = await _zitadel.CreateSessionAsync(email, cancellationToken);
            isNew = true;
            if (session is null)
            {
                return;
            }
        }

        var challenge = await _zitadel.ChallengeOtpEmailAsync(session.SessionId, cancellationToken);
        if (challenge is null && !isNew && await _zitadel.GetSessionAsync(session.SessionId, session.SessionToken, cancellationToken) is { UserId: { } existing })
        {
            // A person whose creation stopped before the e-mail code was registered: register it now and ask again.
            await _zitadel.EnsureOtpEmailAsync(existing, cancellationToken);
            challenge = await _zitadel.ChallengeOtpEmailAsync(session.SessionId, cancellationToken);
        }

        var state = challenge is null ? null : await _zitadel.GetSessionAsync(session.SessionId, challenge.SessionToken, cancellationToken);
        if (challenge is null || state?.UserId is not { } userId)
        {
            return;
        }

        attempt.SessionId = session.SessionId;
        attempt.SessionToken = challenge.SessionToken;
        attempt.ExpectedUserId = userId;
        attempt.Email = email;
        attempt.IsNewPerson = isNew;
        var code = challenge.Code;
        attempt.Code = code;

        var queued = await _mailer.QueueAsync("signin:" + Hash("k:" + attempt.Id)[..24], email, code, $"{_options.PublicUrl.TrimEnd('/')}/confirm?l={attempt.LinkToken}", cancellationToken);
        if (!queued)
        {
            _metrics.MailQueueFailed();
        }
    }

    private async Task<SignInResult> VerifyLockedAsync(Attempt attempt, string? rawCode, CancellationToken cancellationToken)
    {
        if (attempt.Consumed)
        {
            return Refused(Refusal.Used);
        }

        if (attempt.Dead || attempt.Wrong >= _options.MaxWrongCodes)
        {
            return Refused(Refusal.TooManyTries);
        }

        if (Expired(attempt))
        {
            return Refused(Refusal.Expired);
        }

        var code = rawCode?.Trim().Replace(" ", string.Empty, StringComparison.Ordinal);
        if (string.IsNullOrEmpty(code))
        {
            return Refused(Refusal.MissingCode, canRetry: true);
        }

        if (attempt.IsDecoy || !Digits.IsMatch(code))
        {
            return Wrong(attempt);
        }

        var token = await _zitadel.CheckOtpEmailAsync(attempt.SessionId!, code, cancellationToken);
        if (token is null)
        {
            return Wrong(attempt);
        }

        // The provider said yes. It does not insist on the code, though, so this page does: read the session back.
        if (await ReadBackAsync(attempt, token, cancellationToken) is { } reason)
        {
            // A session that does not hold what the page just did is not retried.
            attempt.Dead = true;
            LogRefusedAfterCheck(_logger, reason);
            return Refused(reason);
        }

        attempt.SessionToken = token;
        attempt.VerifiedAt = _time.GetUtcNow();
        attempt.Code = null;
        attempt.Pending = _signUps is null ? Pending.None : await _signUps.NeededAsync(attempt.ExpectedUserId!, cancellationToken);
        if (attempt.IsNewPerson)
        {
            attempt.IsNewPerson = false;
            _metrics.SignUpCompleted();
            LogSignUpCompleted(_logger, attempt.ExpectedUserId!);
        }

        return SignInResult.Success();
    }

    // Rule 1: before a sign-in is finished the session is read back, and without a confirmed code nothing is done.
    private async Task<SignInResult?> RequireConfirmedAsync(Attempt attempt, CancellationToken cancellationToken)
    {
        if (attempt.Consumed)
        {
            return Refused(Refusal.Used);
        }

        if (attempt.Dead || attempt.IsDecoy || attempt.VerifiedAt is not { } verifiedAt || attempt.SessionToken is null)
        {
            return Refused(attempt.IsDecoy || attempt.VerifiedAt is null ? Refusal.NoCodeInSession : Refusal.TooManyTries);
        }

        if (_time.GetUtcNow() - verifiedAt > _options.VerifiedLifetime)
        {
            return Refused(Refusal.Expired);
        }

        if (await ReadBackAsync(attempt, attempt.SessionToken, cancellationToken) is { } reason)
        {
            return Refused(reason);
        }

        // A held account does not get in: whatever it would do afterwards waits for a person's decision.
        if (_signUps is not null && attempt.ExpectedUserId is { } userId && await _signUps.IsHeldFullyAsync(userId, cancellationToken))
        {
            return Refused(Refusal.Held);
        }

        // Whatever the person still has to accept (terms, statements, facts) comes first, on our own page in a browser.
        return attempt.Pending != Pending.None ? Refused(Refusal.AcceptancePending) : null;
    }

    private async Task<Refusal?> ReadBackAsync(Attempt attempt, string token, CancellationToken cancellationToken)
    {
        var state = await _zitadel.GetSessionAsync(attempt.SessionId!, token, cancellationToken);
        var now = _time.GetUtcNow();
        if (state is null)
        {
            return Refusal.Expired;
        }

        if (state.SessionId != attempt.SessionId || state.UserId is null || state.UserId != attempt.ExpectedUserId)
        {
            return Refusal.ForeignSession;
        }

        if (state.OtpEmailVerifiedAt is not { } confirmed)
        {
            return Refusal.NoCodeInSession;
        }

        if (now - confirmed > _options.CodeFreshness || (state.ExpiresAt is { } expires && expires <= now))
        {
            return Refusal.Expired;
        }

        return null;
    }

    private SignInResult Wrong(Attempt attempt)
    {
        attempt.Wrong++;
        _metrics.Refused(Refusal.WrongCode);
        return SignInResult.Refuse(Refusal.WrongCode, canRetry: attempt.Wrong < _options.MaxWrongCodes);
    }

    private SignInResult Refused(Refusal reason, bool canRetry = false)
    {
        _metrics.Refused(reason);
        return SignInResult.Refuse(reason, canRetry);
    }

    private Attempt? Find(string? id) => id is not null && _attempts.TryGetValue(id, out var attempt) ? attempt : null;

    private bool Expired(Attempt attempt) => _time.GetUtcNow() - attempt.Created > _options.AttemptLifetime;

    private void Sweep()
    {
        var now = _time.GetUtcNow();
        var limit = _options.AttemptLifetime + _options.VerifiedLifetime;
        foreach (var attempt in _attempts.Values.Where(a => now - a.Created > limit).ToList())
        {
            _attempts.TryRemove(attempt.Id, out _);
            _byLink.TryRemove(attempt.LinkToken, out _);
        }
    }

    private string Hash(string value) => Convert.ToHexStringLower(HMACSHA256.HashData(_hashKey, Encoding.UTF8.GetBytes(value)));

    private static string Token() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static bool FixedEquals(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    // The only log lines of the page that name a person or a refusal: the user id of a new person (never an address) and a reason code.
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Sign-in refused after the code check: {Reason}")]
    private static partial void LogRefusedAfterCheck(ILogger logger, Refusal reason);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "signup_completed {UserId}")]
    private static partial void LogSignUpCompleted(ILogger logger, string userId);

    [GeneratedRegex(@"^[^@\s]{1,64}@[^@\s]{1,189}\.[^@\s.]{2,}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"^[0-9]{4,12}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex DigitsPattern();
}
