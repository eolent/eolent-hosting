using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Eolent.Kernel.Data;
using EolentHosting.Applications.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace EolentHosting.Applications.Infrastructure;

/// <summary>The tables of releases, deployments and the operator's tasks (ERD).</summary>
public sealed class DeploymentModel : IModuleModel
{
    /// <summary>The table of the tasks.</summary>
    internal const string Tasks = "applications_tasks";

    /// <inheritdoc />
    public void Configure(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        // Both columns, so that a reference never leads to another application's row.
        modelBuilder.Entity<SourceUpload>().HasAlternateKey(static e => new { e.ApplicationId, e.Id });
        modelBuilder.Entity<HostedApplication>().HasOne<Release>().WithMany()
            .HasForeignKey(static e => new { e.Id, e.CurrentReleaseId }).HasPrincipalKey(static e => new { e.ApplicationId, e.Id }).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<Release>(entity =>
        {
            entity.ToTable("applications_releases", static table =>
            {
                table.HasCheckConstraint("CK_applications_releases_State", ApplicationsModel.In(nameof(Release.State), ReleaseStates.All));
                table.HasCheckConstraint("CK_applications_releases_HostImageDigest", $"\"State\" NOT IN ('{ReleaseStates.Built}', '{ReleaseStates.Pruned}') OR \"HostImageDigest\" IS NOT NULL");
                table.HasCheckConstraint("CK_applications_releases_FailureCode", $"(\"State\" = '{ReleaseStates.Failed}') = (\"FailureCode\" IS NOT NULL)");
            });
            entity.HasKey(static e => e.Id);
            entity.HasAlternateKey(static e => new { e.ApplicationId, e.Id });
            entity.Property(static e => e.Id).ValueGeneratedNever();
            entity.Property(static e => e.State).HasMaxLength(10).IsRequired();
            entity.Property(static e => e.WebSettingsDigest).HasMaxLength(64);
            entity.Property(static e => e.HostImageDigest).HasMaxLength(100);
            entity.Property(static e => e.WebImageDigest).HasMaxLength(100);
            entity.Property(static e => e.LatestMigration).HasMaxLength(200);
            entity.Property(static e => e.DifferedFiles).IsRequired();
            entity.Property(static e => e.FailureCode).HasMaxLength(100);
            entity.Property(static e => e.BuildLogTail).HasMaxLength(Release.LogLength);
            entity.HasOne<HostedApplication>().WithMany().HasForeignKey(static e => e.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<SourceUpload>().WithMany().HasForeignKey(static e => new { e.ApplicationId, e.UploadId }).HasPrincipalKey(static e => new { e.ApplicationId, e.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(static e => new { e.TenantId, e.ApplicationId, e.Number }).IsUnique();
        });
        modelBuilder.Entity<Deployment>(entity =>
        {
            entity.ToTable("applications_deployments", static table =>
            {
                table.HasCheckConstraint("CK_applications_deployments_State", ApplicationsModel.In(nameof(Deployment.State), DeploymentStates.All));
                table.HasCheckConstraint("CK_applications_deployments_Reason", ApplicationsModel.In(nameof(Deployment.Reason), DeploymentReasons.All));
                table.HasCheckConstraint("CK_applications_deployments_Step", "\"Step\" IS NULL OR " + ApplicationsModel.In(nameof(Deployment.Step), DeploymentSteps.All));
                table.HasCheckConstraint("CK_applications_deployments_FinishedAt", $"({ApplicationsModel.In(nameof(Deployment.State), DeploymentStates.Final)}) = (\"FinishedAt\" IS NOT NULL)");
                table.HasCheckConstraint("CK_applications_deployments_FailureCode", $"(\"State\" = '{DeploymentStates.Failed}') = (\"FailureCode\" IS NOT NULL)");
                table.HasCheckConstraint("CK_applications_deployments_RestoredPrevious", $"NOT \"RestoredPrevious\" OR \"State\" = '{DeploymentStates.Failed}'");
            });
            entity.HasKey(static e => e.Id);
            entity.Property(static e => e.Id).ValueGeneratedNever();
            entity.Property(static e => e.Reason).HasMaxLength(10).IsRequired();
            entity.Property(static e => e.State).HasMaxLength(10).IsRequired();
            entity.Property(static e => e.Step).HasMaxLength(10);
            entity.Property(static e => e.StepTimes).HasColumnType("jsonb").IsRequired().HasConversion(
                static times => JsonSerializer.Serialize(times, JsonSerializerOptions.Web),
                static text => JsonSerializer.Deserialize<List<StepTime>>(text, JsonSerializerOptions.Web)!,
                new ValueComparer<IReadOnlyList<StepTime>>(static (a, b) => a!.SequenceEqual(b!), static times => times.Count, static times => times));
            entity.Property(static e => e.RequestedBySubject).HasMaxLength(200);
            entity.Property(static e => e.FailureCode).HasMaxLength(100);
            entity.Property(static e => e.LogTail).HasMaxLength(Release.LogLength);
            entity.HasOne<HostedApplication>().WithMany().HasForeignKey(static e => e.ApplicationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Release>().WithMany().HasForeignKey(static e => new { e.ApplicationId, e.ReleaseId }).HasPrincipalKey(static e => new { e.ApplicationId, e.Id }).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Release>().WithMany().HasForeignKey(static e => new { e.ApplicationId, e.PreviousReleaseId }).HasPrincipalKey(static e => new { e.ApplicationId, e.Id }).OnDelete(DeleteBehavior.Restrict);

            // At most one runs and one waits (D2).
            entity.HasIndex(static e => new { e.TenantId, e.ApplicationId }, "IX_applications_deployments_Running").IsUnique().HasFilter($"\"State\" = '{DeploymentStates.Running}'");
            entity.HasIndex(static e => new { e.TenantId, e.ApplicationId }, "IX_applications_deployments_Waiting").IsUnique().HasFilter($"\"State\" = '{DeploymentStates.Waiting}'");
            entity.HasIndex(static e => new { e.TenantId, e.ApplicationId, e.CreatedAt });
        });
        modelBuilder.Entity<OperatorTask>(entity =>
        {
            entity.ToTable(Tasks, static table =>
            {
                table.HasCheckConstraint("CK_applications_tasks_State", ApplicationsModel.In(nameof(OperatorTask.State), TaskStates.All));
                table.HasCheckConstraint("CK_applications_tasks_Claim", $"\"State\" <> '{TaskStates.Running}' OR (\"ClaimToken\" IS NOT NULL AND \"ClaimedAt\" IS NOT NULL AND \"HeartbeatAt\" IS NOT NULL)");
                table.HasCheckConstraint("CK_applications_tasks_FinishedAt", $"({ApplicationsModel.In(nameof(OperatorTask.State), TaskStates.Final)}) = (\"FinishedAt\" IS NOT NULL)");
            });
            entity.HasKey(static e => e.Id);
            entity.Property(static e => e.Id).ValueGeneratedNever();
            entity.Property(static e => e.Server).HasMaxLength(50).IsRequired();
            entity.Property(static e => e.Kind).HasMaxLength(50).IsRequired();
            entity.Property(static e => e.State).HasMaxLength(10).IsRequired();
            entity.Property(static e => e.FailureCode).HasMaxLength(100);
            entity.HasOne<HostedApplication>().WithMany().HasForeignKey(static e => e.ApplicationId).OnDelete(DeleteBehavior.Restrict);

            // The database clears it, because finished tasks are deleted in one statement, the required one often before the one that needed it.
            entity.HasOne<OperatorTask>().WithMany().HasForeignKey(static e => e.RequiresTaskId).OnDelete(DeleteBehavior.SetNull);

            // At most one runs per application (T2).
            entity.HasIndex(static e => new { e.TenantId, e.ApplicationId }, "IX_applications_tasks_Running").IsUnique().HasFilter($"\"State\" = '{TaskStates.Running}'");
            entity.HasIndex(static e => new { e.TenantId, e.ApplicationId, e.CreatedAt });

            // Without the tenant, because a claim has none.
            entity.HasIndex(static e => new { e.Server, e.State, e.CreatedAt });
        });
    }
}
