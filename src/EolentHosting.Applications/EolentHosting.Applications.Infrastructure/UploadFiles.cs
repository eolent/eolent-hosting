using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Errors;
using EolentHosting.Applications.Application.Uploads;
using Microsoft.Extensions.Configuration;

namespace EolentHosting.Applications.Infrastructure;

/// <summary>The archives in a folder (<c>Applications:UploadsPath</c>): <c>incoming/</c> while they arrive, then <c>&lt;upload id&gt;.tar.gz</c>. No name from outside becomes part of a path.</summary>
public sealed class FolderUploadFiles(IConfiguration configuration) : IUploadFiles
{
    /// <summary>The name of the configuration value.</summary>
    public const string PathKey = "Applications:UploadsPath";

    /// <summary>What stays free on the disk (U8).</summary>
    public const long KeptFreeBytes = 1024L * 1024 * 1024;

    private const string Extension = ".tar.gz";

    private const int CheckEvery = 16 * 1024 * 1024;

    private static readonly TimeSpan Abandoned = UploadService.TimeLimit * 2;

    private string Root => configuration[PathKey] is { Length: > 0 } path ? Path.GetFullPath(path)
        : throw new InvalidOperationException($"Set {PathKey} to the folder for uploaded source archives (a volume of its own in a deployment).");

    private string Incoming => Path.Combine(Root, "incoming");

    /// <inheritdoc />
    public async Task<IReceivedFile> ReceiveAsync(Stream body, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        Directory.CreateDirectory(Incoming);
        DeleteAbandoned();
        var path = Path.Combine(Incoming, Guid.NewGuid().ToString("N"));
        var buffer = ArrayPool<byte>.Shared.Rent(81_920);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long bytes = 0, checkedAt = -CheckEvery;
            var file = new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous });
            await using (file.ConfigureAwait(false))
            {
                int count;
                while ((count = await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    bytes += count;
                    if (bytes > maxBytes)
                    {
                        throw UploadErrors.Refused(UploadErrors.TooLarge, ("maxMegabytes", maxBytes / (1024 * 1024)));
                    }

                    if (bytes - checkedAt >= CheckEvery)
                    {
                        checkedAt = bytes;
                        if (new DriveInfo(Root).AvailableFreeSpace < KeptFreeBytes + CheckEvery)
                        {
                            throw EolentException.Of(UploadErrors.StorageFull, 503);
                        }
                    }

                    hash.AppendData(buffer, 0, count);
                    await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                }

                // On the disk before the row says that it is there.
                file.Flush(flushToDisk: true);
            }

            return new Received(this, path, bytes, Convert.ToHexStringLower(hash.GetHashAndReset()));
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <inheritdoc />
    public Stream OpenRead(Guid uploadId) => new FileStream(Of(uploadId), new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Options = FileOptions.Asynchronous | FileOptions.SequentialScan });

    /// <inheritdoc />
    public bool Exists(Guid uploadId) => File.Exists(Of(uploadId));

    /// <inheritdoc />
    public void Delete(Guid uploadId) => File.Delete(Of(uploadId));

    /// <inheritdoc />
    public IReadOnlyList<Guid> OlderThan(DateTimeOffset before)
    {
        var folder = new DirectoryInfo(Root);
        return !folder.Exists ? [] : [.. folder.EnumerateFiles("*" + Extension)
            .Where(f => f.LastWriteTimeUtc < before.UtcDateTime)
            .Select(static f => Guid.TryParseExact(f.Name[..^Extension.Length], "N", out var id) ? id : Guid.Empty)
            .Where(static id => id != Guid.Empty)];
    }

    private string Of(Guid uploadId) => Path.Combine(Root, uploadId.ToString("N") + Extension);

    // What a crash left. No request is this old (UploadService.TimeLimit).
    private void DeleteAbandoned()
    {
        foreach (var file in new DirectoryInfo(Incoming).EnumerateFiles())
        {
            if (DateTime.UtcNow - file.LastWriteTimeUtc > Abandoned)
            {
                file.Delete();
            }
        }
    }

    private sealed class Received(FolderUploadFiles files, string path, long bytes, string sha256) : IReceivedFile
    {
        public long Bytes => bytes;

        public string Sha256 => sha256;

        public Stream Open() => new FileStream(path, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Options = FileOptions.Asynchronous | FileOptions.SequentialScan });

        public void KeepAs(Guid uploadId) => File.Move(path, files.Of(uploadId), overwrite: true);

        public ValueTask DisposeAsync()
        {
            // Gone already when it was kept.
            File.Delete(path);
            return ValueTask.CompletedTask;
        }
    }
}
