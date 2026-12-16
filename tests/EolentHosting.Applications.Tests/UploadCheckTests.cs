using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using EolentHosting.Applications.Application.Uploads;

namespace EolentHosting.Applications.Tests;

/// <summary>The check of an archive without a host: every kind of bad one is refused for its own reason (U2 to U4, U7).</summary>
public sealed class UploadCheckTests
{
    private static readonly ArchiveLimits Limits = new(64L * 1024 * 1024);

    private static Task<SourceDescription> CheckAsync(byte[] archive, ArchiveLimits? limits = null) => UploadCheck.RunAsync(new MemoryStream(archive), limits ?? Limits, default);

    private static async Task RefusedAsync(string code, byte[] archive, ArchiveLimits? limits = null)
        => Assert.Equal(code, (await Assert.ThrowsAsync<EolentException>(() => CheckAsync(archive, limits))).Code);

    [Fact]
    public async Task U3_an_application_is_described()
    {
        Assert.False((await CheckAsync(Archives.With())).HasWeb);
        var full = await CheckAsync(Archives.With(("web/package.json", "{}"), ("web/package-lock.json", "{}"), (".env.example", "A="), ("certificates/public.pem", "-----BEGIN CERTIFICATE-----")));
        Assert.True(full.HasWeb);
        Assert.Equal(UploadCheck.SupportedVersion, full.EolentVersion);
        Assert.Empty(full.UnusedFiles);
    }

    [Theory]
    [InlineData(TarEntryFormat.Ustar)]
    [InlineData(TarEntryFormat.Pax)]
    [InlineData(TarEntryFormat.Gnu)]
    public async Task U1_archives_of_the_usual_formats_are_read_with_long_and_foreign_names(TarEntryFormat format)
    {
        var files = Archives.Application();
        var name = "docs/" + new string('d', 90) + "/" + (format == TarEntryFormat.Ustar ? "note.md" : new string('č', 70) + ".md");
        files[name] = new string('x', 1500);
        var found = new Dictionary<string, string>();
        await foreach (var file in SourceArchive.ReadAsync(new MemoryStream(Archives.ByLibrary(format, files)), Limits, default))
        {
            using var reader = new StreamReader(file.Content);
            found[file.Path] = await reader.ReadToEndAsync();
        }

        Assert.Equal(files.OrderBy(static f => f.Key, StringComparer.Ordinal), found.OrderBy(static f => f.Key, StringComparer.Ordinal));
    }

    [Fact]
    public async Task U1_folders_a_leading_dot_and_the_comment_of_git_archive_are_accepted()
        => Assert.False((await CheckAsync(Archives.Pack([.. Archives.Attributes("comment", "1f2c612c", 'g'), .. Archives.Entry("./", type: '5'), .. Archives.Entry("./src/", type: '5'), .. Archives.Application().SelectMany(static f => Archives.Entry("./" + f.Key, f.Value))]))).HasWeb);

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("../outside")]
    [InlineData("src/../../outside")]
    [InlineData("src/..")]
    [InlineData("./../outside")]
    [InlineData("src//a")]
    [InlineData("src/./a")]
    [InlineData("src\\..\\..\\a")]
    [InlineData("C:/a")]
    [InlineData("a\u001b[31m")]
    public async Task U2_a_path_that_leaves_the_archive_or_is_not_one_is_refused(string path)
    {
        await RefusedAsync(UploadErrors.UnsafePath, Archives.Then(Archives.Entry(path, "x")));
        await RefusedAsync(UploadErrors.UnsafePath, Archives.Then(Archives.Entry(path + "/", type: '5')));
        await RefusedAsync(UploadErrors.UnsafePath, Archives.Then(Archives.Attributes("path", path), Archives.Entry("harmless", "x")));
        await RefusedAsync(UploadErrors.UnsafePath, Archives.Then(Archives.Entry("long", path + "\0", 'L'), Archives.Entry("harmless", "x")));
    }

    [Fact]
    public async Task U2_names_that_are_too_long_not_text_or_the_root_are_refused()
    {
        await RefusedAsync(UploadErrors.UnsafePath, Archives.Then(Archives.Entry("/", type: '5')));
        await RefusedAsync(UploadErrors.UnsafePath, Archives.Then(Archives.Attributes("path", new string('a', 256)), Archives.Entry("a", "x")));
        await RefusedAsync(UploadErrors.UnsafePath, Archives.Then(Archives.Attributes("path", string.Join('/', Enumerable.Repeat("abcdefgh", 120))), Archives.Entry("a", "x")));
        await RefusedAsync(UploadErrors.UnsafePath, Archives.Then(Archives.Attributes("path", "harmless\0/../../a"), Archives.Entry("a", "x")));
        await RefusedAsync(UploadErrors.UnsafePath, Archives.Then(Archives.Entry("long", [0xff, 0xfe], 'L'), Archives.Entry("a", "x")));
    }

    [Theory]
    [InlineData('1')]
    [InlineData('2')]
    [InlineData('3')]
    [InlineData('4')]
    [InlineData('6')]
    [InlineData('S')]
    [InlineData('7')]
    public async Task U2_links_devices_and_other_special_entries_are_refused(char type) => await RefusedAsync(UploadErrors.NotAFile, Archives.Then(Archives.Entry("a", type: type)));

    [Fact]
    public async Task U2_the_same_path_twice_or_a_file_that_is_also_a_folder_is_refused()
    {
        await RefusedAsync(UploadErrors.DuplicatePath, Archives.Then(Archives.Entry("eolent.json", "{}")));
        await RefusedAsync(UploadErrors.DuplicatePath, Archives.Then(Archives.Entry("./eolent.json", "{}")));
        await RefusedAsync(UploadErrors.DuplicatePath, Archives.Then(Archives.Entry("a", "x"), Archives.Entry("a/b/c", "x")));
        await RefusedAsync(UploadErrors.DuplicatePath, Archives.Then(Archives.Entry("a/b/c", "x"), Archives.Entry("a", "x")));
        await RefusedAsync(UploadErrors.DuplicatePath, Archives.Then(Archives.Entry("a", "x"), Archives.Entry("a/", type: '5')));
        await RefusedAsync(UploadErrors.DuplicatePath, Archives.Then(Archives.Entry("Eolent.json", "{}")));
        Assert.False((await CheckAsync(Archives.Then(Archives.Entry("a/b/c", "x"), Archives.Entry("A/b/d", "x"), Archives.Entry("a/b/", type: '5')))).HasWeb);
    }

    [Fact]
    public async Task U2_the_size_is_counted_while_reading_not_taken_from_the_archive()
    {
        // 80 MB of zeros are 350 KB in the archive. The last one claims more than it has, and must not get the space reserved.
        var bomb = Archives.Then(Archives.Entry("zeros.bin", new byte[80 * 1024 * 1024]));
        Assert.True(bomb.Length < 1024 * 1024);
        await RefusedAsync(UploadErrors.UnpackedTooLarge, bomb);
        await RefusedAsync(UploadErrors.NotAnArchive, Archives.Then(Archives.Entry("a", "x", size: 8L * 1024 * 1024 * 1024 - 1)));
    }

    [Fact]
    public async Task U2_the_description_of_an_entry_cannot_ask_for_memory()
    {
        await RefusedAsync(UploadErrors.NotAnArchive, Archives.Then(Archives.Entry("a", type: 'x', size: 2_000_000_000)));
        await RefusedAsync(UploadErrors.NotAnArchive, Archives.Then(Archives.Entry("a", type: 'L', size: 2_000_000_000)));
    }

    [Fact]
    public async Task U2_too_many_entries_are_refused_also_when_they_only_describe_others()
    {
        var limits = Limits with { Entries = 10 };
        await RefusedAsync(UploadErrors.TooManyEntries, Archives.Then([.. Enumerable.Range(0, 8).Select(static i => Archives.Entry("f" + i, "x"))]), limits);
        await RefusedAsync(UploadErrors.TooManyEntries, Archives.Then([.. Enumerable.Range(0, 30).Select(static _ => Archives.Attributes("comment", "x"))]), limits);
        Assert.False((await CheckAsync(Archives.Then([.. Enumerable.Range(0, 7).Select(static i => Archives.Entry("f" + i, "x"))]), limits)).HasWeb);
    }

    [Fact]
    public async Task U1_what_is_no_complete_archive_is_refused()
    {
        var good = Archives.With();
        var entries = Archives.Application().SelectMany(static f => Archives.Entry(f.Key, f.Value)).ToArray();
        var damaged = entries.ToArray();
        damaged[3]++;
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.CreateEntry("eolent.json");
        }

        foreach (var bad in new[] { [], Encoding.UTF8.GetBytes("no archive"), zip.ToArray(), good[..(good.Length / 2)], Archives.Pack(entries, end: false), Archives.Pack(damaged), Archives.Pack("no tar"u8.ToArray()),
            Archives.Then(Archives.Attributes("GNU.sparse.realsize", "1"), Archives.Entry("a", "x")), Archives.Then(Archives.Attributes("path", "a", 'g')), Archives.Then(Archives.Attributes("path", "a")), Archives.Then(Archives.Entry("a", "99 b\n", 'x')) })
        {
            await RefusedAsync(UploadErrors.NotAnArchive, bad);
        }
    }

    [Fact]
    public async Task U2_damaged_archives_never_cause_anything_but_a_refusal()
    {
        // Every run the same: a failure can be repeated. The archive is changed inside, then packed, so that the reader sees the damage and not only the decompression.
        var random = new Random(20261216);
        var entries = new[] { Archives.Attributes("path", "docs/" + new string('a', 120)), Archives.Entry("a", "x"), Archives.Entry("long", "docs/b\0", 'L'), Archives.Entry("b", "y") }
            .Concat(Archives.Application().Select(static f => Archives.Entry(f.Key, f.Value))).SelectMany(static e => e).ToArray();
        for (var i = 0; i < 3000; i++)
        {
            var changed = entries.ToArray();
            for (var n = random.Next(1, 4); n > 0; n--)
            {
                var header = random.Next(changed.Length / 512) * 512;
                changed[header + random.Next(512)] = (byte)random.Next(256);
                if (random.Next(2) == 0)
                {
                    // With a correct checksum, so that the change is read.
                    changed.AsSpan(header + 148, 8).Fill((byte)' ');
                    Encoding.ASCII.GetBytes(Convert.ToString(changed.Skip(header).Take(512).Sum(static b => b), 8).PadLeft(6, '0') + "\0 ").CopyTo(changed, header + 148);
                }
            }

            try
            {
                await foreach (var file in SourceArchive.ReadAsync(new MemoryStream(Archives.Pack(changed)), Limits, default))
                {
                    Assert.StartsWith("/root/", Path.GetFullPath(Path.Combine("/root", file.Path)), StringComparison.Ordinal);
                }
            }
            catch (EolentException)
            {
            }
        }
    }

    public static TheoryData<string, string, string?> Incomplete => new()
    {
        { UploadErrors.NoManifest, "eolent.json", null },
        { UploadErrors.ManifestInvalid, "eolent.json", "{" },
        { UploadErrors.ManifestInvalid, "eolent.json", Archives.Manifest() + new string(' ', 70_000) },
        { UploadErrors.ManifestInvalid, "eolent.json", Archives.Manifest(name: "../../etc") },
        { UploadErrors.ManifestInvalid, "eolent.json", Archives.Manifest(name: "a;rm") },
        { UploadErrors.NotSupported, "eolent.json", "[]" },
        { UploadErrors.NotSupported, "eolent.json", Archives.Manifest(stack: "kotlin") },
        { UploadErrors.NotSupported, "eolent.json", Archives.Manifest(database: "sqlserver") },
        { UploadErrors.VersionNotSupported, "eolent.json", Archives.Manifest(version: "0.1.0") },
        { UploadErrors.FileMissing, "src/Tickets.Host/Tickets.Host.csproj", null },
        { UploadErrors.FileMissing, "web/package.json", "{}" },
        { UploadErrors.NoMigration, "src/Tickets.Host/Migrations/PostgreSql/20261215101720_Initial.cs", null },
    };

    [Theory]
    [MemberData(nameof(Incomplete))]
    public async Task U3_what_this_version_cannot_run_is_refused_with_its_own_reason(string code, string path, string? content) => await RefusedAsync(code, Archives.With((path, content)));

    [Fact]
    public async Task U3_an_application_inside_a_folder_is_refused()
        => await RefusedAsync(UploadErrors.NoManifest, Archives.Pack([.. Archives.Application().SelectMany(static f => Archives.Entry("tickets/" + f.Key, f.Value))]));

    [Theory]
    [InlineData(".env", "A=1", ".env")]
    [InlineData("deploy/.ENV", "A=1", "deploy/.ENV")]
    [InlineData("web/.env.local", "A=1", "web/.env.local")]
    [InlineData("certificates/site.pfx", "x", "certificates/site.pfx")]
    [InlineData("certificates/site.key", "x", "certificates/site.key")]
    [InlineData("certificates/site.pem", "-----BEGIN RSA PRIVATE KEY-----", "certificates/site.pem")]
    [InlineData("id_ed25519", "x", "id_ed25519")]
    [InlineData(".git/config", "x", ".git/")]
    [InlineData("deploy/backups/app.dump", "x", "deploy/backups/")]
    [InlineData("deploy/key-backups/app.keys.tar", "x", "deploy/key-backups/")]
    [InlineData("keys/key-0f8fad5b-d9cb-469f-a165-70867728950e.xml", "x", "keys/key-0f8fad5b-d9cb-469f-a165-70867728950e.xml")]
    [InlineData("web/.npmrc", "//registry.npmjs.org/:_authToken=x", "web/.npmrc")]
    [InlineData("NuGet.Config", "<packageSourceCredentials>", "NuGet.Config")]
    public async Task U4_a_file_that_usually_holds_a_secret_is_refused_and_named(string path, string content, string named)
    {
        var refusal = await Assert.ThrowsAsync<EolentException>(() => CheckAsync(Archives.With((path, content))));
        Assert.Equal(UploadErrors.SecretFiles, refusal.Code);
        Assert.Contains(refusal.Arguments, a => Equals(a.Value, named));
    }

    [Fact]
    public async Task U4_a_private_key_is_found_wherever_it_is_in_a_large_file()
    {
        // Around the border of the first piece that is read, and far behind it.
        foreach (var before in Enumerable.Range(32 * 1024 - 20, 24).Append(300_000))
        {
            await RefusedAsync(UploadErrors.SecretFiles, Archives.With(("chain.pem", new string('x', before) + "PRIVATE KEY" + new string('x', 100))));
        }
    }

    [Fact]
    public async Task U7_the_files_that_the_system_replaces_are_named()
    {
        var described = await CheckAsync(Archives.With(("Dockerfile", "FROM evil"), (".dockerignore", ""), ("deploy/compose.yaml", ""), ("deploy/Caddyfile", ""), ("web/package.json", "{}"), ("web/package-lock.json", "{}"),
            ("web/Dockerfile", ""), ("web/Caddyfile", ""), ("web/scripts/start-web.sh", ""), ("web/.npmrc", "registry=x"), ("src/NuGet.config", "<a/>"), ("docs/Dockerfile", "")));
        Assert.Equal([".dockerignore", "Dockerfile", "deploy/", "src/NuGet.config", "web/.npmrc", "web/Caddyfile", "web/Dockerfile", "web/scripts/start-web.sh"], described.UnusedFiles);
    }
}
