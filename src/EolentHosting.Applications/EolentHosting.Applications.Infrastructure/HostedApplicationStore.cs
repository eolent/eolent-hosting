using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Data;
using EolentHosting.Applications.Application;
using EolentHosting.Applications.Domain;
using Microsoft.EntityFrameworkCore;

namespace EolentHosting.Applications.Infrastructure;

/// <summary>The tables of the module (ERD). The application's migrations create them from the combined model. The filter of an index is PostgreSQL's: this product runs on no other database.</summary>
public sealed class ApplicationsModel : IModuleModel
{
    /// <inheritdoc />
    public void Configure(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<HostedApplication>(entity =>
        {
            entity.ToTable("applications_applications", static table =>
            {
                table.HasCheckConstraint("CK_applications_applications_TenancyMode", In(nameof(HostedApplication.TenancyMode), TenancyModes.All));
                table.HasCheckConstraint("CK_applications_applications_SignInMode", In(nameof(HostedApplication.SignInMode), SignInModes.All));
                table.HasCheckConstraint("CK_applications_applications_Egress", In(nameof(HostedApplication.Egress), EgressModes.All));
                table.HasCheckConstraint("CK_applications_applications_WantedState", In(nameof(HostedApplication.WantedState), WantedStates.All));
                table.HasCheckConstraint("CK_applications_applications_ObservedState", In(nameof(HostedApplication.ObservedState), ObservedStates.All));
                table.HasCheckConstraint("CK_applications_applications_MemoryMegabytes", $"\"MemoryMegabytes\" BETWEEN {HostedApplication.MinMemoryMegabytes} AND {HostedApplication.MaxMemoryMegabytes}");
                table.HasCheckConstraint("CK_applications_applications_DatabaseMegabytes", $"\"DatabaseMegabytes\" BETWEEN {HostedApplication.MinDatabaseMegabytes} AND {HostedApplication.MaxDatabaseMegabytes}");
                table.HasCheckConstraint("CK_applications_applications_RemovedAt", $"\"RemovedAt\" IS NULL OR \"WantedState\" = '{WantedStates.Removed}'");
            });
            entity.HasKey(static e => e.Id);
            entity.Property(static e => e.Id).ValueGeneratedNever();
            entity.Property(static e => e.Name).HasMaxLength(CreateHostedApplicationValidator.NameLength).IsRequired();
            entity.Property(static e => e.Slug).HasMaxLength(ShortNames.MaxLength).IsRequired();
            entity.Property(static e => e.Server).HasMaxLength(50).IsRequired();
            entity.Property(static e => e.TenancyMode).HasMaxLength(10).IsRequired();
            entity.Property(static e => e.SignInMode).HasMaxLength(10).IsRequired();
            entity.Property(static e => e.SignInProjectId).HasMaxLength(40);
            entity.Property(static e => e.SignInClientId).HasMaxLength(40);
            entity.Property(static e => e.Egress).HasMaxLength(10).IsRequired().HasDefaultValue(EgressModes.Open);
            entity.Property(static e => e.WantedState).HasMaxLength(10).IsRequired();
            entity.Property(static e => e.ObservedState).HasMaxLength(10).IsRequired();
            entity.HasIndex(static e => new { e.TenantId, e.Slug }).IsUnique().HasFilter("\"RemovedAt\" IS NULL");
            // The short name is also the address, the container and the database login of the application: with many tenants it is unique across all of them (a second tenant's "shop" is refused as taken).
            entity.HasIndex(static e => e.Slug, "IX_applications_applications_Slug_Global").IsUnique().HasFilter("\"RemovedAt\" IS NULL");
            entity.HasIndex(static e => new { e.TenantId, e.CreatedAt });
        });
        modelBuilder.Entity<ServerReport>(entity =>
        {
            entity.ToTable("applications_server_reports", static table =>
            {
                table.HasCheckConstraint("CK_applications_server_reports_Memory", "\"MemoryTotalBytes\" >= 0 AND \"MemoryFreeBytes\" BETWEEN 0 AND \"MemoryTotalBytes\" AND \"LimitsMegabytes\" >= 0");
            });
            entity.HasKey(static e => e.Id);
            entity.Property(static e => e.Id).ValueGeneratedNever();
            entity.Property(static e => e.Server).HasMaxLength(50).IsRequired();
            entity.HasIndex(static e => new { e.TenantId, e.Server }).IsUnique();
        });
        modelBuilder.Entity<ApplicationSetting>(entity =>
        {
            entity.ToTable("applications_settings");
            entity.HasKey(static e => e.Id);
            entity.Property(static e => e.Id).ValueGeneratedNever();
            entity.Property(static e => e.Name).HasMaxLength(ValueNames.MaxLength).IsRequired();
            entity.Property(static e => e.Value).HasMaxLength(ValueNames.MaxValueLength).IsRequired();
            entity.HasOne<HostedApplication>().WithMany().HasForeignKey(static e => e.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(static e => new { e.TenantId, e.ApplicationId, e.Name }).IsUnique();
        });
        modelBuilder.Entity<ApplicationSecret>(entity =>
        {
            entity.ToTable(ApplicationSecrets.Table);
            entity.HasKey(static e => e.Id);
            entity.Property(static e => e.Id).ValueGeneratedNever();
            entity.Property(static e => e.Name).HasMaxLength(ValueNames.MaxLength).IsRequired();
            // No length: the protected text is longer than the value, and how much depends on the key ring.
            entity.Property(static e => e.ValueSecret).IsRequired();
            entity.HasOne<HostedApplication>().WithMany().HasForeignKey(static e => e.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(static e => new { e.TenantId, e.ApplicationId, e.Name }).IsUnique();
        });
        modelBuilder.Entity<ApplicationDomain>(entity =>
        {
            entity.ToTable("applications_domains", static table =>
            {
                table.HasCheckConstraint("CK_applications_domains_State", In(nameof(ApplicationDomain.State), DomainStates.All));
                table.HasCheckConstraint("CK_applications_domains_IsPrimary", "\"IsPrimary\" IS NULL OR \"IsPrimary\"");
            });
            entity.HasKey(static e => e.Id);
            entity.Property(static e => e.Id).ValueGeneratedNever();
            entity.Property(static e => e.HostName).HasMaxLength(HostNames.MaxLength).IsRequired();
            entity.Property(static e => e.State).HasMaxLength(10).IsRequired();
            entity.Property(static e => e.CheckNote).HasMaxLength(300);
            entity.HasOne<HostedApplication>().WithMany().HasForeignKey(static e => e.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(static e => new { e.TenantId, e.HostName }).IsUnique();
            // Nulls count as different, so any number of domains is not the primary one.
            entity.HasIndex(static e => new { e.TenantId, e.ApplicationId, e.IsPrimary }).IsUnique();
        });
        modelBuilder.Entity<SourceUpload>(entity =>
        {
            entity.ToTable("applications_uploads", static table => table.HasCheckConstraint("CK_applications_uploads_Bytes", "\"Bytes\" > 0"));
            entity.HasKey(static e => e.Id);
            entity.Property(static e => e.Id).ValueGeneratedNever();
            entity.Property(static e => e.Sha256).HasMaxLength(64).IsRequired();
            entity.Property(static e => e.EolentVersion).HasMaxLength(50).IsRequired();
            entity.Property(static e => e.UnusedFiles).IsRequired();
            entity.Property(static e => e.RequestedBySubject).HasMaxLength(200);
            entity.HasOne<HostedApplication>().WithMany().HasForeignKey(static e => e.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(static e => new { e.TenantId, e.ApplicationId, e.Sha256 }).IsUnique().HasFilter("\"DeletedAt\" IS NULL");
        });
    }

    internal static string In(string column, string[] values) => $"\"{column}\" IN ({string.Join(", ", values.Select(static v => $"'{v}'"))})";
}

/// <summary>Reads and adds rows through the application's context: the tenant filter of the data layer decides what exists.</summary>
public sealed class EfHostedApplicationStore(EolentDbContext context) : IHostedApplicationStore, IApplicationPartsStore
{
    /// <inheritdoc />
    public Task<HostedApplication?> GetAsync(Guid id, CancellationToken cancellationToken)
        => context.Set<HostedApplication>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<HostedApplication>> GetManyAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var wanted = ids.ToList();
        return await context.Set<HostedApplication>().AsNoTracking().Where(e => wanted.Contains(e.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HostedApplication>> RunningAsync(CancellationToken cancellationToken)
        => await context.Set<HostedApplication>().AsNoTracking().Where(static e => e.RemovedAt == null && e.WantedState == WantedStates.Running).OrderBy(static e => e.Slug).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<HostedApplication>> WithSignInClientsAsync(CancellationToken cancellationToken)
        => await context.Set<HostedApplication>().AsNoTracking().Where(static e => e.RemovedAt == null && e.SignInProjectId != null && e.SignInClientId != null).OrderBy(static e => e.Slug).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<HostedApplication>> RemovedWithClientsAsync(CancellationToken cancellationToken)
        => await context.Set<HostedApplication>().Where(static e => e.RemovedAt != null && e.SignInProjectId != null && e.SignInClientDeletedAt == null).OrderBy(static e => e.RemovedAt).Take(50).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<SignInRecord>> SignInRecordsAsync(CancellationToken cancellationToken)
        => [.. (await context.SignInRecordsAsync(cancellationToken).ConfigureAwait(false)).Select(static r => new SignInRecord(r.Id, r.ProjectId, r.Removed, r.ClientDeleted))];

    /// <inheritdoc />
    public async Task<IReadOnlyList<RoutedApplication>> RoutedAsync(CancellationToken cancellationToken)
    {
        var rows = await context.RoutedApplicationsAsync(cancellationToken).ConfigureAwait(false);
        var domains = (rows.Count == 0 ? [] : await context.ActiveDomainsAsync([.. rows.Select(static r => r.Id)], cancellationToken).ConfigureAwait(false)).ToLookup(static d => d.ApplicationId);
        return [.. rows.Select(r => new RoutedApplication(r.Slug, r.Web, [.. domains[r.Id].Select(static d => new RoutedDomain(d.HostName, d.IsPrimary))]))];
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HostedApplication>> BySlugsAsync(IReadOnlyCollection<string> slugs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(slugs);
        var wanted = slugs.ToList();
        return await context.Set<HostedApplication>().Where(e => e.RemovedAt == null && wanted.Contains(e.Slug)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HostedApplication>> SearchAsync(string text, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        var needle = text.ToLowerInvariant();
        // EF Core translates neither a culture nor a StringComparison; ToLower() becomes lower() on the column. The short name is in lower case already.
#pragma warning disable CA1304, CA1311, CA1862
        return await context.Set<HostedApplication>().AsNoTracking()
            .Where(e => e.Name.ToLower().Contains(needle) || e.Slug.Contains(needle))
            .OrderBy(static e => e.Name).ThenBy(static e => e.Id)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
#pragma warning restore CA1304, CA1311, CA1862
    }

    /// <inheritdoc />
    public Task<ListPage<HostedApplication>> ListAsync(int limit, ListPosition? after, CancellationToken cancellationToken)
        => context.Set<HostedApplication>().PageAsync(static e => new ListPosition(e.CreatedAt, e.Id), limit, after, cancellationToken);

    /// <inheritdoc />
    public Task<int> CountAsync(CancellationToken cancellationToken) => context.Set<HostedApplication>().CountAsync(cancellationToken);

    /// <inheritdoc />
    public void Add(HostedApplication entity) => context.Add(entity);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApplicationSetting>> SettingsAsync(Guid applicationId, CancellationToken cancellationToken)
        => await context.Set<ApplicationSetting>().Where(e => e.ApplicationId == applicationId).OrderBy(static e => e.Name).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApplicationSecret>> SecretsAsync(Guid applicationId, CancellationToken cancellationToken)
        => await context.Set<ApplicationSecret>().Where(e => e.ApplicationId == applicationId).OrderBy(static e => e.Name).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApplicationDomain>> DomainsOfAsync(IReadOnlyCollection<Guid> applicationIds, CancellationToken cancellationToken)
    {
        var wanted = applicationIds.Distinct().ToList();
        return await context.Set<ApplicationDomain>().AsNoTracking().Where(e => wanted.Contains(e.ApplicationId)).OrderBy(static e => e.HostName).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> WithPendingDomainsAsync(DateTimeOffset now, CancellationToken cancellationToken)
        => await context.Set<ApplicationDomain>().AsNoTracking().Where(e => e.State == DomainStates.Pending && (e.ChecksEndAt == null || e.ChecksEndAt > now)).Select(static e => e.ApplicationId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApplicationDomain>> DomainsAsync(Guid applicationId, CancellationToken cancellationToken)
        => await context.Set<ApplicationDomain>().Where(e => e.ApplicationId == applicationId).OrderBy(static e => e.HostName).ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    void IApplicationPartsStore.Add(object part) => context.Add(part);

    /// <inheritdoc />
    public void Remove(object part) => context.Remove(part);
}
