using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Operator.Databases;
using EolentHosting.Operator.Engine;
using EolentHosting.Operator.Engine.Komodo;
using EolentHosting.Operator.Link;
using EolentHosting.Operator.Proxy;
using EolentHosting.Operator.Rendering;
using EolentHosting.Operator.Work;

namespace EolentHosting.Operator;

/// <summary>The operator, started on the server (PRD, T13). Its settings are environment variables; its credential is read from the variable that <c>OPERATOR_CREDENTIAL_VARIABLE</c> names.</summary>
public static class Program
{
    /// <summary>Runs until it is stopped.</summary>
    public static async Task<int> Main()
    {
        if (Environment.GetEnvironmentVariable("OPERATOR_CONSOLE_URL") is not { Length: > 0 } address || !Uri.TryCreate(address, UriKind.Absolute, out var url))
        {
            await Console.Error.WriteLineAsync("Set OPERATOR_CONSOLE_URL to the address of the Console.").ConfigureAwait(false);
            return 2;
        }

        var variable = Environment.GetEnvironmentVariable("OPERATOR_CREDENTIAL_VARIABLE") is { Length: > 0 } named ? named : "OPERATOR_CREDENTIAL";
        if (Environment.GetEnvironmentVariable(variable) is not { Length: >= 32 } credential)
        {
            await Console.Error.WriteLineAsync($"Set {variable} to the credential of the operator (at least 32 characters).").ConfigureAwait(false);
            return 2;
        }

        var settings = new OperatorSettings
        {
            ConsoleUrl = url,
            Server = Environment.GetEnvironmentVariable("OPERATOR_SERVER") is { Length: > 0 } server ? server : "main",
            WorkFolder = Environment.GetEnvironmentVariable("OPERATOR_WORK") is { Length: > 0 } work ? work : "work",
            CredentialVariable = variable,
        };
        var profile = new ServerProfile(
            Environment.GetEnvironmentVariable("OPERATOR_IMAGE_PREFIX") is { Length: > 0 } prefix ? prefix : "eolent-app",
            Environment.GetEnvironmentVariable("OPERATOR_DATABASE_HOST") is { Length: > 0 } host ? host : "postgres",
            int.TryParse(Environment.GetEnvironmentVariable("OPERATOR_DATABASE_PORT"), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : 5432,
            Environment.GetEnvironmentVariable("OPERATOR_SHARED_NETWORK") is { Length: > 0 } shared ? shared : null,
            Environment.GetEnvironmentVariable("OPERATOR_CLOSED_NETWORK") is { Length: > 0 } closedNetwork ? closedNetwork : null,
            Environment.GetEnvironmentVariable("OPERATOR_EGRESS_PROXY") is { Length: > 0 } egressProxy ? egressProxy : null);
        using var http = new HttpClient { BaseAddress = settings.ConsoleUrl, Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.Add(ConsoleClient.CredentialHeader, credential);
        var client = new ConsoleClient(http);

        // Read on every start, with or without an engine, so that a malformed OPERATOR_BUILD_PROXY always stops the operator here.
        var buildProxyArguments = BuildProxySettings();
        // The administrator connection of the shared PostgreSQL comes from the variable that OPERATOR_DATABASE_ADMIN_VARIABLE names; without it the databases are neither measured nor switched, and the engine refuses every deployment (Operator.Engine.NotConfigured) instead of running one whose migration it could not see.
        var adminVariable = Environment.GetEnvironmentVariable("OPERATOR_DATABASE_ADMIN_VARIABLE");
        IDatabases databases = adminVariable is { Length: > 0 } && Environment.GetEnvironmentVariable(adminVariable) is { Length: > 0 } admin ? new PostgreSqlDatabases(admin) : new NoDatabases();
        // The engine: its address, and the variables that hold the key and the secret of its API. Without an address, a key or a secret every change fails with Operator.Engine.NotConfigured.
        using var engineHttp = new HttpClient();
        using var readyHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        IEngine engine = new NoEngine();
        if (Environment.GetEnvironmentVariable("OPERATOR_KOMODO_URL") is { Length: > 0 } engineUrl
            && Environment.GetEnvironmentVariable(Environment.GetEnvironmentVariable("OPERATOR_KOMODO_KEY_VARIABLE") ?? "OPERATOR_KOMODO_KEY") is { Length: > 0 } engineKey
            && Environment.GetEnvironmentVariable(Environment.GetEnvironmentVariable("OPERATOR_KOMODO_SECRET_VARIABLE") ?? "OPERATOR_KOMODO_SECRET") is { Length: > 0 } engineSecret)
        {
            engineHttp.BaseAddress = new Uri(engineUrl.TrimEnd('/') + "/");
            engineHttp.DefaultRequestHeaders.Add(KomodoClient.KeyHeader, engineKey);
            engineHttp.DefaultRequestHeaders.Add(KomodoClient.SecretHeader, engineSecret);

            // Where the host answers /health/ready from the operator's place, with {application} in it (D5); without it a deployment cannot be confirmed and fails with Operator.Engine.NotConfigured.
            IReadiness? readiness = Environment.GetEnvironmentVariable("OPERATOR_READINESS_URL") is { Length: > 0 } readyUrl ? new HttpReadiness(readyHttp, readyUrl) : null;
            engine = new KomodoEngine(new KomodoClient(engineHttp, TimeProvider.System), profile, new KomodoSettings
            {
                Server = Environment.GetEnvironmentVariable("OPERATOR_KOMODO_SERVER") ?? "local",
                Builder = Environment.GetEnvironmentVariable("OPERATOR_KOMODO_BUILDER") ?? "uploads",
                BuildArguments = [.. (Environment.GetEnvironmentVariable("OPERATOR_BUILD_ARGUMENTS") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries), .. buildProxyArguments],
            }, databases is PostgreSqlDatabases ? databases : null, readiness);
        }

        // The addresses (B9): the proxy's admin socket, this server's own addresses for the look at a domain, and where the Console is served. Without the socket and the addresses, routing and domain checks fail with Operator.Proxy.NotConfigured.
        AddressSettings? addresses = null;
        CaddyAdmin? proxyAdmin = null;
        if (Environment.GetEnvironmentVariable("OPERATOR_PROXY_SOCKET") is { Length: > 0 } socket
            && Environment.GetEnvironmentVariable("OPERATOR_SERVER_ADDRESSES") is { Length: > 0 } listed)
        {
            var own = new List<IPAddress>();
            foreach (var text in listed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!IPAddress.TryParse(text, out var parsed))
                {
                    throw new InvalidOperationException("OPERATOR_SERVER_ADDRESSES holds a value that is not an IP address; it is a comma separated list of this server's addresses.");
                }

                own.Add(parsed);
            }

            if (own.Count == 0)
            {
                throw new InvalidOperationException("OPERATOR_SERVER_ADDRESSES holds no address.");
            }

            proxyAdmin = new CaddyAdmin(socket);
            var consoleRoute = Environment.GetEnvironmentVariable("OPERATOR_CONSOLE_HOST") is { Length: > 0 } consoleHost && Environment.GetEnvironmentVariable("OPERATOR_CONSOLE_UPSTREAM") is { Length: > 0 } consoleUpstream
                ? new ConsoleRoute(consoleHost, consoleUpstream)
                : null;
            addresses = new AddressSettings(proxyAdmin, new DnsDomainChecker(own), consoleRoute, socket, Environment.GetEnvironmentVariable("OPERATOR_ACME_EMAIL") is { Length: > 0 } email ? email : null, WildcardFromEnvironment());
        }

        // The egress block: where the egress proxy reads its list of hosts. Without it an egress task fails with Operator.Egress.NotConfigured, and a closed application is refused by the renderer (OPERATOR_CLOSED_NETWORK, OPERATOR_EGRESS_PROXY).
        EgressSettings? egress = Environment.GetEnvironmentVariable("OPERATOR_EGRESS_FILTER") is { Length: > 0 } filter ? new EgressSettings(new FileEgressProxy(filter)) : null;
        using var disposeProxyAdmin = proxyAdmin;
        var loop = new OperatorLoop(client, new TaskRunner(client, engine, profile, settings.WorkFolder, addresses: addresses, egress: egress, strictSources: Environment.GetEnvironmentVariable("OPERATOR_BUILD_SOURCES") != "open"), engine, new ServerMemory(), settings, TimeProvider.System, static line => Console.Error.WriteLine(line), databases);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, _ => stop.Cancel());
        await loop.RunAsync(stop.Token).ConfigureAwait(false);
        return 0;
    }

    // The wildcard certificate of the applications' addresses: all three of the root and the challenge name, or none (one certificate per address). The writer checks the values again; a half-set pair is a mistake worth stopping for, because the addresses would be served by the wrong kind of certificate.
    private static WildcardSettings? WildcardFromEnvironment()
    {
        var root = Environment.GetEnvironmentVariable("OPERATOR_PROXY_WILDCARD_ROOT");
        var challenge = Environment.GetEnvironmentVariable("OPERATOR_PROXY_CHALLENGE_DOMAIN");
        if (string.IsNullOrEmpty(root) && string.IsNullOrEmpty(challenge))
        {
            return null;
        }

        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(challenge))
        {
            throw new InvalidOperationException("OPERATOR_PROXY_WILDCARD_ROOT and OPERATOR_PROXY_CHALLENGE_DOMAIN go together: set both or neither.");
        }

        var settings = new WildcardSettings(root, challenge, Environment.GetEnvironmentVariable("OPERATOR_PROXY_ACME_CA") is { Length: > 0 } authority ? authority : null);
        try
        {
            CaddyfileWriter.CheckWildcard(settings);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException("The wildcard settings (OPERATOR_PROXY_WILDCARD_ROOT, OPERATOR_PROXY_CHALLENGE_DOMAIN, OPERATOR_PROXY_ACME_CA) are not accepted: " + exception.Message, exception);
        }

        return settings;
    }

    // The build listener of the egress proxy (E5): builds go through it, on a list of hosts of their own. Without it a build gets only OPERATOR_BUILD_ARGUMENTS (a server whose builder has no closed network).
    private static IReadOnlyList<string> BuildProxySettings()
    {
        if (Environment.GetEnvironmentVariable("OPERATOR_BUILD_PROXY") is not { Length: > 0 } proxy)
        {
            return [];
        }

        try
        {
            return BuildProxyArguments.For(proxy);
        }
        catch (ArgumentException)
        {
            throw new InvalidOperationException("OPERATOR_BUILD_PROXY is not host:port (a lower-case name or an IPv4 address, and a port from 1 to 65535).");
        }
    }
}
