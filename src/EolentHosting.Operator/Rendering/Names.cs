using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace EolentHosting.Operator.Rendering;

/// <summary>
/// What the renderer accepts as a name (PRD, F3). The rules are the Console's (A1, C2, C4) written again on purpose: the renderer does not take its protection from the one it protects against.
/// A test compares the reserved names with the Console's.
/// </summary>
public static partial class Names
{
    /// <summary>The longest short name of an application.</summary>
    public const int MaxApplicationLength = 40;

    /// <summary>The longest name of a setting or secret.</summary>
    public const int MaxValueNameLength = 200;

    /// <summary>The longest value of a setting or secret.</summary>
    public const int MaxValueLength = 4000;

    /// <summary>The settings that have a short name, and the names the application reads them under.</summary>
    public const string Authority = "AUTHENTICATION_AUTHORITY";

    /// <summary>The audience of the access tokens.</summary>
    public const string Audience = "AUTHENTICATION_AUDIENCE";

    /// <summary>The client id of the web project; built into its files, not a runtime value.</summary>
    public const string WebClientId = "WEB_CLIENT_ID";

    /// <summary>The scopes of the web project; built into its files, not a runtime value.</summary>
    public const string WebScope = "WEB_SCOPE";

    /// <summary>The address of the first administrator.</summary>
    public const string AdministratorEmail = "ADMINISTRATOR_EMAIL";

    /// <summary>The password of the application's database login.</summary>
    public const string DatabasePassword = "POSTGRES_PASSWORD";

    /// <summary>The key that signs the tokens of an application with its own accounts.</summary>
    public const string TokenSigningKey = "TOKENS_SIGNINGKEY";

    /// <summary>The outside origins that the policy of the web container allows. Only the web container reads it.</summary>
    public const string WebConnectOrigins = "WEB_CONNECT_ORIGINS";

    /// <summary>The names that are settings and never secrets: they are not secret (they are in the files of the web project or in the web container), and a secret of this name would reach places that a secret must not.</summary>
    public static readonly IReadOnlyList<string> SettingsOnly = [Authority, Audience, WebClientId, WebScope, AdministratorEmail, WebConnectOrigins];

    /// <summary>The names that people cannot set (C4), exactly.</summary>
    public static readonly IReadOnlyList<string> ReservedNames =
    [
        DatabasePassword, TokenSigningKey, "APP_CONNECTION", "APP_VERSION", "SITE_ADDRESS", "HOST_UPSTREAM", "HTTP_PORT", "HTTPS_PORT", "PGGSSENCMODE", "PATH", "HOME",
        "Tokens__SigningKey", "Authentication__Authority", "Authentication__Audience",
    ];

    /// <summary>The prefixes of the names that people cannot set (C4).</summary>
    public static readonly IReadOnlyList<string> ReservedPrefixes =
    [
        "POSTGRES_", "COMPOSE_", "ASPNETCORE_", "DOTNET_", "VITE_", "LD_", "ConnectionStrings__", "Eolent__DataProtection__", "Identity__Bootstrap__TenantAdministrators__",
    ];

    /// <summary>The name of the volume that holds an application's key ring. The file names it itself, so it does not begin with the name of the stack.</summary>
    /// <param name="application">The application's short name.</param>
    public static string KeysVolume(string application) => "eolent-" + application + "-keys";

    /// <summary>2 to 40 lower-case letters, digits and hyphens, starting with a letter and not ending with a hyphen; not <c>xn--</c>.</summary>
    public static bool IsApplication(string? text)
        => text is { Length: >= 2 and <= MaxApplicationLength }
            && char.IsAsciiLetterLower(text[0])
            && text[^1] != '-'
            && text.All(static c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')
            && !text.StartsWith("xn--", StringComparison.Ordinal);

    /// <summary>A letter or underscore, then letters, digits and underscores.</summary>
    public static bool IsValueName(string? text)
        => text is { Length: >= 1 and <= MaxValueNameLength }
            && !char.IsAsciiDigit(text[0])
            && text.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>Whether the system writes the name itself, so that an instruction cannot.</summary>
    public static bool IsReserved(string name)
        => ReservedNames.Contains(name, StringComparer.OrdinalIgnoreCase) || ReservedPrefixes.Any(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary><c>sha256:</c> and 64 hexadecimal digits in lower case: the only form in which an image is named.</summary>
    public static bool IsDigest(string? text) => text is not null && DigestPattern().IsMatch(text);

    /// <summary>The login and the database of an application: <c>app_</c> and its short name, the hyphens being underscores.</summary>
    public static string DatabaseOf(string application)
    {
        ArgumentException.ThrowIfNullOrEmpty(application);
        return "app_" + application.Replace('-', '_');
    }

    [GeneratedRegex(@"^sha256:[0-9a-f]{64}\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DigestPattern();
}
