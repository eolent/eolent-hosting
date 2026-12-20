using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EolentHosting.LoginGate;

/// <summary>What the gate reads from the identity provider.</summary>
internal interface ISessionReader
{
    /// <summary>The session with its token; null when it does not exist or the token is wrong.</summary>
    Task<SessionFacts?> GetSessionAsync(string sessionId, string sessionToken, CancellationToken cancellationToken);

    /// <summary>The person's address, whether the provider marks it verified, and whether the external provider with this id is the only one they are linked to.</summary>
    Task<PersonFacts?> GetPersonAsync(string userId, string idpId, CancellationToken cancellationToken);
}

internal sealed record SessionFacts(string? UserId, DateTimeOffset? OtpEmailVerifiedAt, DateTimeOffset? IntentVerifiedAt, DateTimeOffset? ExpiresAt);

internal sealed record PersonFacts(string? Email, bool LinkedToIdp, bool EmailVerified = true);

/// <summary>The identity provider could not be asked.</summary>
internal sealed class ReaderUnavailableException : Exception
{
    public ReaderUnavailableException()
        : base("The identity provider did not answer.")
    {
    }

    public ReaderUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ReaderUnavailableException(string message)
        : base(message)
    {
    }
}

/// <summary>Why the gate refused. The names are the labels of <c>gate_refused_total</c>.</summary>
internal enum GateRefusal
{
    NoSession,
    SessionUnreadable,
    NoConfirmedCode,
    CodeTooOld,
    SessionExpired,
    NoPerson,
    ExternalNotAllowed,
    Unavailable,
}

internal sealed record GateDecision(bool Allowed, GateRefusal? Reason);

/// <summary>
/// The second lock. Before the provider approves a device or finishes a browser sign-in it asks this gate, which reads the session back and refuses unless it holds a confirmed e-mail code (not older than the limit) or an external
/// sign-in of a staff person: linked to the company's provider and with an address in the company's domains. It fails closed: anything it cannot read or understand is a refusal.
/// </summary>
internal sealed partial class ApprovalGate(ISessionReader reader, IOptions<GateOptions> options, TimeProvider time, ILogger<ApprovalGate> logger)
{
    private readonly ConcurrentDictionary<string, long> _refused = new();
    private long _allowed;

    public long Allowed => Interlocked.Read(ref _allowed);

    public long Refused(GateRefusal reason) => _refused.TryGetValue(reason.ToString(), out var n) ? n : 0;

    public string Render()
    {
        var text = new System.Text.StringBuilder("# TYPE gate_allowed_total counter\ngate_allowed_total ").Append(Allowed).Append("\n# TYPE gate_refused_total counter\n");
        foreach (var reason in Enum.GetValues<GateRefusal>())
        {
            text.Append("gate_refused_total{reason=\"").Append(ToLabel(reason)).Append("\"} ").Append(Refused(reason)).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>Decides on the <c>request</c> of the call: a request with no session that only denies or reports an error is let through (nothing is approved); everything else needs the session to prove itself.</summary>
    public async Task<GateDecision> DecideAsync(JsonNode? request, CancellationToken cancellationToken)
    {
        if (request is JsonObject obj && obj["session"] is not JsonObject && (obj["deny"] is not null || obj["error"] is not null))
        {
            return Allow();
        }

        var session = (request as JsonObject)?["session"] as JsonObject;
        if (session?["sessionId"]?.GetValue<string>() is not { Length: > 0 } id || session["sessionToken"]?.GetValue<string>() is not { Length: > 0 } token)
        {
            return Refuse(GateRefusal.NoSession);
        }

        try
        {
            var facts = await reader.GetSessionAsync(id, token, cancellationToken);
            if (facts is null)
            {
                return Refuse(GateRefusal.SessionUnreadable);
            }

            var now = time.GetUtcNow();
            if (facts.UserId is null)
            {
                return Refuse(GateRefusal.NoPerson);
            }

            if (facts.ExpiresAt is { } expires && expires <= now)
            {
                return Refuse(GateRefusal.SessionExpired);
            }

            var o = options.Value;
            if (facts.OtpEmailVerifiedAt is { } confirmed)
            {
                return now - confirmed <= o.CodeFreshness ? Allow() : Refuse(GateRefusal.CodeTooOld);
            }

            // An external sign-in ages like a code: a staff person whose session is still valid must sign in again after the same freshness.
            if (facts.IntentVerifiedAt is not { } intent || now - intent > o.CodeFreshness)
            {
                return Refuse(GateRefusal.NoConfirmedCode);
            }

            // An external sign-in is for staff only: linked to the company's provider, with an address in the company's domains.
            if (string.IsNullOrEmpty(o.StaffIdpId) || o.StaffDomains.Count == 0)
            {
                return Refuse(GateRefusal.ExternalNotAllowed);
            }

            var person = await reader.GetPersonAsync(facts.UserId, o.StaffIdpId, cancellationToken);
            var domain = person?.Email is { } email && email.Contains('@', StringComparison.Ordinal) ? email[(email.LastIndexOf('@') + 1)..] : null;
            return person is { LinkedToIdp: true, EmailVerified: true } && domain is not null && o.StaffDomains.Any(d => string.Equals(d, domain, StringComparison.OrdinalIgnoreCase))
                ? Allow()
                : Refuse(GateRefusal.ExternalNotAllowed);
        }
        catch (ReaderUnavailableException)
        {
            return Refuse(GateRefusal.Unavailable);
        }
    }

    private GateDecision Allow()
    {
        Interlocked.Increment(ref _allowed);
        return new GateDecision(true, null);
    }

    private GateDecision Refuse(GateRefusal reason)
    {
        _refused.AddOrUpdate(reason.ToString(), 1, static (_, v) => v + 1);
        LogRefused(logger, ToLabel(reason));
        return new GateDecision(false, reason);
    }

    private static string ToLabel(GateRefusal reason) => reason switch
    {
        GateRefusal.NoSession => "no_session",
        GateRefusal.SessionUnreadable => "session_unreadable",
        GateRefusal.NoConfirmedCode => "no_confirmed_code",
        GateRefusal.CodeTooOld => "code_too_old",
        GateRefusal.SessionExpired => "session_expired",
        GateRefusal.NoPerson => "no_person",
        GateRefusal.ExternalNotAllowed => "external_not_allowed",
        _ => "unavailable",
    };

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Approval refused: {Reason}")]
    private static partial void LogRefused(ILogger logger, string reason);
}
