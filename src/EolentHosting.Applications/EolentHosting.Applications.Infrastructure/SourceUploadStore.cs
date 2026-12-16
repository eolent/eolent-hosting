using System;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Data;
using EolentHosting.Applications.Application.Uploads;
using EolentHosting.Applications.Domain;
using Microsoft.EntityFrameworkCore;

namespace EolentHosting.Applications.Infrastructure;

/// <summary>The rows of the uploads, through the application's context and its tenant filter.</summary>
public sealed class EfSourceUploadStore(EolentDbContext context) : ISourceUploadStore
{
    /// <inheritdoc />
    public Task<SourceUpload?> GetAsync(Guid applicationId, Guid id, CancellationToken cancellationToken)
        => context.Set<SourceUpload>().AsNoTracking().SingleOrDefaultAsync(e => e.ApplicationId == applicationId && e.Id == id, cancellationToken);

    /// <inheritdoc />
    public Task<SourceUpload?> FindAsync(Guid applicationId, string sha256, CancellationToken cancellationToken)
        => context.Set<SourceUpload>().AsNoTracking().SingleOrDefaultAsync(e => e.ApplicationId == applicationId && e.Sha256 == sha256 && e.DeletedAt == null, cancellationToken);

    /// <inheritdoc />
    public void Add(SourceUpload upload) => context.Add(upload);
}
