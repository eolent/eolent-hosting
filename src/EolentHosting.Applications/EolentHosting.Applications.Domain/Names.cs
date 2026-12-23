using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace EolentHosting.Applications.Domain;

/// <summary>The short name of an application (A1).</summary>
public static class ShortNames
{
    /// <summary>The longest short name.</summary>
    public const int MaxLength = 40;

    /// <summary>Names that belong to the installation itself.</summary>
    public static readonly IReadOnlySet<string> Reserved = new HashSet<string>(StringComparer.Ordinal) { "console", "www", "api", "internal" };

    /// <summary>2 to 40 lower-case letters, digits and hyphens, starting with a letter, not ending with a hyphen. <c>xn--</c> is refused too: it would make an internationalised name of the address.</summary>
    public static bool IsValid(string? text)
        => text is { Length: >= 2 and <= MaxLength }
            && char.IsAsciiLetterLower(text[0])
            && text[^1] != '-'
            && text.All(static c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')
            && !text.StartsWith("xn--", StringComparison.Ordinal);
}

/// <summary>
/// The names of settings and secrets (C2 to C4). .NET configuration does not tell upper from lower case and reads <c>__</c> as a level, so names are compared the same way here:
/// two names that the application could not tell apart are one name.
/// </summary>
public static class ValueNames
{
    /// <summary>The longest name.</summary>
    public const int MaxLength = 200;

    /// <summary>The longest value of a setting or secret.</summary>
    public const int MaxValueLength = 4000;

    /// <summary>The issuer of the identity provider.</summary>
    public const string Authority = "AUTHENTICATION_AUTHORITY";

    /// <summary>The audience of the access tokens.</summary>
    public const string Audience = "AUTHENTICATION_AUDIENCE";

    /// <summary>The client id of the web project.</summary>
    public const string WebClientId = "WEB_CLIENT_ID";

    /// <summary>The scopes of the web project.</summary>
    public const string WebScope = "WEB_SCOPE";

    /// <summary>The address of the first administrator.</summary>
    public const string AdministratorEmail = "ADMINISTRATOR_EMAIL";

    /// <summary>Generated: the password of the application's database login (C3).</summary>
    public const string DatabasePassword = "POSTGRES_PASSWORD";

    /// <summary>Generated for sign-in mode <c>Own</c>: the key that signs its tokens (C3).</summary>
    public const string TokenSigningKey = "TOKENS_SIGNINGKEY";

    // What the renderer writes itself (C4): the connection, the key ring, the proxy, the runtime's own variables, and the long names behind the short ones above.
    private static readonly string[] Reserved =
    [
        DatabasePassword, TokenSigningKey, "APP_CONNECTION", "APP_VERSION", "SITE_ADDRESS", "HOST_UPSTREAM", "HTTP_PORT", "HTTPS_PORT", "PGGSSENCMODE", "PATH", "HOME",
        "Tokens__SigningKey", "Authentication__Authority", "Authentication__Audience",
    ];

    private static readonly string[] ReservedPrefixes =
    [
        "POSTGRES_", "COMPOSE_", "ASPNETCORE_", "DOTNET_", "VITE_", "LD_", "ConnectionStrings__", "Eolent__DataProtection__", "Identity__Bootstrap__TenantAdministrators__",
    ];

    /// <summary>The names that people cannot set, exactly. The operator keeps a copy of its own and a test compares the two.</summary>
    public static IReadOnlyList<string> ReservedNames => Reserved;

    /// <summary>The prefixes of the names that people cannot set.</summary>
    public static IReadOnlyList<string> ReservedNamePrefixes => ReservedPrefixes;

    /// <summary>Whether the text is a name at all: a letter or underscore, then letters, digits and underscores.</summary>
    public static bool IsValid(string? text)
        => text is { Length: >= 1 and <= MaxLength }
            && !char.IsAsciiDigit(text[0])
            && text.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>Whether the system sets it itself, so that people cannot (C3, C4).</summary>
    public static bool IsReserved(string name)
        => Reserved.Contains(name, StringComparer.OrdinalIgnoreCase) || ReservedPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>The settings a deployment cannot do without (C2).</summary>
    public static IReadOnlyList<string> Required(string tenancyMode, string signInMode)
        => signInMode == SignInModes.Hosted ? (tenancyMode == TenancyModes.OneOrganisation ? [AdministratorEmail] : [])
            : signInMode != SignInModes.Oidc ? []
            : tenancyMode == TenancyModes.OneOrganisation ? [Authority, Audience, WebClientId, WebScope, AdministratorEmail]
            : [Authority, Audience, WebClientId, WebScope];

    /// <summary>The settings the Console writes itself for a hosted application, from the client it made: nobody sets them by hand (AD2).</summary>
    public static readonly IReadOnlyList<string> HostedGenerated = [Authority, Audience, WebClientId, WebScope];

    /// <summary>The secrets the system makes (C3).</summary>
    public static IReadOnlyList<string> GeneratedFor(string signInMode) => signInMode == SignInModes.Own ? [DatabasePassword, TokenSigningKey] : [DatabasePassword];
}

/// <summary>Host names of own domains and of the root domain (N1, N2).</summary>
public static class HostNames
{
    /// <summary>The longest host name.</summary>
    public const int MaxLength = 253;

    /// <summary>The lower-case ASCII form, or null when the text is not a host name with at least two labels. An address, a wildcard, a port or a path is not one.</summary>
    public static string? Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string ascii;
        try
        {
            ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(text.Trim().TrimEnd('.')).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return null;
        }

        var labels = ascii.Split('.');
        var valid = ascii.Length <= MaxLength && labels.Length >= 2
            && labels.All(static l => l.Length is >= 1 and <= 63 && l[0] != '-' && l[^1] != '-' && l.All(static c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-'))
            && labels[^1].Any(char.IsAsciiLetterLower);
        return valid ? ascii : null;
    }

    /// <summary>Whether <paramref name="hostName"/> is the root domain or below it: those names belong to the installation (N1).</summary>
    public static bool IsUnder(string hostName, string rootDomain)
        => hostName == rootDomain || hostName.EndsWith("." + rootDomain, StringComparison.Ordinal);
}
