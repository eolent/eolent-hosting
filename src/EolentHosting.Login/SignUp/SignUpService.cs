using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace EolentHosting.Login.SignUp;

/// <summary>A sign-up as the page hands it to the sign-in: the facts, the address it came from and that address's country.</summary>
public sealed record SignUpRequest(SignUpFacts Facts, IPAddress Ip, string? IpCountry);

/// <summary>The checks and the records of a sign-up. The checks run before the person exists at the identity provider and before any code is mailed.</summary>
public sealed partial class SignUpService
{
    private readonly ISignUpStore _store;
    private readonly IComplianceLog _log;
    private readonly IIpCountryLookup _ips;
    private readonly TimeProvider _time;
    private readonly ILogger<SignUpService> _logger;

    /// <summary>Creates the service.</summary>
    public SignUpService(ISignUpStore store, IComplianceLog log, IIpCountryLookup ips, TimeProvider time, ILogger<SignUpService> logger)
    {
        _store = store;
        _log = log;
        _ips = ips;
        _time = time;
        _logger = logger;
    }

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
            await _store.SaveAsync(
                new SignUpRecord
                {
                    UserId = userId,
                    Email = email,
                    Name = facts.Name,
                    Organisation = facts.Organisation,
                    Country = facts.Country,
                    Region = facts.Region,
                    SignUpIp = request.Ip.ToString(),
                    IpCountry = request.IpCountry,
                    CreatedAt = _time.GetUtcNow(),
                },
                cancellationToken);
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

    /// <summary>The facts kept for an account, or null.</summary>
    public Task<SignUpRecord?> FindAsync(string userId, CancellationToken cancellationToken) => _store.FindAsync(userId, cancellationToken);

    [LoggerMessage(EventId = 10, Level = LogLevel.Error, Message = "signup_record_failed")]
    private static partial void LogRecordFailed(ILogger logger);
}
