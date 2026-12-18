using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace EolentHosting.Operator.Source;

/// <summary>
/// U7: the files that decide how an application is built and exposed are the system's own. After the upload is unpacked, these are
/// written over it (and the <c>deploy</c> folder and every other <c>nuget.config</c> and <c>.npmrc</c> are removed), and the paths of the
/// upload's files that were not the same are returned, so that a deployment can say which of them were never used.
/// </summary>
public static class SystemFiles
{
    private const string HostDirectory = "{{HOST_DIR}}";
    private const string HostName = "{{HOST_NAME}}";

    /// <summary>Writes the system's files into the unpacked source.</summary>
    /// <param name="source">The folder of the unpacked upload.</param>
    /// <returns>The paths, in the upload's own form, of the files it had and the system did not use or changed; sorted.</returns>
    /// <param name="strictSources">Only the one registry of each kind (the dev hosting): a lock file of the web project that names a package from anywhere but <c>registry.npmjs.org</c> (or a file of the upload) is refused. The paid hosting lifts it.</param>
    /// <exception cref="SourceRefusedException">There is not exactly one host project (<c>*.Host.csproj</c> in <c>src</c> or in a folder below it, at most two levels down: <c>src/X.Host</c> or <c>src/X/X.Host</c>).</exception>
    public static IReadOnlyList<string> Apply(string source, bool strictSources = true)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        var root = Path.GetFullPath(source);
        var differed = new SortedSet<string>(StringComparer.Ordinal);

        var (hostDirectory, hostName) = FindHost(root);
        var hasWeb = File.Exists(Path.Combine(root, "web", "package.json"));
        var files = new List<(string Path, string Content)>
        {
            ("Dockerfile", Resource("host.Dockerfile").Replace(HostDirectory, hostDirectory, StringComparison.Ordinal).Replace(HostName, hostName, StringComparison.Ordinal)),
            (".dockerignore", Resource("host.dockerignore")),
            ("nuget.config", Resource("nuget.config")),
        };
        if (hasWeb)
        {
            files.Add(("web/Dockerfile", Resource("web.Dockerfile")));
            files.Add(("web/.dockerignore", Resource("web.dockerignore")));
            files.Add(("web/Caddyfile", Resource("web.Caddyfile")));
            files.Add(("web/scripts/start-web.sh", Resource("web.start-web.sh")));
        }

        // The configurations of package sources: the system's one at the root, none anywhere else.
        foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            var name = Path.GetFileName(file);
            if ((name.Equals("nuget.config", StringComparison.OrdinalIgnoreCase) && relative != "nuget.config") || name.Equals(".npmrc", StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(file);
                _ = differed.Add(relative);
            }
        }

        if (strictSources && hasWeb)
        {
            CheckNpmSources(Path.Combine(root, "web", "package-lock.json"));
        }

        var deploy = Path.Combine(root, "deploy");
        if (Directory.Exists(deploy))
        {
            Directory.Delete(deploy, recursive: true);
            _ = differed.Add("deploy/");
        }

        foreach (var (path, content) in files)
        {
            var full = Path.Combine(root, path);
            if (File.Exists(full) && File.ReadAllText(full, Encoding.UTF8) != content)
            {
                _ = differed.Add(path);
            }

            _ = Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content, new UTF8Encoding(false));
        }

        return [.. differed];
    }

    // npm installs what the lock file says, from the address it says (npm ci refuses a lock that disagrees with package.json), so the lock file is the one place to look: every "resolved" must be the registry or a file of the upload.
    private static void CheckNpmSources(string lockFile)
    {
        if (!File.Exists(lockFile))
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(lockFile), new JsonDocumentOptions { MaxDepth = 256 });
            if (HasForeignSource(document.RootElement))
            {
                throw new SourceRefusedException("NpmPackageFromOtherSource", "web/package-lock.json");
            }
        }
        catch (JsonException)
        {
            throw new SourceRefusedException("NpmLockUnreadable", "web/package-lock.json");
        }
    }

    private static bool HasForeignSource(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().Any(static p => p.Name == "resolved" && p.Value.ValueKind == JsonValueKind.String
            ? !IsAllowedSource(p.Value.GetString()!)
            : HasForeignSource(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(HasForeignSource),
        _ => false,
    };

    private static bool IsAllowedSource(string resolved)
        => resolved.StartsWith("https://registry.npmjs.org/", StringComparison.Ordinal) || resolved.StartsWith("file:", StringComparison.Ordinal);

    // The one project that ends in .Host.csproj below src: its folder and its assembly name.
    private static (string Directory, string Name) FindHost(string root)
    {
        var src = Path.Combine(root, "src");
        // The Mac's tar adds a hidden file "._<name>" (metadata) next to each file: it is not a project.
        var hosts = Directory.Exists(src)
            ? Directory.EnumerateFiles(src, "*.Host.csproj", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, AttributesToSkip = FileAttributes.ReparsePoint })
                .Where(static f => !AppleDouble.IsName(f)).ToList()
            : [];
        if (hosts.Count != 1)
        {
            throw new SourceRefusedException(hosts.Count == 0 ? "NoHostProject" : "SeveralHostProjects");
        }

        var directory = Path.GetRelativePath(root, Path.GetDirectoryName(hosts[0])!).Replace('\\', '/');
        var name = Path.GetFileNameWithoutExtension(hosts[0]);

        // Both go into a Dockerfile: nothing but what a project folder and an assembly name hold.
        if (!directory.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '/') || !name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
        {
            throw new SourceRefusedException("UnsafeHostProjectName");
        }

        return (directory, name);
    }

    private static string Resource(string name)
    {
        var assembly = typeof(SystemFiles).Assembly;
        using var stream = assembly.GetManifestResourceStream($"EolentHosting.Operator.SystemFiles.{name}") ?? throw new InvalidOperationException($"The system file {name} is missing from the operator.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
