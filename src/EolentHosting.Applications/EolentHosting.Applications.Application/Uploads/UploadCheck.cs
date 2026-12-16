using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Uploads;

/// <summary>What the check found out about an accepted archive.</summary>
/// <param name="EolentVersion">From <c>eolent.json</c>.</param>
/// <param name="HasWeb">Whether there is a web project.</param>
/// <param name="UnusedFiles">The files the system replaces by its own (U7).</param>
public sealed record SourceDescription(string EolentVersion, bool HasWeb, IReadOnlyList<string> UnusedFiles);

/// <summary>Decides whether an archive is an Eolent application that this version can run (U3), holds no secret (U4), and which of its files will not be used (U7). It reads; it writes and runs nothing.</summary>
public static partial class UploadCheck
{
    private const int MaxManifestBytes = 64 * 1024;
    private const int MaxNamedSecrets = 20;

    /// <summary>The supported Eolent version: the one this program is built with (PRD, open question 1).</summary>
    public static string SupportedVersion { get; } = typeof(EolentException).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>Checks the archive and describes it, or throws the refusal.</summary>
    public static async Task<SourceDescription> RunAsync(Stream archive, ArchiveLimits limits, CancellationToken cancellationToken)
    {
        var (secrets, unused, paths) = (new List<string>(), new SortedSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        byte[]? manifest = null;
        await foreach (var file in SourceArchive.ReadAsync(archive, limits, cancellationToken).ConfigureAwait(false))
        {
            paths.Add(file.Path);
            if (file.Path == "eolent.json")
            {
                if (file.Length > MaxManifestBytes)
                {
                    throw UploadErrors.Refused(UploadErrors.ManifestInvalid);
                }

                manifest = new byte[file.Length];
                await file.Content.ReadExactlyAsync(manifest, cancellationToken).ConfigureAwait(false);
            }

            if (await SecretAsync(file, cancellationToken).ConfigureAwait(false) is { } secret && secrets.Count < MaxNamedSecrets && !secrets.Contains(secret))
            {
                secrets.Add(secret);
            }

            if (Unused(file.Path) is { } name && unused.Count < SourceUpload.MaxUnusedFiles)
            {
                unused.Add(name);
            }
        }

        if (secrets.Count > 0)
        {
            throw UploadErrors.Refused(UploadErrors.SecretFiles, ("files", string.Join(", ", secrets.Select(UploadErrors.Shown))));
        }

        var (name_, version) = Manifest(manifest);
        var host = $"src/{name_}.Host/";
        Require(paths, $"{host}{name_}.Host.csproj");
        if (!paths.Any(p => p.StartsWith(host + "Migrations/", StringComparison.Ordinal) && Migration().IsMatch(p)))
        {
            throw UploadErrors.Refused(UploadErrors.NoMigration);
        }

        var web = paths.Contains("web/package.json");
        if (web)
        {
            Require(paths, "web/package-lock.json");
        }

        return new SourceDescription(version, web, [.. unused]);
    }

    private static void Require(HashSet<string> paths, string path)
    {
        if (!paths.Contains(path))
        {
            throw UploadErrors.RefusedAt(UploadErrors.FileMissing, path);
        }
    }

    private static (string Name, string Version) Manifest(byte[]? content)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(content ?? throw UploadErrors.Refused(UploadErrors.NoManifest), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw UploadErrors.Refused(UploadErrors.ManifestInvalid);
        }

        string Value(string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
        foreach (var (property, supported) in new[] { ("stack", "dotnet"), ("database", "postgresql") })
        {
            if (Value(property) != supported)
            {
                throw UploadErrors.Refused(UploadErrors.NotSupported, ("property", property), ("value", UploadErrors.Shown(Value(property))), ("supported", supported));
            }
        }

        if (Value("eolentVersion") != SupportedVersion)
        {
            throw UploadErrors.Refused(UploadErrors.VersionNotSupported, ("version", UploadErrors.Shown(Value("eolentVersion"))), ("supported", SupportedVersion));
        }

        // The name becomes part of a path and of a build command, so it is no more than the name of a .NET project.
        return Value("name") is { Length: <= 100 } name && ProjectName().IsMatch(name) ? (name, SupportedVersion) : throw UploadErrors.Refused(UploadErrors.ManifestInvalid);
    }

    // The file or the folder to name when it usually holds a secret, else null. Names are compared without regard to case.
    private static async Task<string?> SecretAsync(ArchiveFile file, CancellationToken cancellationToken)
    {
        var path = file.Path.ToLowerInvariant();
        var name = path[(path.LastIndexOf('/') + 1)..];
        foreach (var folder in new[] { "deploy/backups/", "deploy/key-backups/" })
        {
            if (path.StartsWith(folder, StringComparison.Ordinal))
            {
                return folder;
            }
        }

        // The history keeps what was deleted, and its configuration may hold an access token.
        if (path.StartsWith(".git/", StringComparison.Ordinal))
        {
            return ".git/";
        }

        if (name == ".env" || (name.StartsWith(".env.", StringComparison.Ordinal) && name is not (".env.example" or ".env.sample" or ".env.template"))
            || name is "id_rsa" or "id_dsa" or "id_ecdsa" or "id_ed25519"
            || name.EndsWith(".pfx", StringComparison.Ordinal) || name.EndsWith(".p12", StringComparison.Ordinal) || name.EndsWith(".key", StringComparison.Ordinal)
            || KeyRingFile().IsMatch(name))
        {
            return file.Path;
        }

        // These are harmless as a rule; the content tells.
        string[] marks = name.EndsWith(".pem", StringComparison.Ordinal) ? ["PRIVATE KEY"]
            : name == ".npmrc" ? ["_auth", "_password"]
            : name == "nuget.config" ? ["packageSourceCredentials", "<apikeys"]
            : [];
        return marks.Length > 0 && await ContainsAsync(file.Content, marks, cancellationToken).ConfigureAwait(false) ? file.Path : null;
    }

    // U7. A folder is one entry.
    private static string? Unused(string path)
    {
        if (path.StartsWith("deploy/", StringComparison.Ordinal))
        {
            return "deploy/";
        }

        var name = path[(path.LastIndexOf('/') + 1)..];
        return path is "Dockerfile" or ".dockerignore" or "web/Dockerfile" or "web/.dockerignore" or "web/Caddyfile" or "web/scripts/start-web.sh"
            || name.Equals("nuget.config", StringComparison.OrdinalIgnoreCase) || name.Equals(".npmrc", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    // The whole file, piece by piece. The end of each piece is looked at again with the next one, so that a mark on the border is found.
    private static async Task<bool> ContainsAsync(Stream content, string[] marks, CancellationToken cancellationToken)
    {
        var buffer = new byte[32 * 1024];
        var overlap = marks.Max(static m => m.Length) - 1;
        for (var kept = 0; ;)
        {
            var count = await content.ReadAsync(buffer.AsMemory(kept), cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                return false;
            }

            var filled = kept + count;
            var text = Encoding.Latin1.GetString(buffer, 0, filled);
            if (marks.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            kept = Math.Min(overlap, filled);
            buffer.AsSpan(filled - kept, kept).CopyTo(buffer);
        }
    }

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ProjectName();

    [GeneratedRegex(@"/[0-9]{14}_[A-Za-z0-9_]+\.cs\z", RegexOptions.CultureInvariant)]
    private static partial Regex Migration();

    [GeneratedRegex(@"^key-[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\.xml\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyRingFile();
}
