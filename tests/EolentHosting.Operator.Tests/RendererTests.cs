using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using EolentHosting.Applications.Contracts;
using EolentHosting.Applications.Domain;
using EolentHosting.Operator.Rendering;

namespace EolentHosting.Operator.Tests;

/// <summary>The renderer is the boundary to the server (PRD, F1 to F7): golden files for what it writes, and one test for each thing it must refuse. Named after the requirement each checks.</summary>
public sealed class RendererTests
{
    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string OtherDigest = "sha256:fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";
    private static readonly ServerProfile Server = new();

    private static Dictionary<string, string> OidcSettings() => new()
    {
        ["AUTHENTICATION_AUTHORITY"] = "https://login.example.test",
        ["AUTHENTICATION_AUDIENCE"] = "audience-of-the-api",
        ["WEB_CLIENT_ID"] = "client-1",
        ["WEB_SCOPE"] = "openid profile email",
        ["ADMINISTRATOR_EMAIL"] = "admin@example.test",
        ["Smtp__Host"] = "smtp.example.test",
    };

    private static Dictionary<string, string> Secrets() => new() { ["POSTGRES_PASSWORD"] = "pw-of-the-database", ["Smtp__Password"] = "smtp-secret-value" };

    private static DeployInstructions Oidc(
        string application = "tickets",
        string? web = Digest,
        int memory = 512,
        Dictionary<string, string>? settings = null,
        Dictionary<string, string>? secrets = null)
        => new(application, 3, 2, Digest, web, "Single", "Oidc", memory, settings ?? OidcSettings(), secrets ?? Secrets());

    private static DeployInstructions Own() => new(
        "crm-2", 1, null, OtherDigest, null, "Multi", "Own", 1024, new Dictionary<string, string> { ["Feature__Beta"] = "on" }, new Dictionary<string, string> { ["POSTGRES_PASSWORD"] = "p;w=\"x\" y", ["TOKENS_SIGNINGKEY"] = "signing-key-value" });

    private static void Refused(string field, DeployInstructions instructions)
        => Assert.Equal(field, Assert.Throws<RenderRefusedException>(() => ComposeRenderer.Render(instructions, Server)).Field);

    // -- Golden files: what is written is exactly what was reviewed. Run with EOLENT_UPDATE_GOLDEN=1 to write them again, then read the difference.

    [Theory]
    [InlineData("oidc-single-with-web", "Oidc")]
    [InlineData("own-multi-without-web", "Own")]
    public void F1_F6_the_file_and_the_environment_are_as_reviewed(string name, string which)
    {
        var rendered = ComposeRenderer.Render(which == "Oidc" ? Oidc() : Own(), Server);
        Golden(name + ".compose.yaml", rendered.ComposeFile);
        Golden(name + ".env", string.Concat(rendered.Environment.Select(static v => $"{v.Key}={v.Value}\n")));
    }

    [Fact]
    public void S12_an_application_with_a_sign_in_client_made_by_the_console_is_rendered_like_one_with_an_identity_provider()
    {
        var hosted = ComposeRenderer.Render(Oidc() with { SignInMode = "Hosted" }, Server);
        var oidc = ComposeRenderer.Render(Oidc(), Server);
        Assert.Equal(oidc.ComposeFile, hosted.ComposeFile);
        Assert.Equal(oidc.Environment, hosted.Environment);
        Refused("/signInMode", Oidc() with { SignInMode = "Other" });
    }

    [Fact]
    public void Egress_the_file_and_the_environment_of_a_closed_application_are_as_reviewed()
    {
        var closed = Oidc() with { Egress = "closed" };
        var rendered = ComposeRenderer.Render(closed, new ServerProfile(sharedNetwork: "eolent-apps", closedNetwork: "eolent-apps-closed", egressProxy: "egress-proxy:3128"));
        Golden("oidc-single-with-web-closed.compose.yaml", rendered.ComposeFile);
        Golden("oidc-single-with-web-closed.env", string.Concat(rendered.Environment.Select(static v => $"{v.Key}={v.Value}\n")));
    }

    [Fact]
    public void F7_a_shared_network_of_the_trial_is_named_as_an_external_one_and_without_it_each_application_has_its_own()
    {
        var shared = ComposeRenderer.Render(Oidc(), new ServerProfile(sharedNetwork: "eolent-apps")).ComposeFile;
        Assert.Contains("name: \"eolent-apps\"\n    external: true", shared, StringComparison.Ordinal);
        var own = ComposeRenderer.Render(Oidc(), Server).ComposeFile;
        Assert.DoesNotContain("external", own, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => new ServerProfile(sharedNetwork: "bad name; x"));
    }

    [Fact]
    public void F1_the_same_instructions_give_the_same_file_in_any_order()
    {
        var first = ComposeRenderer.Render(Oidc(), Server);
        var reversed = ComposeRenderer.Render(Oidc(settings: OidcSettings().Reverse().ToDictionary(), secrets: Secrets().Reverse().ToDictionary()), Server);
        Assert.Equal(first.ComposeFile, reversed.ComposeFile);
        Assert.Equal(first.Environment, reversed.Environment);
        Assert.DoesNotContain('\r', first.ComposeFile);
    }

    // -- F2: a closed set. What has no field cannot be asked for, and a field that is not known is refused.

    private static readonly string[] ServiceNames = ["host:", "web:", "migrate:", "app:", "keys:"];

    private static readonly string[] AllowedKeys =
    [
        "image", "command", "profiles", "restart", "init", "user", "read_only", "cap_drop", "security_opt", "pids_limit", "cpus", "mem_limit", "memswap_limit", "tmpfs", "logging",
        "stop_grace_period", "networks", "healthcheck", "environment", "volumes",
    ];

    [Fact]
    public void F2_only_the_closed_set_of_keys_is_ever_written()
    {
        foreach (var rendered in new[] { ComposeRenderer.Render(Oidc(), Server), ComposeRenderer.Render(Own(), Server) })
        {
            var lines = rendered.ComposeFile.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(["name:", "services:", "networks:", "volumes:"], lines.Where(static l => !l.StartsWith(' ')).Select(static l => l.Split(' ')[0]));
            var services = lines.Where(static l => l.StartsWith("  ", StringComparison.Ordinal) && !l.StartsWith("   ", StringComparison.Ordinal)).Select(static l => l.Trim()).ToList();
            Assert.All(services.Where(static l => l.EndsWith(':')), static s => Assert.Contains(s, ServiceNames));
            var keys = lines.Where(static l => l.StartsWith("    ", StringComparison.Ordinal) && !l.StartsWith("     ", StringComparison.Ordinal)).Select(static l => l.Trim().Split(':')[0]).Where(static k => k != "name");
            Assert.All(keys, static k => Assert.Contains(k, AllowedKeys));
            foreach (var forbidden in new[] { "privileged", "ports", "devices", "cap_add", "network_mode", "pid:", "ipc:", "extra_hosts", "docker.sock", "build:", "sysctls", "labels", "entrypoint", "security_opt:\n      - \"seccomp" })
            {
                Assert.DoesNotContain(forbidden, rendered.ComposeFile, StringComparison.Ordinal);
            }

            // The key ring's volume is the only one, and it is not the host's file system.
            Assert.All(lines.Where(static l => l.Contains(":/", StringComparison.Ordinal) && l.TrimStart().StartsWith("- \"", StringComparison.Ordinal) && !l.Contains("size=", StringComparison.Ordinal)), static l => Assert.Equal("- \"keys:/keys\"", l.Trim()));
        }
    }

    [Fact]
    public void F2_an_instruction_with_a_field_that_is_not_known_is_refused_by_name()
    {
        string Text(string extra) => $$"""{"application":"tickets","release":3,"hostImageDigest":"{{Digest}}","tenancyMode":"Single","signInMode":"Oidc","memoryMegabytes":512,"settings":{},"secrets":{}{{extra}}}""";
        Assert.Equal("/privileged", Assert.Throws<RenderRefusedException>(() => InstructionReader.Read<DeployInstructions>(JsonDocument.Parse(Text(",\"privileged\":true")).RootElement)).Field);
        Assert.Equal("/ports", Assert.Throws<RenderRefusedException>(() => InstructionReader.Read<DeployInstructions>(JsonDocument.Parse(Text(",\"ports\":[\"22:22\"]")).RootElement)).Field);
        Assert.Equal("/memoryMegabytes", Assert.Throws<RenderRefusedException>(() => InstructionReader.Read<DeployInstructions>(JsonDocument.Parse(Text("").Replace("512", "\"lots\"", StringComparison.Ordinal)).RootElement)).Field);
        Assert.Equal("/", Assert.Throws<RenderRefusedException>(() => InstructionReader.Read<DeployInstructions>(JsonDocument.Parse("null").RootElement)).Field);
        Assert.Equal("tickets", InstructionReader.Read<DeployInstructions>(JsonDocument.Parse(Text("")).RootElement).Application);
    }

    // -- F3: every text that is written is checked against its own pattern first.

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("Tickets")]
    [InlineData("1tickets")]
    [InlineData("tickets-")]
    [InlineData("xn--tickets")]
    [InlineData("tickets\nprivileged: true")]
    [InlineData("tickets\":\"")]
    [InlineData("../etc")]
    [InlineData("a/b")]
    [InlineData("tickets space")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void F3_an_application_name_that_is_not_a_short_name_is_refused(string name) => Refused("/application", Oidc(name));

    [Theory]
    [InlineData("latest")]
    [InlineData("")]
    [InlineData("sha256:abc")]
    [InlineData("sha256:0123456789ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("evil/image@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    [InlineData("sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\nprivileged: true")]
    [InlineData("sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef\n")]
    [InlineData("sha512:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef")]
    public void F3_an_image_that_is_not_a_digest_is_refused(string digest)
    {
        Assert.Equal("/hostImageDigest", Assert.Throws<RenderRefusedException>(() => ComposeRenderer.Render(Oidc() with { HostImageDigest = digest }, Server)).Field);
        Assert.Equal("/webImageDigest", Assert.Throws<RenderRefusedException>(() => ComposeRenderer.Render(Oidc(web: digest), Server)).Field);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(127)]
    [InlineData(8193)]
    [InlineData(-1)]
    public void F3_a_memory_limit_outside_128_MB_to_8_GB_is_refused(int megabytes) => Refused("/memoryMegabytes", Oidc(memory: megabytes));

    [Fact]
    public void F3_the_other_numbers_and_modes_are_checked_too()
    {
        Refused("/release", Oidc() with { Release = 0 });
        Refused("/previousRelease", Oidc() with { PreviousRelease = 0 });
        Refused("/tenancyMode", Oidc() with { TenancyMode = "single" });
        Refused("/signInMode", Oidc() with { SignInMode = "Basic" });
        Refused("/settings", Oidc() with { Settings = null! });
        Refused("/secrets", Oidc() with { Secrets = null! });
    }

    [Theory]
    [InlineData("APP_CONNECTION")]
    [InlineData("app_connection")]
    [InlineData("SITE_ADDRESS")]
    [InlineData("HOST_UPSTREAM")]
    [InlineData("PATH")]
    [InlineData("HOME")]
    [InlineData("POSTGRES_USER")]
    [InlineData("POSTGRES_PASSWORD")]
    [InlineData("TOKENS_SIGNINGKEY")]
    [InlineData("COMPOSE_PROJECT_NAME")]
    [InlineData("ASPNETCORE_URLS")]
    [InlineData("DOTNET_gcServer")]
    [InlineData("LD_PRELOAD")]
    [InlineData("VITE_AUTHORITY")]
    [InlineData("ConnectionStrings__Default")]
    [InlineData("Eolent__DataProtection__KeysPath")]
    [InlineData("Authentication__Authority")]
    [InlineData("Identity__Bootstrap__TenantAdministrators__0")]
    public void F3_a_reserved_name_is_refused_as_a_setting_and_as_a_secret(string name)
    {
        Refused("/settings/" + name, Oidc(settings: new Dictionary<string, string>(OidcSettings()) { [name] = "x" }));

        // The two secrets that the system generates are the only reserved names that may be secrets.
        if (name is not ("POSTGRES_PASSWORD" or "TOKENS_SIGNINGKEY"))
        {
            Refused("/secrets/" + name, Oidc(secrets: new Dictionary<string, string>(Secrets()) { [name] = "x" }));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("1ABC")]
    [InlineData("A-B")]
    [InlineData("A B")]
    [InlineData("A=B")]
    [InlineData("A\nB")]
    [InlineData("A:B")]
    [InlineData("A.B")]
    public void F3_a_name_that_is_not_a_variable_name_is_refused(string name)
    {
        var instructions = Oidc(settings: new Dictionary<string, string>(OidcSettings()) { [name] = "x" });
        Refused("/settings/(name)", instructions);
    }

    [Fact]
    public void F3_two_names_that_differ_only_in_case_are_refused_also_across_settings_and_secrets()
    {
        Refused("/settings/smtp__host", Oidc(settings: new Dictionary<string, string>(OidcSettings()) { ["smtp__host"] = "x" }));
        Refused("/secrets/SMTP__HOST", Oidc(secrets: new Dictionary<string, string>(Secrets()) { ["SMTP__HOST"] = "x" }));
    }

    [Theory]
    [InlineData("a\0b")]
    [InlineData("x\nAPP_CONNECTION=Host=attacker")]
    [InlineData("x\rAPP_CONNECTION=Host=attacker")]
    [InlineData("tab\there")]
    [InlineData("escape\u001b[0m")]
    [InlineData("delete\u007f")]
    public void F3_a_value_with_a_control_character_is_refused_so_that_it_cannot_become_a_second_variable(string value)
    {
        Refused("/settings/Smtp__Host", Oidc(settings: new Dictionary<string, string>(OidcSettings()) { ["Smtp__Host"] = value }));
        Refused("/secrets/Smtp__Password", Oidc(secrets: new Dictionary<string, string>(Secrets()) { ["Smtp__Password"] = value }));
    }

    [Fact]
    public void F3_a_value_beyond_the_longest_is_refused()
    {
        Refused("/secrets/Smtp__Password", Oidc(secrets: new Dictionary<string, string>(Secrets()) { ["Smtp__Password"] = new string('x', Names.MaxValueLength + 1) }));
        Assert.NotNull(ComposeRenderer.Render(Oidc(secrets: new Dictionary<string, string>(Secrets()) { ["Smtp__Password"] = new string('x', Names.MaxValueLength) }), Server));
    }

    [Theory]
    [InlineData("AUTHENTICATION_AUTHORITY")]
    [InlineData("AUTHENTICATION_AUDIENCE")]
    [InlineData("WEB_CLIENT_ID")]
    [InlineData("WEB_SCOPE")]
    [InlineData("ADMINISTRATOR_EMAIL")]
    public void F6_a_deployment_without_a_required_setting_is_refused(string name)
    {
        var settings = OidcSettings();
        settings.Remove(name);
        Refused("/settings/" + name, Oidc(settings: settings));
    }

    [Fact]
    public void F6_the_generated_secrets_are_required_and_the_one_for_the_mode_too()
    {
        Refused("/secrets/POSTGRES_PASSWORD", Oidc(secrets: []));
        Refused("/secrets/TOKENS_SIGNINGKEY", Own() with { Secrets = new Dictionary<string, string> { ["POSTGRES_PASSWORD"] = "x" } });
        Assert.NotNull(ComposeRenderer.Render(Own() with { SignInMode = "Own", Settings = new Dictionary<string, string>() }, Server));
    }

    // -- F4: the limits of A7, on every container.

    [Fact]
    public void A7_F4_every_container_has_the_limits_and_the_host_the_memory_it_was_given()
    {
        foreach (var (instructions, services) in new[] { (Oidc(memory: 768), 3), (Own(), 2) })
        {
            var blocks = Services(ComposeRenderer.Render(instructions, Server).ComposeFile);
            Assert.Equal(services, blocks.Count);
            foreach (var block in blocks.Values)
            {
                Assert.Contains("    user: \"1654:1654\"\n", block, StringComparison.Ordinal);
                Assert.Contains("    read_only: true\n", block, StringComparison.Ordinal);
                Assert.Contains("    cap_drop:\n      - \"ALL\"\n", block, StringComparison.Ordinal);
                Assert.Contains("    security_opt:\n      - \"no-new-privileges:true\"\n", block, StringComparison.Ordinal);
                Assert.Contains("    pids_limit: 256\n", block, StringComparison.Ordinal);
                Assert.Contains("    init: true\n", block, StringComparison.Ordinal);
                Assert.Matches("    cpus: (1|0\\.5)\n", block);
                var memory = block.Split('\n').Single(static l => l.StartsWith("    mem_limit: ", StringComparison.Ordinal)).Split(": ")[1];
                Assert.Equal("    memswap_limit: " + memory + "\n", block.Split('\n').Single(static l => l.StartsWith("    memswap_limit: ", StringComparison.Ordinal)) + "\n");
                Assert.Contains("        max-size: \"10m\"\n        max-file: \"5\"\n", block, StringComparison.Ordinal);
                Assert.Contains("    tmpfs:\n      - \"/", block, StringComparison.Ordinal);
                Assert.DoesNotContain("root", block, StringComparison.Ordinal);
                Assert.DoesNotContain("\n    ports:", block, StringComparison.Ordinal);
            }

            var memories = blocks.ToDictionary(static b => b.Key, static b => b.Value.Split('\n').Single(static l => l.StartsWith("    mem_limit: ", StringComparison.Ordinal)).Split(": ")[1].Trim('"'));
            Assert.Equal(instructions.MemoryMegabytes + "m", memories["host"]);
            Assert.Equal(instructions.MemoryMegabytes + "m", memories["migrate"]);
            if (memories.TryGetValue("web", out var web))
            {
                Assert.Equal("128m", web);
            }
        }
    }

    // The text of each service: from its line with two blanks in front to the next line with at most two.
    private static Dictionary<string, string> Services(string file)
    {
        var blocks = new Dictionary<string, string>();
        string? current = null;
        foreach (var line in file.Split('\n'))
        {
            if (line.StartsWith("  ", StringComparison.Ordinal) && !line.StartsWith("   ", StringComparison.Ordinal))
            {
                current = line.Trim().TrimEnd(':') is "host" or "web" or "migrate" ? line.Trim().TrimEnd(':') : null;
            }
            else if (!line.StartsWith(' '))
            {
                current = null;
            }

            if (current is not null)
            {
                blocks[current] = blocks.GetValueOrDefault(current, string.Empty) + line + "\n";
            }
        }

        return blocks;
    }

    [Fact]
    public void A7_the_temporary_files_stay_inside_the_memory_limit()
    {
        Assert.Contains("\"/tmp:size=64m,mode=1777,nosuid,nodev\"", ComposeRenderer.Render(Oidc(memory: 128), Server).ComposeFile, StringComparison.Ordinal);
        Assert.Contains("\"/tmp:size=256m,mode=1777,nosuid,nodev\"", ComposeRenderer.Render(Oidc(memory: 8192), Server).ComposeFile, StringComparison.Ordinal);
    }

    [Fact]
    public void F2_the_migration_is_in_a_profile_so_that_up_does_not_start_it()
    {
        var file = ComposeRenderer.Render(Oidc(), Server).ComposeFile;
        var migrate = file[file.IndexOf("  migrate:", StringComparison.Ordinal)..];
        Assert.Contains("    command:\n      - \"--migrate\"\n    profiles:\n      - \"migrate\"\n    restart: \"no\"\n", migrate, StringComparison.Ordinal);
        Assert.DoesNotContain("profiles:", file[..file.IndexOf("  migrate:", StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    // -- F5: no value in the file.

    [Fact]
    public void F5_no_value_is_in_the_file_and_the_file_and_the_environment_name_the_same_variables()
    {
        foreach (var instructions in new[] { Oidc(), Own() })
        {
            var rendered = ComposeRenderer.Render(instructions, Server);
            var values = instructions.Settings.Concat(instructions.Secrets).Select(static v => v.Value).Append(rendered.Environment["APP_CONNECTION"]).Where(static v => v.Length > 3).Distinct().ToList();
            foreach (var value in values)
            {
                Assert.DoesNotContain(value, rendered.ComposeFile, StringComparison.Ordinal);
            }

            var mentioned = rendered.ComposeFile.Split('\n').Where(static l => l.Contains(": \"${", StringComparison.Ordinal)).Select(static l => l.Trim().Split(':')[0].Trim('"')).Distinct().Order(StringComparer.Ordinal).ToList();
            Assert.Equal([.. rendered.Environment.Keys], mentioned);
            Assert.DoesNotContain("pw-of-the-database", rendered.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("smtp-secret-value", rendered.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void F5_the_connection_string_quotes_a_password_that_needs_it()
    {
        Assert.Equal("Host=postgres;Port=5432;Username=app_crm_2;Password=\"p;w=\"\"x\"\" y\";Database=app_crm_2", ComposeRenderer.Render(Own(), Server).Environment["APP_CONNECTION"]);
        Assert.Equal("Host=postgres;Port=5432;Username=app_tickets;Password=pw-of-the-database;Database=app_tickets", ComposeRenderer.Render(Oidc(), Server).Environment["APP_CONNECTION"]);
    }

    [Theory]
    [InlineData("AUTHENTICATION_AUTHORITY")]
    [InlineData("authentication_audience")]
    [InlineData("WEB_CLIENT_ID")]
    [InlineData("WEB_SCOPE")]
    [InlineData("ADMINISTRATOR_EMAIL")]
    [InlineData("WEB_CONNECT_ORIGINS")]
    public void F6_a_setting_that_is_not_secret_is_refused_as_a_secret_also_when_it_is_missing_as_a_setting(string name)
    {
        var settings = OidcSettings();
        settings.Remove(name.ToUpperInvariant());
        Refused("/secrets/" + name, Oidc(settings: settings, secrets: new Dictionary<string, string>(Secrets()) { [name] = "x" }));
    }

    [Fact]
    public void F6_the_signing_key_reaches_only_an_application_with_its_own_accounts()
    {
        Assert.Equal("signing-key-value", ComposeRenderer.Render(Own(), Server).Environment["Tokens__SigningKey"]);
        var left = Oidc(secrets: new Dictionary<string, string>(Secrets()) { ["TOKENS_SIGNINGKEY"] = "left-over-key" });
        var rendered = ComposeRenderer.Render(left, Server);
        Assert.DoesNotContain("Tokens__SigningKey", rendered.Environment.Keys);
        Assert.DoesNotContain("left-over-key", rendered.Environment.Values);
        Assert.DoesNotContain("TOKENS_SIGNINGKEY", rendered.Environment.Keys);
    }

    [Fact]
    public void F6_a_setting_for_the_web_container_is_ignored_when_there_is_no_web_image()
    {
        var settings = new Dictionary<string, string>(OidcSettings()) { ["WEB_CONNECT_ORIGINS"] = "https://api.example.test" };
        var without = ComposeRenderer.Render(Oidc(web: null, settings: settings), Server);
        Assert.DoesNotContain("WEB_CONNECT_ORIGINS", without.Environment.Keys);
        Assert.DoesNotContain("SITE_ADDRESS", without.Environment.Keys);
        Assert.Equal("https://api.example.test", ComposeRenderer.Render(Oidc(settings: settings), Server).Environment["WEB_CONNECT_ORIGINS"]);
    }

    [Fact]
    public void F6_the_sign_in_values_that_are_built_into_the_web_project_do_not_reach_the_host()
    {
        var environment = ComposeRenderer.Render(Oidc(), Server).Environment;
        Assert.DoesNotContain("WEB_CLIENT_ID", environment.Keys);
        Assert.DoesNotContain("WEB_SCOPE", environment.Keys);
        Assert.Equal("https://login.example.test", environment["Authentication__Authority"]);
        Assert.Equal("https://login.example.test", environment["AUTHENTICATION_AUTHORITY"]);
        Assert.Equal(":8080", environment["SITE_ADDRESS"]);
        // On a network that applications share, the bare name host is every application's host: the web container names its own.
        Assert.Equal("tickets-host:8080", environment["HOST_UPSTREAM"]);
        Assert.Equal("admin@example.test", environment["Identity__Bootstrap__TenantAdministrators__0"]);
        Assert.Equal("smtp.example.test", environment["Smtp__Host"]);
    }

    // -- The operator's own copy of the rules is the Console's.

    [Fact]
    public void F3_the_reserved_names_are_those_of_the_console()
    {
        Assert.Equal(ValueNames.ReservedNames.Order(StringComparer.Ordinal), Names.ReservedNames.Order(StringComparer.Ordinal));
        Assert.Equal(ValueNames.ReservedNamePrefixes.Order(StringComparer.Ordinal), Names.ReservedPrefixes.Order(StringComparer.Ordinal));
        foreach (var name in new[] { "FOO", "Smtp__Host", "AUTHENTICATION_AUTHORITY", "postgres_x", "dotnet_x", "Path", "HOME2" })
        {
            Assert.Equal(ValueNames.IsReserved(name), Names.IsReserved(name));
            Assert.Equal(ValueNames.IsValid(name), Names.IsValueName(name));
        }

        foreach (var name in new[] { "tickets", "a", "xn--a", "Tickets", "a-b", "a-", "console" })
        {
            Assert.Equal(ShortNames.IsValid(name), Names.IsApplication(name));
        }
    }

    [Fact]
    public void A_server_profile_refuses_what_the_renderer_may_not_write()
    {
        Assert.Throws<ArgumentException>(() => new ServerProfile("Eolent App"));
        Assert.Throws<ArgumentException>(() => new ServerProfile("registry\n"));
        Assert.Throws<ArgumentException>(() => new ServerProfile(databaseHost: "postgres\n"));
        Assert.Throws<ArgumentException>(() => new ServerProfile(imageRepositoryPrefix: "x\ny"));
        Assert.Throws<ArgumentException>(() => new ServerProfile(databaseHost: "pg;host"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ServerProfile(databasePort: 0));
        Assert.Contains("registry.example.test/team/tickets-host@", ComposeRenderer.Render(Oidc(), new ServerProfile("registry.example.test/team")).ComposeFile, StringComparison.Ordinal);
    }

    // -- Golden files.

    private static void Golden(string file, string actual)
    {
        var path = Path.Combine(SourceFolder(), "Golden", file);
        if (Environment.GetEnvironmentVariable("EOLENT_UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"The golden file {file} does not exist. Run the tests once with EOLENT_UPDATE_GOLDEN=1 and read what it wrote.");
        Assert.Equal(File.ReadAllText(path), actual);
    }

    private static string SourceFolder()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "EolentHosting.slnx")))
            {
                return Path.Combine(folder.FullName, "tests", "EolentHosting.Operator.Tests");
            }
        }

        throw new InvalidOperationException("The folder of the solution was not found.");
    }
}
