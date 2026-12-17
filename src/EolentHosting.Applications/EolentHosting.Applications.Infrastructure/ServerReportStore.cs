using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Data;
using EolentHosting.Applications.Application.Tasks;
using EolentHosting.Applications.Domain;
using Microsoft.EntityFrameworkCore;

namespace EolentHosting.Applications.Infrastructure;

/// <summary>The row of a server's report, through the application's context and its tenant filter.</summary>
public sealed class EfServerReportStore(EolentDbContext context) : IServerReportStore
{
    /// <inheritdoc />
    public Task<ServerReport?> FindAsync(string server, CancellationToken cancellationToken)
        => context.Set<ServerReport>().SingleOrDefaultAsync(e => e.Server == server, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ServerReport>> ListAsync(CancellationToken cancellationToken)
        => await context.Set<ServerReport>().AsNoTracking().OrderBy(static e => e.Server).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public void Add(ServerReport report) => context.Add(report);
}
