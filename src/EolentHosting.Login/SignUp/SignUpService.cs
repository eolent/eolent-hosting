using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Login.SignUp.Screening;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EolentHosting.Login.SignUp;

/// <summary>A sign-up as the page hands it to the sign-in: the facts, the address it came from and that address's country.</summary>
public sealed record SignUpRequest(SignUpFacts Facts, IPAddress Ip, string? IpCountry, Ticks? Ticks = null);

/// <summary>The outcome of the checks before an account is created.</summary>
public enum SignUpVerdict
{
    /// <summary>Nothing stops it.</summary>
    Allowed,

    /// <summary>The stated country is blocked.</summary>
    BlockedCountry,

    /// <summary>The stated Ukrainian region is blocked (occupied).</summary>
    BlockedRegion,

    /// <summary>The country of the IP address is blocked.</summary>
    BlockedIp,

    /// <summary>There is no blocked list, so nothing can be allowed.</summary>
    NoList,

    /// <summary>There are no terms in force, so nobody can sign up.</summary>
    NoTerms,

    /// <summary>The terms or one of the two statements was not accepted.</summary>
    NotAccepted,

    /// <summary>The sanctions lists are not loaded or are stale, so nobody can be screened.</summary>
    NoScreening,
}

/// <summary>The outcome of accepting at sign-in (an existing account's acceptance step).</summary>
public enum AcceptOutcome
{
    /// <summary>Kept.</summary>
    Accepted,

    /// <summary>Something that is asked was not ticked, or the facts are missing.</summary>
    Incomplete,

    /// <summary>The stated country is blocked: the account is held.</summary>
    Held,

    /// <summary>There is nothing to accept (no terms in force).</summary>
    NothingToAccept,
}

/// <summary>The checks and the records of a sign-up. The checks run before the person exists at the identity provider and before any code is mailed.</summary>
public sealed partial class SignUpService
{
    private readonly ISignUpStore _store;
    private readonly IComplianceLog _log;
    private readonly IIpCountryLookup _ips;
    private readonly TimeProvider _time;
    private readonly ILogger<SignUpService> _logger;
    private readonly IBlockedCountries _blocked;
    private readonly LoginOptions _options;
    private readonly ITermsSource _terms;
    private readonly ScreeningService? _screening;
    private readonly PrivacyNotice? _privacy;

    /// <summary>Creates the service.</summary>
    public SignUpService(ISignUpStore store, IComplianceLog log, IIpCountryLookup ips, IBlockedCountries blocked, ITermsSource terms, IOptions<LoginOptions> options, TimeProvider time, ILogger<SignUpService> logger, ScreeningService? screening = null, PrivacyNotice? privacy = null)
    {
        _screening = screening;
        _privacy = privacy;
        _terms = terms;
        _blocked = blocked;
        _options = options.Value;
        _store = store;
        _log = log;
        _ips = ips;
        _time = time;
        _logger = logger;
    }

    // Every acceptance names the identity provider that verified the person; without the issuer set the record could not say which, so sign-up stays closed.
    // Name screening against the sanctions lists can be switched off (Login:ScreeningEnabled=false) while the lists cannot be had; the country checks and the two statements stay.
    private bool ScreeningOn => _options.ScreeningEnabled && _screening is not null;

    private bool HasIssuer => !string.IsNullOrWhiteSpace(_options.Issuer);

    /// <summary>Whether the sign-up form is available: sign-up is switched on, there is a readable blocked list (without one we do not know what we refuse), terms in force, the issuer is set, the sanctions lists are loaded and fresh and the privacy notice exists; otherwise it stays closed.</summary>
    public bool IsOpen => _options.SignUpOpen && _blocked.Current is not null && _terms.Current is not null && HasIssuer && (!ScreeningOn || _screening!.Lists is not null) && (_privacy is null || _privacy.Text is not null);

    /// <summary>The terms and statements a person is asked to accept now, or null when there are no terms in force (or no list).</summary>
    public AcceptanceTexts? Texts => _terms.Current is { } terms && _blocked.Current is { } list ? AcceptanceTexts.Of(terms, list) : null;

    /// <summary>The blocked list as it is now, or null.</summary>
    public BlockedList? BlockedNow => _blocked.Current;

    /// <summary>The address to write to when a refusal is a mistake (may be empty).</summary>
    public string ContactAddress => _options.ContactAddress;

    /// <summary>Applies the blocked list to a sign-up: by the stated country and region, and, as a second signal, by the country of the IP address. Nothing is recorded.</summary>
    public SignUpVerdict Evaluate(SignUpRequest request)
    {
        if (_blocked.Current is not { } list)
        {
            return SignUpVerdict.NoList;
        }

        if (_terms.Current is null || !HasIssuer || (_privacy is not null && _privacy.Text is null))
        {
            return SignUpVerdict.NoTerms;
        }

        if (ScreeningOn && _screening!.Lists is null)
        {
            return SignUpVerdict.NoScreening;
        }

        if (request.Ticks is not { Terms: true, Statement1: true, Statement2: true })
        {
            return SignUpVerdict.NotAccepted;
        }

        var facts = request.Facts;
        if (list.Countries.Contains(facts.Country))
        {
            return SignUpVerdict.BlockedCountry;
        }

        if (list.BlocksStated(facts.Country, facts.Region))
        {
            return SignUpVerdict.BlockedRegion;
        }

        return list.BlocksIp(request.IpCountry) ? SignUpVerdict.BlockedIp : SignUpVerdict.Allowed;
    }

    /// <summary>Applies the list and, when it refuses, records the attempt (the reason, the stated country, the address and its country: no name, no e-mail address) and logs the reason only.</summary>
    public async Task<SignUpVerdict> CheckAsync(SignUpRequest request, CancellationToken cancellationToken)
    {
        var verdict = Evaluate(request);
        if (verdict is SignUpVerdict.Allowed or SignUpVerdict.NoList or SignUpVerdict.NoTerms or SignUpVerdict.NoScreening or SignUpVerdict.NotAccepted)
        {
            return verdict;
        }

        LogRefused(_logger, verdict);
        try
        {
            await _log.AppendAsync("refused", null, new { reason = verdict.ToString(), country = request.Facts.Country, region = request.Facts.Region, ip = request.Ip.ToString(), ipCountry = request.IpCountry }, cancellationToken);
        }
#pragma warning disable CA1031 // The refusal stands whether or not it could be recorded.
        catch (Exception)
#pragma warning restore CA1031
        {
            LogRecordFailed(_logger);
        }

        return verdict;
    }

    /// <summary>Whether the account is fully held (it cannot sign in).</summary>
    public async Task<bool> IsHeldFullyAsync(string userId, CancellationToken cancellationToken)
        => await _store.FindAsync(userId, cancellationToken) is { Hold: HoldKind.Full };

    /// <summary>
    /// Applies the blocked list to every account when the list has changed since it was last applied: an account whose stated country (or region) is now blocked is held fully at once (a country is a fact, not a similarity), with a record.
    /// Returns how many accounts were newly held; -1 when there is no list or it is unchanged.
    /// </summary>
    public async Task<int> RecheckBlockedAsync(CancellationToken cancellationToken)
    {
        if (_blocked.Current is not { } list)
        {
            return -1;
        }

        if (await _log.LatestAsync("blocked_list_applied", cancellationToken) is { } last && last.Json.Contains(list.Version, StringComparison.Ordinal))
        {
            return -1;
        }

        var held = 0;
        foreach (var record in await _store.ListAsync(cancellationToken))
        {
            if (record.Hold == HoldKind.Full || !list.BlocksStated(record.Country, record.Region))
            {
                continue;
            }

            // The record first: if the hold cannot be saved the pass is tried again and the account is still seen; a hold without its record cannot happen.
            await _log.AppendAsync("held", record.UserId, new { reason = "blocked_country", country = record.Country, region = record.Region, listVersion = list.Version }, cancellationToken);
            if (await _store.SetHoldAsync(record.UserId, HoldKind.Full, "blocked_country", _time.GetUtcNow(), cancellationToken))
            {
                held++;
            }
        }

        await _log.AppendAsync("blocked_list_applied", null, new { version = list.Version, held }, cancellationToken);
        LogRechecked(_logger, held);
        return held;
    }

    /// <summary>All accounts' facts.</summary>
    public Task<IReadOnlyList<SignUpRecord>> ListAsync(CancellationToken cancellationToken) => _store.ListAsync(cancellationToken);

    /// <summary>The country of the address, from the list.</summary>
    public string? IpCountryOf(IPAddress ip) => _ips.CountryOf(ip);

    /// <summary>
    /// Keeps the facts of the account that was just created and a record of the sign-up. When it fails the account has no facts: the sign-in then asks for them before it finishes (the acceptance step), so nobody gets in without.
    /// The failure is logged without any personal data and answered false: the sign-in then mails no code for this attempt.
    /// </summary>
    public async Task<bool> RecordCreatedAsync(string userId, string email, SignUpRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var facts = request.Facts;
            var now = _time.GetUtcNow();
            var texts = Texts;
            var record = new SignUpRecord
            {
                UserId = userId,
                Email = email,
                Name = facts.Name,
                Organisation = facts.Organisation,
                Country = facts.Country,
                Region = facts.Region,
                SignUpIp = request.Ip.ToString(),
                IpCountry = request.IpCountry,
                CreatedAt = now,
            };
            if (texts is not null && request.Ticks is { Terms: true, Statement1: true, Statement2: true })
            {
                EfSignUpStore.Accept(record, texts.Terms.Version, texts.StatementsVersion, now);
            }

            await _store.SaveAsync(record, cancellationToken);
            if (ScreeningOn)
            {
                try
                {
                    await _screening!.ScreenNewAsync(record, cancellationToken);
                }
#pragma warning disable CA1031 // Rethrown below: the failure still ends the sign-up, after the account is held.
                catch (Exception)
#pragma warning restore CA1031
                {
                    // Not screened: held fully until a later pass screens it (the pass retries these holds).
                    await _store.SetHoldAsync(userId, HoldKind.Full, "screening_error", _time.GetUtcNow(), cancellationToken);
                    throw;
                }
            }

            if (record.TermsVersion is not null && texts is not null)
            {
                await _log.AppendAsync("acceptance", userId, AcceptanceDetails(texts, new Ticks(true, true, true), email, request.Ip, request.IpCountry, "signup"), cancellationToken);
            }

            await _log.AppendAsync("signup", userId, new { facts.Name, facts.Organisation, facts.Country, facts.Region, ip = request.Ip.ToString(), ipCountry = request.IpCountry }, cancellationToken);
            return true;
        }
#pragma warning disable CA1031 // Whatever the store does, the sign-in goes on and asks again later.
        catch (Exception)
#pragma warning restore CA1031
        {
            LogRecordFailed(_logger);
            return false;
        }
    }

    /// <summary>What the person still has to be asked at sign-in: the facts (no record), the terms (never accepted or a new version), the statements (never confirmed, or the wording or the list changed).</summary>
    public async Task<Pending> NeededAsync(string userId, CancellationToken cancellationToken)
    {
        if (Texts is not { } texts)
        {
            return Pending.None;
        }

        if (await _store.FindAsync(userId, cancellationToken) is not { } record)
        {
            return Pending.Facts | Pending.Terms | Pending.Statements;
        }

        return (record.TermsVersion == texts.Terms.Version ? Pending.None : Pending.Terms) | (record.StatementsVersion == texts.StatementsVersion ? Pending.None : Pending.Statements);
    }

    /// <summary>
    /// Keeps what an existing account was asked at sign-in: the facts when it had none, the terms and the statements as far as they were due. Each answer is stored with the exact text, its version, the time, the address and its country,
    /// the verified address and the identity (issuer and subject), as an entry that is never changed. A stated country that is blocked holds the account.
    /// </summary>
    public async Task<AcceptOutcome> AcceptAsync(string userId, string email, Pending pending, SignUpFacts? facts, Ticks ticks, IPAddress ip, string? ipCountry, CancellationToken cancellationToken)
    {
        if (Texts is not { } texts)
        {
            return AcceptOutcome.NothingToAccept;
        }

        if (!HasIssuer)
        {
            // The record would not say which provider verified the person: the step is refused, not lifted.
            return AcceptOutcome.Incomplete;
        }

        if ((pending.HasFlag(Pending.Terms) && !ticks.Terms) || (pending.HasFlag(Pending.Statements) && !(ticks.Statement1 && ticks.Statement2)) || (pending.HasFlag(Pending.Facts) && facts is null))
        {
            return AcceptOutcome.Incomplete;
        }

        var now = _time.GetUtcNow();
        var held = false;
        if (pending.HasFlag(Pending.Facts))
        {
            held = _blocked.Current is { } list && (list.BlocksStated(facts!.Country, facts.Region) || list.BlocksIp(ipCountry));
            await _store.SaveAsync(
                new SignUpRecord { UserId = userId, Email = email, Name = facts!.Name, Organisation = facts.Organisation, Country = facts.Country, Region = facts.Region, SignUpIp = ip.ToString(), IpCountry = ipCountry, CreatedAt = now },
                cancellationToken);
            await _log.AppendAsync("facts_added", userId, new { facts.Name, facts.Organisation, facts.Country, facts.Region, ip = ip.ToString(), ipCountry }, cancellationToken);
        }

        await _store.SetAcceptanceAsync(userId, pending.HasFlag(Pending.Terms) ? texts.Terms.Version : null, pending.HasFlag(Pending.Statements) ? texts.StatementsVersion : null, now, cancellationToken);
        await _log.AppendAsync("acceptance", userId, AcceptanceDetails(texts, ticks, email, ip, ipCountry, "signin", pending), cancellationToken);
        if (held)
        {
            await _store.SetHoldAsync(userId, HoldKind.Full, "blocked_country", now, cancellationToken);
            await _log.AppendAsync("held", userId, new { reason = "blocked_country", country = facts!.Country, region = facts.Region }, cancellationToken);
            return AcceptOutcome.Held;
        }

        return AcceptOutcome.Accepted;
    }

    private object AcceptanceDetails(AcceptanceTexts texts, Ticks ticks, string email, IPAddress ip, string? ipCountry, string at, Pending? pending = null)
        => new
        {
            at,
            termsVersion = pending is null || pending.Value.HasFlag(Pending.Terms) ? texts.Terms.Version : null,
            termsAccepted = pending is null || pending.Value.HasFlag(Pending.Terms) ? ticks.Terms : (bool?)null,
            statementsVersion = pending is null || pending.Value.HasFlag(Pending.Statements) ? texts.StatementsVersion : null,
            statement1 = pending is null || pending.Value.HasFlag(Pending.Statements) ? new { text = texts.Statement1, answer = ticks.Statement1 } : null,
            statement2 = pending is null || pending.Value.HasFlag(Pending.Statements) ? new { text = texts.Statement2, answer = ticks.Statement2 } : null,
            email,
            ip = ip.ToString(),
            ipCountry,
            issuer = _options.Issuer,
        };

    /// <summary>The facts kept for an account, or null.</summary>
    public Task<SignUpRecord?> FindAsync(string userId, CancellationToken cancellationToken) => _store.FindAsync(userId, cancellationToken);

    [LoggerMessage(EventId = 11, Level = LogLevel.Information, Message = "signup_refused {Verdict}")]
    private static partial void LogRefused(ILogger logger, SignUpVerdict verdict);

    [LoggerMessage(EventId = 12, Level = LogLevel.Information, Message = "blocked_list_applied held={Held}")]
    private static partial void LogRechecked(ILogger logger, int held);

    [LoggerMessage(EventId = 10, Level = LogLevel.Error, Message = "signup_record_failed")]
    private static partial void LogRecordFailed(ILogger logger);
}
