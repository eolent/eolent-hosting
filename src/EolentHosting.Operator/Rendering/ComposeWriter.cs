using System;
using System.Text;

namespace EolentHosting.Operator.Rendering;

/// <summary>
/// Writes a <see cref="ComposeModel"/> as a Compose file (PRD, F1). It is the only place that writes text of the file, and it writes every text as a double-quoted string with the quote, the backslash and
/// the control characters escaped, so that nothing in the model can end its string and start a key. The lines end with a line feed, whatever the system, so that a file is the same on every machine.
/// </summary>
internal static class ComposeWriter
{
    /// <summary>The Compose file of the model.</summary>
    public static string Write(ComposeModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var text = new StringBuilder();
        Line(text, 0, "name: " + Quote(model.Project));
        Line(text, 0, "services:");
        foreach (var service in model.Services)
        {
            WriteService(text, service, model.Application);
        }

        Line(text, 0, "networks:");
        Line(text, 1, "app:");
        Line(text, 2, "name: " + Quote(model.Network));
        if (model.NetworkIsShared)
        {
            Line(text, 2, "external: true");
        }

        Line(text, 0, "volumes:");
        Line(text, 1, "keys:");
        Line(text, 2, "name: " + Quote(model.KeysVolume));
        return text.ToString();
    }

    /// <summary>A double-quoted string, which is valid in YAML and in JSON alike.</summary>
    public static string Quote(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var quoted = new StringBuilder(value.Length + 2).Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"':
                    quoted.Append("\\\"");
                    break;
                case '\\':
                    quoted.Append("\\\\");
                    break;
                case < ' ' or '\u007f':
                    quoted.Append("\\u").Append(((int)c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
                    break;
                default:
                    quoted.Append(c);
                    break;
            }
        }

        return quoted.Append('"').ToString();
    }

    private static void WriteService(StringBuilder text, ServiceModel service, string application)
    {
        Line(text, 1, service.Name + ":");
        Line(text, 2, "image: " + Quote(service.Image));
        if (service.Command.Count > 0)
        {
            Line(text, 2, "command:");
            foreach (var argument in service.Command)
            {
                Line(text, 3, "- " + Quote(argument));
            }
        }

        if (service.Profile is { } profile)
        {
            Line(text, 2, "profiles:");
            Line(text, 3, "- " + Quote(profile));
        }

        Line(text, 2, "restart: " + Quote(service.Restart));
        Line(text, 2, "init: true");
        Line(text, 2, "user: " + Quote(service.User));
        Line(text, 2, "read_only: true");
        Line(text, 2, "cap_drop:");
        Line(text, 3, "- \"ALL\"");
        Line(text, 2, "security_opt:");
        Line(text, 3, "- \"no-new-privileges:true\"");
        Line(text, 2, "pids_limit: " + service.Processes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Line(text, 2, "cpus: " + service.Cpus);
        Line(text, 2, "mem_limit: " + Quote(service.Memory));
        Line(text, 2, "memswap_limit: " + Quote(service.Memory));
        Line(text, 2, "tmpfs:");
        foreach (var folder in service.Tmpfs)
        {
            Line(text, 3, "- " + Quote(folder));
        }

        Line(text, 2, "logging:");
        Line(text, 3, "driver: \"json-file\"");
        Line(text, 3, "options:");
        Line(text, 4, "max-size: \"10m\"");
        Line(text, 4, "max-file: \"5\"");
        Line(text, 2, "stop_grace_period: \"30s\"");
        Line(text, 2, "networks:");
        Line(text, 3, "app:");
        Line(text, 4, "aliases:");
        Line(text, 5, "- " + Quote(application + "-" + service.Name));
        if (service.HealthCheck is { } check)
        {
            Line(text, 2, "healthcheck:");
            Line(text, 3, "test: [\"CMD-SHELL\", " + Quote(check) + "]");
            Line(text, 3, "interval: \"15s\"");
            Line(text, 3, "timeout: \"3s\"");
            Line(text, 3, "retries: 3");
        }

        Line(text, 2, "environment:");
        foreach (var name in service.Environment)
        {
            // The file names the variable; its value is in the environment of the stack (F5). The key is quoted like every other text, although a name is checked before it gets here.
            Line(text, 3, Quote(name) + ": " + Quote("${" + name + "}"));
        }

        if (service.KeysMount)
        {
            Line(text, 2, "volumes:");
            Line(text, 3, "- \"keys:/keys\"");
        }
    }

    private static void Line(StringBuilder text, int depth, string content) => text.Append(' ', depth * 2).Append(content).Append('\n');
}
