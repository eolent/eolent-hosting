using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Applications.Tests;
using EolentHosting.Operator.Source;

namespace EolentHosting.Operator.Tests;

/// <summary>The operator's own reader of the source of a build (T9): it refuses everything that is not a plain, safe archive, whatever the Console has checked, and leaves nothing behind.</summary>
public sealed class SourceFolderTests : IDisposable
{
    private readonly string _work = Directory.CreateTempSubdirectory("operator-source").FullName;

    public void Dispose() => Directory.Delete(_work, recursive: true);

    private static string Sha(byte[] archive) => Convert.ToHexStringLower(SHA256.HashData(archive));

    private string Target => Path.Combine(_work, "builds", "one", "src");

    private async Task UnpackAsync(byte[] archive, string? sha = null, long limit = SourceFolder.DefaultUnpackedBytes, int entries = 50_000)
    {
        using var stream = new MemoryStream(archive);
        await SourceFolder.UnpackAsync(stream, sha ?? Sha(archive), Target, limit, CancellationToken.None, entries);
    }

    private async Task RefusedAsync(string reason, byte[] archive, long limit = SourceFolder.DefaultUnpackedBytes, int entries = 50_000)
    {
        var refusal = await Assert.ThrowsAsync<SourceRefusedException>(() => UnpackAsync(archive, null, limit, entries));
        Assert.Equal(reason, refusal.Reason);
        Assert.Equal(SourceRefusedException.Code, "Operator.Source.Refused");
        Assert.False(Directory.Exists(Target), "A refused archive left its folder.");
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(Target)!, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task T9_a_plain_archive_is_unpacked_into_a_folder_of_its_own_and_the_download_is_gone()
    {
        await UnpackAsync(Archives.With(("note.txt", "hello"), ("src/deep/er/file.cs", "class A {}")));
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(Target, "note.txt")));
        Assert.Equal("class A {}", await File.ReadAllTextAsync(Path.Combine(Target, "src", "deep", "er", "file.cs")));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(Target)!, ".*"));
    }

    [Fact]
    public async Task T9_the_hidden_metadata_files_of_the_Mac_tar_are_not_unpacked()
    {
        await UnpackAsync(Archives.With(("src/._App.csproj", "metadata of the Mac"), ("src/App.csproj", "<Project/>"), ("._note.txt", "m"), ("note.txt", "hello")));
        Assert.Empty(Directory.EnumerateFiles(Target, "._*", SearchOption.AllDirectories));
        Assert.True(File.Exists(Path.Combine(Target, "src", "App.csproj")));
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(Target, "note.txt")));
    }

    [Fact]
    public async Task T9_an_archive_that_is_not_the_one_of_the_instructions_is_not_read_at_all()
    {
        var archive = Archives.With(("note.txt", "hello"));
        var refusal = await Assert.ThrowsAsync<SourceRefusedException>(() => UnpackAsync(archive, new string('0', 64)));
        Assert.Equal("ChecksumDiffers", refusal.Reason);
        Assert.False(Directory.Exists(Target));
        // Also an archive that is hostile: it is refused for its checksum, before anyone reads a header.
        var hostile = Archives.Then(Archives.Entry("../outside", "x"));
        Assert.Equal("ChecksumDiffers", (await Assert.ThrowsAsync<SourceRefusedException>(() => UnpackAsync(hostile, Sha(archive)))).Reason);
    }

    [Fact]
    public async Task T9_the_upper_case_checksum_is_the_same_checksum()
    {
        var archive = Archives.With(("note.txt", "hello"));
        await UnpackAsync(archive, Sha(archive).ToUpperInvariant());
        Assert.True(File.Exists(Path.Combine(Target, "note.txt")));
    }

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
    public async Task T9_a_path_that_leaves_the_folder_or_is_not_one_is_refused(string path) => await RefusedAsync("UnsafePath", Archives.Then(Archives.Entry(path, "x")));

    [Theory]
    [InlineData('1')]
    [InlineData('2')]
    [InlineData('3')]
    [InlineData('4')]
    [InlineData('6')]
    [InlineData('S')]
    [InlineData('7')]
    public async Task T9_links_devices_and_other_special_entries_are_refused(char type) => await RefusedAsync("NotAFile", Archives.Then(Archives.Entry("a", type: type)));

    [Fact]
    public async Task T9_a_link_that_leads_out_of_the_folder_is_never_made()
    {
        // The archive names a link to the folder above and then a file below it: the file would land outside. The link is refused, so there is no way to write through it.
        await RefusedAsync("NotAFile", Archives.Then(Archives.Entry("link", type: '2'), Archives.Entry("link/outside.txt", "x")));
        Assert.False(File.Exists(Path.Combine(_work, "outside.txt")));
    }

    [Fact]
    public async Task T9_the_same_path_twice_or_a_file_that_is_also_a_folder_is_refused()
    {
        await RefusedAsync("DuplicatePath", Archives.Then(Archives.Entry("eolent.json", "{}")));
        await RefusedAsync("DuplicatePath", Archives.Then(Archives.Entry("a", "x"), Archives.Entry("a/b/c", "x")));
        await RefusedAsync("DuplicatePath", Archives.Then(Archives.Entry("a/b/c", "x"), Archives.Entry("a", "x")));
        await RefusedAsync("DuplicatePath", Archives.Then(Archives.Entry("Eolent.json", "{}")));
    }

    [Fact]
    public async Task T9_the_size_is_counted_while_reading_not_taken_from_the_archive()
    {
        var bomb = Archives.Then(Archives.Entry("zeros.bin", new byte[20 * 1024 * 1024]));
        Assert.True(bomb.Length < 1024 * 1024);
        await RefusedAsync("UnpackedTooLarge", bomb, limit: 5 * 1024 * 1024);
        await RefusedAsync("NotAnArchive", Archives.Then(Archives.Entry("a", "x", size: 8L * 1024 * 1024 * 1024 - 1)));
    }

    [Fact]
    public async Task T9_the_description_of_an_entry_cannot_ask_for_memory()
    {
        await RefusedAsync("NotAnArchive", Archives.Then(Archives.Entry("a", type: 'x', size: 2_000_000_000)));
        await RefusedAsync("NotAnArchive", Archives.Then(Archives.Entry("a", type: 'L', size: 2_000_000_000)));
    }

    [Fact]
    public async Task T9_a_sparse_file_description_is_refused()
        => await RefusedAsync("NotAnArchive", Archives.Then(Archives.Attributes("GNU.sparse.map", "0,1"), Archives.Entry("a", "x")));

    [Fact]
    public async Task T9_too_many_entries_are_refused_also_when_they_only_describe_others()
    {
        await RefusedAsync("TooManyEntries", Archives.Then([.. Enumerable.Range(0, 30).Select(static i => Archives.Entry("f" + i, "x"))]), entries: 10);
        await RefusedAsync("TooManyEntries", Archives.Then([.. Enumerable.Range(0, 60).Select(static _ => Archives.Attributes("comment", "x"))]), entries: 10);
    }

    [Fact]
    public async Task T9_what_is_no_complete_archive_is_refused_and_leaves_nothing()
    {
        var archive = Archives.With(("note.txt", new string('x', 5000)));
        await RefusedAsync("NotAnArchive", archive[..(archive.Length / 2)]);
        await RefusedAsync("NotAnArchive", [.. Enumerable.Range(0, 2000).Select(static i => (byte)(i * 31))]);
        await RefusedAsync("NotAnArchive", []);
    }

    [Fact]
    public async Task T9_a_file_is_written_only_below_the_folder_and_never_over_another()
    {
        // The folder of a build exists only once: a second run into it is a programming error, not an overwrite.
        await UnpackAsync(Archives.With(("note.txt", "one")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => UnpackAsync(Archives.With(("note.txt", "two"))));
        Assert.Equal("one", await File.ReadAllTextAsync(Path.Combine(Target, "note.txt")));
    }
}
