using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Operator.Source;

/// <summary>Where the source of a build goes and how it gets there (PRD, T9): the archive is saved and hashed while it arrives, compared with the checksum of the instructions, and unpacked by <see cref="SourceArchive"/> into a folder that did not exist.</summary>
public static class SourceFolder
{
    /// <summary>The most it may unpack to (U1): the same default as the Console's.</summary>
    public const long DefaultUnpackedBytes = 1024L * 1024 * 1024;

    /// <summary>
    /// Saves the archive, checks its checksum, and unpacks it into <paramref name="target"/>, which must not exist. On any refusal nothing stays in <paramref name="target"/>.
    /// </summary>
    /// <param name="archive">The archive as the Console sent it.</param>
    /// <param name="expectedSha256">The checksum of the instructions (lower-case hexadecimal digits).</param>
    /// <param name="target">The folder to make.</param>
    /// <param name="unpackedBytes">The limit of the unpacked size.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <param name="entries">The most files and folders.</param>
    /// <exception cref="SourceRefusedException">The checksum differs, or the archive is not a safe one.</exception>
    public static async Task UnpackAsync(Stream archive, string expectedSha256, string target, long unpackedBytes, CancellationToken cancellationToken, int entries = ArchiveLimits.DefaultEntries)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentException.ThrowIfNullOrEmpty(expectedSha256);
        ArgumentException.ThrowIfNullOrEmpty(target);
        var root = Path.GetFullPath(target);
        if (Directory.Exists(root) || File.Exists(root))
        {
            throw new InvalidOperationException("The folder for the source exists already.");
        }

        var parent = Path.GetDirectoryName(root) ?? throw new InvalidOperationException("The folder for the source has no parent.");
        Directory.CreateDirectory(parent);
        var saved = Path.Combine(parent, "." + Guid.NewGuid().ToString("N") + ".tar.gz");
        try
        {
            string actual;
            var file = new FileStream(saved, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous });
            await using (file.ConfigureAwait(false))
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81_920];
                int count;
                while ((count = await archive.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, count);
                    await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                }

                actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            }

            // Compared before anything is unpacked: what is not the archive of the instructions is not read at all.
            if (!CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(actual), System.Text.Encoding.ASCII.GetBytes(expectedSha256.ToLowerInvariant())))
            {
                throw new SourceRefusedException("ChecksumDiffers");
            }

            Directory.CreateDirectory(root);
            try
            {
                var read = new FileStream(saved, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Options = FileOptions.Asynchronous | FileOptions.SequentialScan });
                await using var disposeRead = read.ConfigureAwait(false);
                await foreach (var entry in SourceArchive.ReadAsync(read, new ArchiveLimits(unpackedBytes, entries), cancellationToken).ConfigureAwait(false))
                {
                    // The Mac's tar adds a hidden file "._<name>" (metadata) next to each file. It is no part of the source, and a "._App.csproj" would be a second project to the build.
                    if (entry.Path.Split('/')[^1].StartsWith("._", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    await WriteAsync(root, entry, cancellationToken).ConfigureAwait(false);
                }
            }
            catch
            {
                // Nothing of a refused archive stays.
                Directory.Delete(root, recursive: true);
                throw;
            }
        }
        finally
        {
            File.Delete(saved);
        }
    }

    private static async Task WriteAsync(string root, ArchiveFile entry, CancellationToken cancellationToken)
    {
        // The reader has made the path safe; this is the second check, on the path that is really written.
        var path = Path.GetFullPath(Path.Combine(root, entry.Path.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new SourceRefusedException("UnsafePath", entry.Path);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous });
        await using (file.ConfigureAwait(false))
        {
            await entry.Content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        }
    }
}
