using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Login.SignIn;
using EolentHosting.Login.Zitadel;
using Microsoft.Extensions.Logging;

namespace EolentHosting.Login.Tests;

/// <summary>A clock the tests move.</summary>
internal sealed class FakeTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>
/// An identity provider that behaves like the real one where it matters here: a wrong code is refused, a session whose user was checked but whose code was not is readable and valid (it does NOT insist on the code),
/// and the code is handed back to the caller. A test can swap the read-back to play a foreign or a code-less session.
/// </summary>
internal sealed class FakeZitadel : IZitadelApi
{
    private int _counter;
    private readonly ConcurrentDictionary<string, string> _users = new();
    private readonly ConcurrentDictionary<string, FakeSession> _sessions = new();

    public sealed class FakeSession(string id, string token, string userId)
    {
        public string Id { get; } = id;
        public string Token { get; set; } = token;
        public string UserId { get; } = userId;
        public string? Code { get; set; }
        public DateTimeOffset? Verified { get; set; }
    }

    public FakeTime Time { get; } = new();

    public List<string> Calls { get; } = [];

    public bool Down { get; set; }

    public Func<string, SessionState?>? ReadBackOverride { get; set; }

    public string? CallbackUrl { get; set; } = "https://console.example.test/callback?code=abc";

    public HashSet<string> DeviceCodes { get; } = [];

    public List<string> Approved { get; } = [];

    public void AddUser(string email) => _users[email] = "u" + Interlocked.Increment(ref _counter);

    public bool HasUser(string email) => _users.ContainsKey(email);

    public string UserId(string email) => _users[email];

    public FakeSession Session(string id) => _sessions[id];

    public IEnumerable<FakeSession> Sessions => _sessions.Values;

    public Task<SessionRef?> CreateSessionAsync(string loginName, CancellationToken cancellationToken)
    {
        Calls.Add("create-session");
        Check();
        if (!_users.TryGetValue(loginName, out var userId))
        {
            return Task.FromResult<SessionRef?>(null);
        }

        var session = new FakeSession("s" + Interlocked.Increment(ref _counter), "t" + Interlocked.Increment(ref _counter), userId);
        _sessions[session.Id] = session;
        return Task.FromResult<SessionRef?>(new SessionRef(session.Id, session.Token));
    }

    public HashSet<string> UsersWithoutCode { get; } = [];

    public Task<bool> EnsureOtpEmailAsync(string userId, CancellationToken cancellationToken)
    {
        Calls.Add("ensure-otp");
        Check();
        UsersWithoutCode.Remove(userId);
        return Task.FromResult(true);
    }

    public Task<Challenge?> ChallengeOtpEmailAsync(string sessionId, CancellationToken cancellationToken)
    {
        Calls.Add("challenge");
        Check();
        if (UsersWithoutCode.Contains(_sessions[sessionId].UserId))
        {
            return Task.FromResult<Challenge?>(null);
        }
        var session = _sessions[sessionId];
        session.Code = (10000000 + (Interlocked.Increment(ref _counter) * 7919 % 89999999)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        session.Token = "t" + Interlocked.Increment(ref _counter);
        return Task.FromResult<Challenge?>(new Challenge(session.Code, session.Token));
    }

    public Task<string?> CheckOtpEmailAsync(string sessionId, string code, CancellationToken cancellationToken)
    {
        Calls.Add("check");
        Check();
        var session = _sessions[sessionId];
        if (session.Code is null || session.Code != code)
        {
            return Task.FromResult<string?>(null);
        }

        session.Code = null;
        session.Verified = Time.GetUtcNow();
        session.Token = "t" + Interlocked.Increment(ref _counter);
        return Task.FromResult<string?>(session.Token);
    }

    public Task<SessionState?> GetSessionAsync(string sessionId, string sessionToken, CancellationToken cancellationToken)
    {
        Calls.Add("read-back");
        Check();
        if (ReadBackOverride is { } over)
        {
            return Task.FromResult(over(sessionId));
        }

        // Like the real provider: only the session's latest token reads it.
        return Task.FromResult(_sessions.TryGetValue(sessionId, out var s) && s.Token == sessionToken ? new SessionState(s.Id, s.UserId, s.Verified, null, null) : null);
    }

    public Task<string?> CreatePersonAsync(string email, CancellationToken cancellationToken)
    {
        Calls.Add("create-person");
        Check();
        AddUser(email);
        return Task.FromResult<string?>(_users[email]);
    }

    public Task<string?> FinalizeAuthRequestAsync(string authRequestId, SessionRef session, CancellationToken cancellationToken)
    {
        Calls.Add("finalize");
        Check();
        return Task.FromResult(CallbackUrl);
    }

    public Task<DeviceRequest?> GetDeviceRequestAsync(string userCode, CancellationToken cancellationToken)
    {
        Check();
        return Task.FromResult(DeviceCodes.Contains(userCode) ? new DeviceRequest("d-" + userCode, "Eolent command line") : null);
    }

    public Task<bool> ApproveDeviceAsync(string requestId, SessionRef session, CancellationToken cancellationToken)
    {
        Calls.Add("approve");
        Check();
        Approved.Add(requestId);
        return Task.FromResult(true);
    }

    public Task<bool> DenyDeviceAsync(string requestId, CancellationToken cancellationToken)
    {
        Calls.Add("deny");
        return Task.FromResult(true);
    }

    private void Check()
    {
        if (Down)
        {
            throw new ZitadelUnavailableException();
        }
    }
}

/// <summary>Records what would be mailed; can fail.</summary>
internal sealed class FakeMailer : ICodeMailer
{
    public List<(string Key, string To, string Code, string Link)> Sent { get; } = [];

    public bool Fail { get; set; }

    public Task<bool> QueueAsync(string attemptKey, string email, string code, string linkUrl, CancellationToken cancellationToken)
    {
        if (Fail)
        {
            return Task.FromResult(false);
        }

        Sent.Add((attemptKey, email, code, linkUrl));
        return Task.FromResult(true);
    }
}

/// <summary>Keeps every log line (the message with its arguments).</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<string> Lines { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        => Lines.Enqueue(formatter(state, exception) + (state is IEnumerable<KeyValuePair<string, object?>> pairs ? " | " + string.Join(", ", pairs.Select(static p => $"{p.Key}={p.Value}")) : string.Empty));
}
