using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Authorization;
using Eolent.Kernel.Errors;
using Eolent.Kernel.Identifiers;
using Eolent.Kernel.Persistence;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Uploads;

/// <summary>An archive that has been received completely and is not accepted yet. Disposing it deletes the file unless it was kept.</summary>
public interface IReceivedFile : IAsyncDisposable
{
    /// <summary>The size.</summary>
    long Bytes { get; }

    /// <summary>SHA-256 in lower-case hexadecimal digits.</summary>
    string Sha256 { get; }

    /// <summary>Opens it for reading.</summary>
    Stream Open();

    /// <summary>Moves it to its place as the file of an upload, replacing nothing that differs.</summary>
    void KeepAs(Guid uploadId);
}

/// <summary>Where the archives are kept: the Console's storage, outside the database.</summary>
public interface IUploadFiles
{
    /// <summary>Receives a body. It throws the refusal as soon as there are more bytes than allowed, or when the disk would become too full.</summary>
    Task<IReceivedFile> ReceiveAsync(Stream body, long maxBytes, CancellationToken cancellationToken);

    /// <summary>Whether the file of an upload is there.</summary>
    bool Exists(Guid uploadId);

    /// <summary>Deletes the file of an upload; without one it does nothing.</summary>
    void Delete(Guid uploadId);

    /// <summary>Opens the file of an upload for reading, for the operator (T9, T11). It throws when the file is not there.</summary>
    Stream OpenRead(Guid uploadId);

    /// <summary>The uploads that have a file older than this.</summary>
    IReadOnlyList<Guid> OlderThan(DateTimeOffset before);
}

/// <summary>The rows of the uploads.</summary>
public interface ISourceUploadStore
{
    /// <summary>One upload of an application, or null.</summary>
    Task<SourceUpload?> GetAsync(Guid applicationId, Guid id, CancellationToken cancellationToken);

    /// <summary>The upload with this content whose file was not deleted, or null.</summary>
    Task<SourceUpload?> FindAsync(Guid applicationId, string sha256, CancellationToken cancellationToken);

    /// <summary>Starts tracking a new row.</summary>
    void Add(SourceUpload upload);
}

/// <summary>How many uploads are received at once (U8). One for the whole process.</summary>
public sealed class UploadSlots : IDisposable
{
    /// <summary>The most at once.</summary>
    public const int Count = 4;

    private readonly SemaphoreSlim _free = new(Count, Count);

    /// <summary>Takes a slot until the returned object is disposed, or refuses. It does not wait: the caller would hold a connection for nothing.</summary>
    public IDisposable Take() => _free.Wait(0) ? new Slot(_free) : throw EolentException.Of(UploadErrors.Busy, 429);

    /// <inheritdoc />
    public void Dispose() => _free.Dispose();

    private sealed class Slot(SemaphoreSlim free) : IDisposable
    {
        private int _returned;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _returned, 1) == 0)
            {
                free.Release();
            }
        }
    }
}

/// <summary>Receives an archive, checks it and keeps it (U1 to U5, U7, U8).</summary>
public sealed class UploadService(ISourceUploadStore uploads, IUploadFiles files, UploadSlots slots, InstallationSettings settings, IUnitOfWork unit, ICallerAccessor callers, IIdGenerator ids, TimeProvider time)
{
    /// <summary>How long one upload may take.</summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromMinutes(30);

    /// <summary>The upload, and whether it is new: the same content is kept once (U5).</summary>
    public async Task<(SourceUpload Upload, bool Created)> ReceiveAsync(HostedApplication application, Stream body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(application);
        ArgumentNullException.ThrowIfNull(body);
        HostedApplicationService.ThrowIfRemoved(application);
        using var slot = slots.Take();
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limited.CancelAfter(TimeLimit);
        try
        {
            await using var received = await files.ReceiveAsync(body, await settings.MaxUploadBytesAsync(limited.Token).ConfigureAwait(false), limited.Token).ConfigureAwait(false);

            // Known content passed these checks before, but a setting or the supported version may have changed since: it is checked again.
            SourceDescription description;
            var archive = received.Open();
            await using (archive.ConfigureAwait(false))
            {
                description = await UploadCheck.RunAsync(archive, new ArchiveLimits(await settings.MaxUnpackedBytesAsync(limited.Token).ConfigureAwait(false)), limited.Token).ConfigureAwait(false);
            }

            return await KeepAsync(application, received, description, limited.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw EolentException.Of(UploadErrors.Busy, 429);
        }
    }

    private async Task<(SourceUpload Upload, bool Created)> KeepAsync(HostedApplication application, IReceivedFile received, SourceDescription description, CancellationToken cancellationToken)
    {
        if (await uploads.FindAsync(application.Id, received.Sha256, cancellationToken).ConfigureAwait(false) is { } known)
        {
            return (Repaired(known, received), false);
        }

        var upload = new SourceUpload
        {
            Id = ids.NewId(),
            ApplicationId = application.Id,
            Sha256 = received.Sha256,
            Bytes = received.Bytes,
            EolentVersion = description.EolentVersion,
            HasWeb = description.HasWeb,
            UnusedFiles = description.UnusedFiles,
            RequestedBySubject = callers.Current?.Id.ToString(),
            CreatedAt = time.GetUtcNow(),
        };

        // The file first: a crash in between leaves a file nobody knows, never an upload without its file.
        received.KeepAs(upload.Id);
        uploads.Add(upload);
        try
        {
            // Not cancelled half way: then nobody would know whether the row is there.
            await unit.CommitAsync(CancellationToken.None).ConfigureAwait(false);
            return (upload, true);
        }
        catch (UniqueViolationException)
        {
            // The same content came twice at once, and the other request was first.
            files.Delete(upload.Id);
            return (await uploads.FindAsync(application.Id, upload.Sha256, cancellationToken).ConfigureAwait(false) ?? throw EolentException.NotFound(), false);
        }
        catch
        {
            await DeleteUnlessSavedAsync(upload).ConfigureAwait(false);
            throw;
        }
    }

    // A commit can fail after the database has done it (the connection broke before the answer). So the file goes only when the database says that there is no row; when it cannot say, the file stays and the daily clean-up deletes it.
    private async Task DeleteUnlessSavedAsync(SourceUpload upload)
    {
        try
        {
            if (await uploads.GetAsync(upload.ApplicationId, upload.Id, CancellationToken.None).ConfigureAwait(false) is null)
            {
                files.Delete(upload.Id);
            }
        }
#pragma warning disable CA1031 // The caller throws the failure of the commit; this one would hide it.
        catch (Exception)
#pragma warning restore CA1031
        {
        }
    }

    // A storage that lost the file gets it back from the same content.
    private SourceUpload Repaired(SourceUpload known, IReceivedFile received)
    {
        if (!files.Exists(known.Id))
        {
            received.KeepAs(known.Id);
        }

        return known;
    }
}
