using System;
using System.Collections.Generic;

namespace EolentHosting.LoginGate;

/// <summary>The settings of the gate (section <c>Gate</c>, environment <c>Gate__...</c>). The keys are secrets: give them as files.</summary>
public sealed class GateOptions
{
    /// <summary>The identity provider's API as the gate reaches it.</summary>
    public string ZitadelUrl { get; set; } = string.Empty;

    /// <summary>The provider's external host name, sent as <c>x-zitadel-instance-host</c> when the gate reaches it by another name.</summary>
    public string ZitadelInstanceHost { get; set; } = string.Empty;

    /// <summary>The key of the gate's own machine user. It only reads (instance role <c>IAM_OWNER_VIEWER</c>): it cannot sign anybody in, and it is not the key of the login page.</summary>
    public string ReaderKey { get; set; } = string.Empty;

    /// <summary>A file that holds <see cref="ReaderKey"/>.</summary>
    public string ReaderKeyFile { get; set; } = string.Empty;

    /// <summary>The signing key of the request target that the provider made for this gate; every call is checked against it.</summary>
    public string SigningKey { get; set; } = string.Empty;

    /// <summary>A file that holds <see cref="SigningKey"/>.</summary>
    public string SigningKeyFile { get; set; } = string.Empty;

    /// <summary>The longest age of a confirmed code at the approval.</summary>
    public TimeSpan CodeFreshness { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The longest age of a signature's timestamp.</summary>
    public TimeSpan SignatureTolerance { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The id, at the identity provider, of the company's external sign-in. An external sign-in (staff) is approved only for a person linked to this provider. Empty: no external sign-in is approved.</summary>
    public string StaffIdpId { get; set; } = string.Empty;

    /// <summary>The company's e-mail domains; a staff person's address must be in one of them.</summary>
    public List<string> StaffDomains { get; set; } = [];

    /// <summary>The port that serves <c>/metrics</c> (only it is served there); 0 serves it on every port.</summary>
    public int MetricsPort { get; set; }
}
