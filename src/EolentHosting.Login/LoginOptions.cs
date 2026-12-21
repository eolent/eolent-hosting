using System;

namespace EolentHosting.Login;

/// <summary>The settings of the login page (configuration section <c>Login</c>; environment variables <c>Login__...</c>). The service key and the signing key of the targets are secrets: give them as <c>...File</c> paths, never in a file of the repository.</summary>
public sealed class LoginOptions
{
    /// <summary>The address of the identity provider's API as this page reaches it (inside the server's network), for example <c>http://zitadel:8080</c>.</summary>
    public string ZitadelUrl { get; set; } = string.Empty;

    /// <summary>The host name the identity provider knows itself by (its external domain, with the port when it is not the default), sent as <c>x-zitadel-instance-host</c> when the page reaches it by another name. Empty: not sent.</summary>
    public string ZitadelInstanceHost { get; set; } = string.Empty;

    /// <summary>The service key of this page (a machine user with the instance role <c>IAM_LOGIN_CLIENT</c>); held by this page only.</summary>
    public string ServiceKey { get; set; } = string.Empty;

    /// <summary>A file that holds the service key (Docker secret); used when <see cref="ServiceKey"/> is empty.</summary>
    public string ServiceKeyFile { get; set; } = string.Empty;

    /// <summary>The public address of this page (no path), used in the e-mailed link and to check where a form comes from.</summary>
    public string PublicUrl { get; set; } = string.Empty;

    /// <summary>True when the cookie is only sent over https (everything but local development).</summary>
    public bool CookieSecure { get; set; } = true;

    /// <summary>True when the page sits behind one reverse proxy that sets <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> (the client's network for the limits).</summary>
    public bool BehindProxy { get; set; }

    /// <summary>The port that serves <c>/metrics</c> (and only it is served there); 0 serves it on every port. Set it, and listen on it on the internal network only (<c>ASPNETCORE_URLS</c> lists both ports).</summary>
    public int MetricsPort { get; set; }

    /// <summary>True when a new address may create a person (open sign-up). Off until sign-up opens; then an unknown address gets the same answer as a known one but no mail.</summary>
    public bool SignUpOpen { get; set; }

    /// <summary>The list of IP address ranges with their countries (DB-IP "IP to Country Lite", a CSV file, <c>.csv</c> or <c>.csv.gz</c>), read at start and again when the file changes. Empty: no address has a country (the IP signal is off).</summary>
    public string IpCountryFile { get; set; } = string.Empty;

    /// <summary>The JSON file with the blocked countries and regions (see <c>deploy/login/blocked-countries.json</c>). It is re-read when it changes, so the list changes without a release. <b>Sign-up stays closed while there is no readable list.</b></summary>
    public string BlockedCountriesFile { get; set; } = string.Empty;

    /// <summary>The address people are told to write to when a refusal is a mistake (shown in the refusal text). Empty: the sentence is left out.</summary>
    public string ContactAddress { get; set; } = string.Empty;

    /// <summary>The text file with the terms of service. <b>Empty or missing means there are no terms in force:</b> sign-up stays closed and nobody is asked to accept anything. The text goes live only when the file has content, which is the operator's decision.</summary>
    public string TermsFile { get; set; } = string.Empty;

    /// <summary>True (the default) when a new person's name is screened against the sanctions lists and sign-up stays closed without them. False switches the name screening off: sign-up then needs no lists, and the country checks and the two statements are all that is applied. A temporary state for an operator who cannot get the lists yet.</summary>
    public bool ScreeningEnabled { get; set; } = true;

    /// <summary>The directory with the sanctions lists (<c>eu.xml</c>, <c>uk.xml</c>, <c>sdn.csv</c>, <c>alt.csv</c>, <c>add.csv</c>; see <c>docs/screening.md</c>). <b>Sign-up stays closed while the lists are not all loaded and fresh.</b></summary>
    public string ScreeningDirectory { get; set; } = string.Empty;

    /// <summary>How old, in hours, the oldest list file may be before the lists count as stale and sign-up closes. Default 72.</summary>
    public int ScreeningMaxAgeHours { get; set; } = 72;

    /// <summary>The text file with the privacy notice shown at sign-up. Empty or missing: no notice, and <b>sign-up stays closed</b>.</summary>
    public string PrivacyFile { get; set; } = string.Empty;

    /// <summary>A name for the terms version (for example <c>build-stage</c>); the version stored with each acceptance is this name and a fingerprint of the text. Empty: the fingerprint alone.</summary>
    public string TermsVersion { get; set; } = string.Empty;

    /// <summary>The issuer of the identity provider as people know it (its public address), stored with each acceptance together with the user id (the subject).</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>How long a started sign-in waits for its code.</summary>
    public TimeSpan AttemptLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long after the code was confirmed the page may still finish the sign-in or approve a device.</summary>
    public TimeSpan VerifiedLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The longest age of a confirmed code when the session is read back to finish a sign-in.</summary>
    public TimeSpan CodeFreshness { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Wrong codes tolerated in one attempt.</summary>
    public int MaxWrongCodes { get; set; } = 5;

    /// <summary>Sign-in starts per address in <see cref="AddressWindow"/> (counted whether the address is known or not).</summary>
    public int StartsPerAddress { get; set; } = 5;

    /// <summary>The window of <see cref="StartsPerAddress"/>.</summary>
    public TimeSpan AddressWindow { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Sign-in starts per network in <see cref="NetworkWindow"/>.</summary>
    public int StartsPerNetwork { get; set; } = 20;

    /// <summary>Code entries per network in <see cref="NetworkWindow"/>.</summary>
    public int VerifiesPerNetwork { get; set; } = 60;

    /// <summary>The window of the per-network limits.</summary>
    public TimeSpan NetworkWindow { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How the sign-in mail is sent (given to the mail module as its settings at startup).</summary>
    public LoginMailOptions Mail { get; set; } = new();

    /// <summary>True when the Console is a multi-tenant host and a person who signs in gets a tenant of their own (made before the sign-in is finished). Off for a single-tenant Console.</summary>
    public bool TenantsEnabled { get; set; }

    /// <summary>The Console's address as this page reaches it (inside the server's network), for example <c>http://host:8080</c>.</summary>
    public string TenantsConsoleUrl { get; set; } = string.Empty;

    /// <summary>The files that hold the client id and the client secret of the machine user that creates tenants (a host role with the tenant permissions only).</summary>
    public string TenantsClientIdFile { get; set; } = string.Empty;

    /// <summary>See <see cref="TenantsClientIdFile"/>.</summary>
    public string TenantsClientSecretFile { get; set; } = string.Empty;

    /// <summary>The scope of that machine user's token request (it names the Console's audience).</summary>
    public string TenantsScope { get; set; } = string.Empty;

    /// <summary>A file with the addresses of the company's own people (one a line): they belong to the Console's own tenant and get no tenant of their own.</summary>
    public string TenantsCompanyFile { get; set; } = string.Empty;
}

/// <summary>The mail relay and the sender of the sign-in mail. The relay holds the credentials of the mail provider; the page has at most a login for the relay itself.</summary>
public sealed class LoginMailOptions
{
    /// <summary>The relay's host (inside the server's network). Empty: mail is off and every queued message fails as not configured.</summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>The relay's port.</summary>
    public int Port { get; set; } = 587;

    /// <summary><c>starttls</c>, or <c>none</c> on the private network of the relay only.</summary>
    public string Security { get; set; } = "starttls";

    /// <summary>The login at the relay, when it asks for one.</summary>
    public string User { get; set; } = string.Empty;

    /// <summary>The password at the relay (use <see cref="PasswordFile"/>).</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>A file that holds the password at the relay (Docker secret).</summary>
    public string PasswordFile { get; set; } = string.Empty;

    /// <summary>The <c>From</c> address, in the sending domain of the mail provider.</summary>
    public string SenderAddress { get; set; } = string.Empty;

    /// <summary>The display name of <c>From</c>.</summary>
    public string SenderName { get; set; } = "Eolent";

}
