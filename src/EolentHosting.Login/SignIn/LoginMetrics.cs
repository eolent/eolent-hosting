using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace EolentHosting.Login.SignIn;

/// <summary>Why the page refused something. The names are the values of the label <c>reason</c> of <c>refused_total</c>; the set is fixed so that no label can ever hold a person's data.</summary>
public enum Refusal
{
    /// <summary>No code was given.</summary>
    MissingCode,

    /// <summary>The identity provider refused the code (wrong, used or expired at its end).</summary>
    WrongCode,

    /// <summary>The sign-in was already completed once.</summary>
    Used,

    /// <summary>The attempt or the confirmed code is too old.</summary>
    Expired,

    /// <summary>The session read back belongs to another person or another session than the attempt's.</summary>
    ForeignSession,

    /// <summary>The session read back has no confirmed code.</summary>
    NoCodeInSession,

    /// <summary>Too many wrong codes in one attempt.</summary>
    TooManyTries,

    /// <summary>No attempt belongs to this browser.</summary>
    NoAttempt,

    /// <summary>The e-mailed link was opened in another browser than the one that asked.</summary>
    ForeignBrowser,

    /// <summary>The limit per address was reached.</summary>
    RateAddress,

    /// <summary>The limit per network was reached.</summary>
    RateNetwork,

    /// <summary>The context (authorization request or device code) is not valid.</summary>
    BadContext,

    /// <summary>A form came from another site.</summary>
    BadOrigin,

    /// <summary>The identity provider could not finish what the page asked.</summary>
    Upstream,

    /// <summary>A staff sign-in was refused by the tenant or domain rule.</summary>
    StaffRule,

    /// <summary>The facts of the sign-up form were missing or not valid.</summary>
    BadFacts,

    /// <summary>The sign-up form was used while sign-up is closed.</summary>
    SignUpClosed,

    /// <summary>The stated country (or Ukrainian region) of a sign-up is blocked.</summary>
    BlockedCountry,

    /// <summary>The country of the IP address of a sign-up is blocked.</summary>
    BlockedIp,

    /// <summary>The account is held: it cannot sign in until the hold is decided.</summary>
    Held,

    /// <summary>The terms or one of the two statements was not accepted on a form.</summary>
    NotAccepted,

    /// <summary>A sign-in was finished while the person still had to accept something.</summary>
    AcceptancePending,
}

/// <summary>How a person signed in; the values of the label <c>kind</c> of <c>logins_total</c>.</summary>
public enum LoginKind
{
    /// <summary>A browser sign-in with an e-mailed code.</summary>
    Code,

    /// <summary>A device approval (the command line).</summary>
    Device,

    /// <summary>A staff sign-in through the company's identity provider.</summary>
    Staff,
}

/// <summary>
/// The counters of the page, in the Prometheus text format (<c>/metrics</c>, internal network only). They hold counts and fixed labels, never an address, a domain, a network address or an identifier of a person.
/// <c>signups_started_total</c>: a new person was created. <c>signups_completed_total</c>: a new person's first code was confirmed. <c>logins_total{kind}</c>: a sign-in was finished. <c>refused_total{reason}</c>: something was refused.
/// <c>mail_queue_failed_total</c>: the page could not queue a mail. <c>upstream_errors_total</c>: the identity provider did not answer.
/// </summary>
public sealed class LoginMetrics
{
    private readonly ConcurrentDictionary<string, long> _counters = new();
    private readonly ConcurrentDictionary<string, double> _gauges = new();

    /// <summary>Creates the counters, all at zero, so that a scrape sees them before the first event.</summary>
    public LoginMetrics()
    {
        foreach (var name in new[] { "signups_started_total", "signups_completed_total", "mail_queue_failed_total", "upstream_errors_total" })
        {
            _counters[name] = 0;
        }

        foreach (var kind in Enum.GetValues<LoginKind>())
        {
            _counters[Key("logins_total", "kind", Label(kind))] = 0;
        }

        foreach (var reason in Enum.GetValues<Refusal>())
        {
            _counters[Key("refused_total", "reason", Label(reason))] = 0;
        }
    }

    /// <summary>A new person was created.</summary>
    public void SignUpStarted() => Add("signups_started_total");

    /// <summary>A new person's first code was confirmed.</summary>
    public void SignUpCompleted() => Add("signups_completed_total");

    /// <summary>A mail could not be queued.</summary>
    public void MailQueueFailed() => Add("mail_queue_failed_total");

    /// <summary>The identity provider did not answer.</summary>
    public void UpstreamError() => Add("upstream_errors_total");

    /// <summary>A sign-in was finished.</summary>
    public void Login(LoginKind kind) => Add(Key("logins_total", "kind", Label(kind)));

    /// <summary>Something was refused.</summary>
    public void Refused(Refusal reason) => Add(Key("refused_total", "reason", Label(reason)));

    /// <summary>Sets a gauge (a value that goes up and down, such as the number of open screening cases).</summary>
    public void SetGauge(string name, double value) => _gauges[name] = value;

    /// <summary>The value of a gauge (for tests).</summary>
    public double Gauge(string name) => _gauges.TryGetValue(name, out var v) ? v : 0;

    /// <summary>The value of a counter (for tests); the name as in the text, for example <c>refused_total{reason="used"}</c>.</summary>
    public long Value(string key) => _counters.TryGetValue(key, out var v) ? Interlocked.Read(ref v) : 0;

    /// <summary>The counter of a refusal (for tests).</summary>
    public long Value(Refusal reason) => Value(Key("refused_total", "reason", Label(reason)));

    /// <summary>The counters as Prometheus text.</summary>
    public string Render()
    {
        var text = new StringBuilder();
        foreach (var group in _counters.OrderBy(static c => c.Key, StringComparer.Ordinal).GroupBy(static c => c.Key.Split('{')[0]))
        {
            text.Append("# TYPE ").Append(group.Key).Append(" counter\n");
            foreach (var counter in group)
            {
                text.Append(counter.Key).Append(' ').Append(counter.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
        }

        foreach (var gauge in _gauges.OrderBy(static g => g.Key, StringComparer.Ordinal))
        {
            text.Append("# TYPE ").Append(gauge.Key).Append(" gauge\n").Append(gauge.Key).Append(' ').Append(gauge.Value.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>All counter keys (for tests that check that no label holds personal data).</summary>
    public IReadOnlyCollection<string> Keys => [.. _counters.Keys];

    private static string Key(string name, string label, string value) => $"{name}{{{label}=\"{value}\"}}";

    private static string Label(LoginKind kind) => kind.ToString().ToLowerInvariant();

    private static string Label(Refusal reason) => reason switch
    {
        Refusal.MissingCode => "missing_code",
        Refusal.WrongCode => "wrong_code",
        Refusal.Used => "used",
        Refusal.Expired => "expired",
        Refusal.ForeignSession => "foreign_session",
        Refusal.NoCodeInSession => "no_code_in_session",
        Refusal.TooManyTries => "too_many_tries",
        Refusal.NoAttempt => "no_attempt",
        Refusal.ForeignBrowser => "foreign_browser",
        Refusal.RateAddress => "rate_address",
        Refusal.RateNetwork => "rate_network",
        Refusal.BadContext => "bad_context",
        Refusal.BadOrigin => "bad_origin",
        Refusal.Upstream => "upstream",
        Refusal.StaffRule => "staff_rule",
        Refusal.BadFacts => "bad_facts",
        Refusal.SignUpClosed => "signup_closed",
        Refusal.BlockedCountry => "blocked_country",
        Refusal.BlockedIp => "blocked_ip",
        Refusal.Held => "held",
        Refusal.NotAccepted => "not_accepted",
        Refusal.AcceptancePending => "acceptance_pending",
        _ => throw new ArgumentOutOfRangeException(nameof(reason)),
    };

    private void Add(string key) => _counters.AddOrUpdate(key, 1, static (_, v) => v + 1);
}
