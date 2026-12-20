using System;
using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Login.Zitadel;

/// <summary>A session as the identity provider made it: the id and the token to act on it.</summary>
public sealed record SessionRef(string SessionId, string SessionToken);

/// <summary>The e-mail code the provider made, and the session's new token (every change of a session gives it a new token).</summary>
public sealed record Challenge(string Code, string SessionToken);

/// <summary>What the identity provider says about a session when it is read back: who and which factors were confirmed, and when.</summary>
public sealed record SessionState(string SessionId, string? UserId, DateTimeOffset? OtpEmailVerifiedAt, DateTimeOffset? IntentVerifiedAt, DateTimeOffset? ExpiresAt);

/// <summary>A device authorization request (the laptop's `eolent login`): the id to approve and the name of the client that asks.</summary>
public sealed record DeviceRequest(string Id, string ClientName);

/// <summary>
/// The calls of the identity provider's session API that this page needs, and no other: a person is signed in only through them. A call that the provider refuses answers null (or false); a provider that does not answer throws
/// <see cref="ZitadelUnavailableException"/>. Nothing here logs an address, a code or a token.
/// </summary>
public interface IZitadelApi
{
    /// <summary>Starts a session for the login name; null when there is no such user.</summary>
    Task<SessionRef?> CreateSessionAsync(string loginName, CancellationToken cancellationToken);

    /// <summary>Asks the provider for an e-mail code and takes it back with the session's new token (it sends nothing); null when it cannot (no e-mail code is registered for the user).</summary>
    Task<Challenge?> ChallengeOtpEmailAsync(string sessionId, CancellationToken cancellationToken);

    /// <summary>Checks the code in the session; the session's new token, or null when the provider refuses the code (wrong, used or expired).</summary>
    Task<string?> CheckOtpEmailAsync(string sessionId, string code, CancellationToken cancellationToken);

    /// <summary>Reads the session back; null when it does not exist (any more) or the token is wrong.</summary>
    Task<SessionState?> GetSessionAsync(string sessionId, string sessionToken, CancellationToken cancellationToken);

    /// <summary>Creates a person with a verified address and the e-mail code registered; the user id, or null when it could not (the address is taken).</summary>
    Task<string?> CreatePersonAsync(string email, CancellationToken cancellationToken);

    /// <summary>Registers the e-mail code for a person who has none (a person whose creation stopped half way); true when it is registered now or already was.</summary>
    Task<bool> EnsureOtpEmailAsync(string userId, CancellationToken cancellationToken);

    /// <summary>Finishes an OIDC authorization request with the session; the address to send the browser to, or null.</summary>
    Task<string?> FinalizeAuthRequestAsync(string authRequestId, SessionRef session, CancellationToken cancellationToken);

    /// <summary>Looks a device user code up; null when it is unknown or expired.</summary>
    Task<DeviceRequest?> GetDeviceRequestAsync(string userCode, CancellationToken cancellationToken);

    /// <summary>Approves a device request for the session.</summary>
    Task<bool> ApproveDeviceAsync(string requestId, SessionRef session, CancellationToken cancellationToken);

    /// <summary>Denies a device request.</summary>
    Task<bool> DenyDeviceAsync(string requestId, CancellationToken cancellationToken);
}

/// <summary>The identity provider did not answer (network or server error).</summary>
public sealed class ZitadelUnavailableException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ZitadelUnavailableException()
        : base("The identity provider did not answer.")
    {
    }

    /// <summary>Creates the exception.</summary>
    public ZitadelUnavailableException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    public ZitadelUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
