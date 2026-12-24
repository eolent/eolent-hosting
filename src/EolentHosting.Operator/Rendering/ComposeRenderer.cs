using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using EolentHosting.Applications.Contracts;

namespace EolentHosting.Operator.Rendering;

/// <summary>What the renderer makes: the file, and next to it the variables that the file names (PRD, F5).</summary>
/// <param name="ComposeFile">The Compose file. It holds no value of a setting or secret.</param>
/// <param name="Environment">The variables of the stack by name. Some of them are secrets: never log, store or send them on.</param>
public sealed record RenderedDeployment(string ComposeFile, IReadOnlyDictionary<string, string> Environment)
{
    /// <summary>Names the variables and not their values.</summary>
    public override string ToString() => $"RenderedDeployment {{ Variables = [{string.Join(", ", Environment.Keys)}] }}";
}

/// <summary>
/// Turns the instructions of a deployment into the Compose file of the application (PRD, F1 to F7). It is the boundary to the server: it keeps to its own rules whatever the instructions say, and it refuses
/// what it does not know. It does not connect to anything and does not write a file; the operator does.
/// </summary>
public static class ComposeRenderer
{
    /// <summary>The user of the base image of .NET (<c>APP_UID</c>), and of the web container, which is made to run as the same one. Never root.</summary>
    public const string RunAs = "1654:1654";

    private const int MinMemory = 128;
    private const int MaxMemory = 8192;
    private const int HostPort = 8080;
    private const string KeyRing = "/keys";

    /// <summary>The folders in memory of the web container: the proxy writes its state there, and nowhere else.</summary>
    private const string WebTmpfs = "size=16m,mode=1777,nosuid,nodev";

    /// <summary>Renders the file and the environment of a release.</summary>
    /// <param name="instructions">What the Console asked for.</param>
    /// <param name="server">What the operator knows about the server.</param>
    /// <exception cref="RenderRefusedException">The instructions are not within the set that the renderer writes.</exception>
    public static RenderedDeployment Render(DeployInstructions instructions, ServerProfile server)
    {
        ArgumentNullException.ThrowIfNull(instructions);
        ArgumentNullException.ThrowIfNull(server);
        var application = instructions.Application;
        Check(Names.IsApplication(application), "/application");
        Check(instructions.Release > 0, "/release");
        Check(instructions.PreviousRelease is null or > 0, "/previousRelease");
        Check(Names.IsDigest(instructions.HostImageDigest), "/hostImageDigest");
        Check(instructions.WebImageDigest is null || Names.IsDigest(instructions.WebImageDigest), "/webImageDigest");
        Check(instructions.TenancyMode is "Single" or "Multi", "/tenancyMode");
        Check(instructions.SignInMode is "Oidc" or "Hosted" or "Own", "/signInMode");
        Check(instructions.MemoryMegabytes is >= MinMemory and <= MaxMemory, "/memoryMegabytes");
        Check(instructions.Settings is not null, "/settings");
        Check(instructions.Secrets is not null, "/secrets");
        Check(instructions.Egress is "open" or "closed", "/egress");
        var closed = instructions.Egress == "closed";

        // A closed application is never started on a server that cannot close it: it would run with a route out.
        Check(!closed || (server.ClosedNetwork is not null && server.EgressProxy is not null), "/egress");

        var values = Values(instructions);
        var host = HostEnvironment(application, server, instructions, values);
        // Settings that only the web container reads have nowhere to go without one, and are ignored (PRD, F6).
        var web = instructions.WebImageDigest is null ? new SortedDictionary<string, string>(StringComparer.Ordinal) : WebEnvironment(values, application);
        var environment = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var variable in host.Concat(web))
        {
            Check(environment.TryAdd(variable.Key, variable.Value), "/settings/" + variable.Key);
        }

        if (closed)
        {
            // The one way out is the proxy; a program that ignores these has nowhere to go (the network has no route). Compose names the variables, the stack's environment gives the values (F5).
            foreach (var variable in ProxyVariables(application, server))
            {
                Check(host.TryAdd(variable.Key, variable.Value) && (instructions.WebImageDigest is null || web.TryAdd(variable.Key, variable.Value)), "/settings/" + variable.Key);
                _ = environment.TryAdd(variable.Key, variable.Value);
            }
        }

        var memory = instructions.MemoryMegabytes;
        var temporary = Math.Min(256, memory / 2).ToString(CultureInfo.InvariantCulture);
        var hostTmpfs = new[] { "/tmp:size=" + temporary + "m,mode=1777,nosuid,nodev" };
        var services = new List<ServiceModel>
        {
            new(
                "host", Image(server, application, "host", instructions.HostImageDigest), [], null, "unless-stopped", RunAs,
                memory.ToString(CultureInfo.InvariantCulture) + "m", "1", 256, hostTmpfs, [.. host.Keys], true, null),
            new(
                "migrate", Image(server, application, "host", instructions.HostImageDigest), ["--migrate"], "migrate", "no", RunAs,
                memory.ToString(CultureInfo.InvariantCulture) + "m", "1", 256, hostTmpfs, [.. MigrationVariables(host)], true, null),
        };
        if (instructions.WebImageDigest is { } webDigest)
        {
            services.Insert(
                1,
                new ServiceModel(
                    "web", Image(server, application, "web", webDigest), [], null, "unless-stopped", RunAs, "128m", "0.5", 256,
                    ["/tmp:" + WebTmpfs, "/data:" + WebTmpfs, "/config:" + WebTmpfs], [.. web.Keys], false,
                    "wget -q -O /dev/null http://127.0.0.1:2019/config/ || exit 1"));
        }

        var network = closed ? server.ClosedNetwork! : server.SharedNetwork ?? "eolent-" + application;
        var model = new ComposeModel("eolent-" + application, application, network, closed || server.SharedNetwork is not null, Names.KeysVolume(application), services);
        return new RenderedDeployment(ComposeWriter.Write(model), environment);
    }

    // The variables of a closed application, not secret. What it may call without the proxy: itself and the shared PostgreSQL.
    private static SortedDictionary<string, string> ProxyVariables(string application, ServerProfile server)
    {
        var proxy = "http://" + server.EgressProxy;
        var skip = $"localhost,127.0.0.1,{server.DatabaseHost},{application}-host,{application}-web";
        return new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["HTTPS_PROXY"] = proxy,
            ["HTTP_PROXY"] = proxy,
            ["NO_PROXY"] = skip,
            ["https_proxy"] = proxy,
            ["http_proxy"] = proxy,
            ["no_proxy"] = skip,
        };
    }

    private static string Image(ServerProfile server, string application, string part, string digest) => $"{server.ImageRepositoryPrefix}/{application}-{part}@{digest}";

    private static void Check(bool condition, string field)
    {
        if (!condition)
        {
            throw new RenderRefusedException(field);
        }
    }

    /// <summary>The settings and secrets, each checked, with the names that people may set; the two generated secrets are allowed in the secrets only.</summary>
    private static Dictionary<string, string> Values(DeployInstructions instructions)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (list, secret) in new[] { (instructions.Settings, false), (instructions.Secrets, true) })
        {
            foreach (var (name, value) in list)
            {
                var field = (secret ? "/secrets/" : "/settings/") + (Names.IsValueName(name) ? name : "(name)");
                var generated = secret && name is Names.DatabasePassword or Names.TokenSigningKey;
                Check(Names.IsValueName(name) && (generated || !Names.IsReserved(name)), field);
                Check(!(secret && Names.SettingsOnly.Contains(name, StringComparer.OrdinalIgnoreCase)), field);
                Check(value is { Length: <= Names.MaxValueLength } && !value.Any(char.IsControl), field);
                Check(values.TryAdd(name, value), field);
            }
        }

        return values;
    }

    private static SortedDictionary<string, string> HostEnvironment(string application, ServerProfile server, DeployInstructions instructions, Dictionary<string, string> values)
    {
        foreach (var required in Required(instructions))
        {
            Check(values.ContainsKey(required), (required is Names.DatabasePassword or Names.TokenSigningKey ? "/secrets/" : "/settings/") + required);
        }

        var login = Names.DatabaseOf(application);
        var host = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["APP_CONNECTION"] = Connection(server, login, values[Names.DatabasePassword]),
            ["Eolent__DataProtection__ApplicationName"] = application,
            ["Eolent__DataProtection__KeysPath"] = KeyRing,
        };
        Map(values, host, Names.Authority, "Authentication__Authority");
        Map(values, host, Names.Audience, "Authentication__Audience");
        Map(values, host, Names.AdministratorEmail, "Identity__Bootstrap__TenantAdministrators__0");

        // Only an application with its own accounts signs tokens; a key left over from before a change of the mode is not given to one that has none.
        if (instructions.SignInMode == "Own")
        {
            Map(values, host, Names.TokenSigningKey, "Tokens__SigningKey");
        }

        string[] notForTheHost = [Names.Authority, Names.Audience, Names.AdministratorEmail, Names.TokenSigningKey, Names.DatabasePassword, Names.WebClientId, Names.WebScope, Names.WebConnectOrigins];
        foreach (var (name, value) in values.Where(v => !notForTheHost.Contains(v.Key, StringComparer.OrdinalIgnoreCase)))
        {
            Check(host.TryAdd(name, value), "/settings/" + name);
        }

        return host;
    }

    // The sign-in values are built into the files of the web project (C6) and do not exist at run time; the web container only needs to know where the identity provider is.
    private static SortedDictionary<string, string> WebEnvironment(Dictionary<string, string> values, string application)
    {
        var web = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["SITE_ADDRESS"] = ":" + HostPort.ToString(CultureInfo.InvariantCulture), ["HOST_UPSTREAM"] = application + "-host:" + HostPort.ToString(CultureInfo.InvariantCulture) };
        Map(values, web, Names.Authority, "AUTHENTICATION_AUTHORITY");
        Map(values, web, Names.WebConnectOrigins, "WEB_CONNECT_ORIGINS");
        return web;
    }

    private static IEnumerable<string> MigrationVariables(SortedDictionary<string, string> host) => host.Keys.Where(static n => n == "APP_CONNECTION" || n.StartsWith("Eolent__DataProtection__", StringComparison.Ordinal));

    private static void Map(Dictionary<string, string> values, SortedDictionary<string, string> target, string from, string to)
    {
        if (values.TryGetValue(from, out var value))
        {
            target[to] = value;
        }
    }

    // What C2 requires, and what the system generates for the mode (C3): the application cannot start without it.
    private static IEnumerable<string> Required(DeployInstructions instructions)
    {
        yield return Names.DatabasePassword;
        if (instructions.SignInMode == "Own")
        {
            yield return Names.TokenSigningKey;
            yield break;
        }

        yield return Names.Authority;
        yield return Names.Audience;
        yield return Names.WebClientId;
        yield return Names.WebScope;
        if (instructions.TenancyMode == "Single")
        {
            yield return Names.AdministratorEmail;
        }
    }

    // Npgsql's connection string: a value that holds a separator, a quote or a blank is put in double quotes, a quote in it being doubled.
    private static string Connection(ServerProfile server, string login, string password)
        => $"Host={server.DatabaseHost};Port={server.DatabasePort.ToString(CultureInfo.InvariantCulture)};Username={login};Password={Quoted(password)};Database={login}";

    private static string Quoted(string value) => value.Any(static c => c is ';' or '"' or '\'' or '=' || char.IsWhiteSpace(c)) || value.Length == 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
}
