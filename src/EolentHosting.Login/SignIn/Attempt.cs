using System;
using System.Threading;

namespace EolentHosting.Login.SignIn;

/// <summary>What the person is signing in to.</summary>
public enum ContextKind
{
    /// <summary>Nothing in particular (the page was opened by hand).</summary>
    None,

    /// <summary>An OIDC authorization request of the browser (the Console's sign-in).</summary>
    AuthRequest,

    /// <summary>A device user code (the command line's `eolent login`).</summary>
    Device,
}

/// <summary>The thing the person signs in to: the kind and the id or code.</summary>
public sealed record SignInContext(ContextKind Kind, string Value)
{
    /// <summary>The page was opened by hand.</summary>
    public static SignInContext None { get; } = new(ContextKind.None, string.Empty);
}

/// <summary>
/// One sign-in, as the page keeps it in memory: the session at the identity provider, who it must belong to, the code while it waits to be confirmed by the e-mailed link, and what has happened to it. An attempt for an address
/// that cannot sign in (unknown, or the limit is reached) is the same object with no session, so that the answers are the same. The address is held only in memory, after the provider has a session for it, for the record of an acceptance.
/// </summary>
internal sealed class Attempt(string id, string linkToken, SignInContext context, DateTimeOffset created)
{
    private int _consumed;

    /// <summary>The secret that the browser holds (cookie).</summary>
    public string Id { get; } = id;

    /// <summary>The secret that the e-mailed link holds; it works only together with <see cref="Id"/> in the cookie.</summary>
    public string LinkToken { get; } = linkToken;

    public SignInContext Context { get; } = context;

    public DateTimeOffset Created { get; } = created;

    public SemaphoreSlim Gate { get; } = new(1, 1);

    public string? SessionId { get; set; }

    public string? SessionToken { get; set; }

    public string? ExpectedUserId { get; set; }

    /// <summary>The code, until it is confirmed or the attempt ends: the link's button submits it.</summary>
    public string? Code { get; set; }

    public bool IsNewPerson { get; set; }

    /// <summary>The verified address, in memory for the life of the attempt only, for the record of an acceptance; never logged or counted.</summary>
    public string? Email { get; set; }

    /// <summary>What the person still has to be asked before the sign-in finishes.</summary>
    public SignUp.Pending Pending { get; set; }

    public int Wrong { get; set; }

    public DateTimeOffset? VerifiedAt { get; set; }

    public bool Dead { get; set; }

    public bool IsDecoy => SessionId is null;

    /// <summary>Marks the sign-in as used; true only the first time.</summary>
    public bool TryConsume() => Interlocked.Exchange(ref _consumed, 1) == 0;

    public bool Consumed => Volatile.Read(ref _consumed) == 1;
}
