using System.Collections.Generic;
using Eolent.Kernel.Data;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Tenants;
using EolentHosting.Login.SignUp;
using Microsoft.EntityFrameworkCore;

namespace EolentHosting.Login;

/// <summary>The page's database: what the modules it installs keep (the mail queue, the settings, the job runs), and the sign-up gate's own tables: the facts of each account and the append-only records.</summary>
internal sealed class LoginContext(DbContextOptions<LoginContext> options, ITenantContext tenant, IModuleCatalog catalog, IEnumerable<IModuleModel> models)
    : EolentDbContext(options, tenant, catalog, models)
{
    public DbSet<SignUpRecord> SignUps => Set<SignUpRecord>();

    public DbSet<ComplianceRecord> Records => Set<ComplianceRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<SignUpRecord>(e =>
        {
            e.ToTable("signup_records");
            e.HasKey(r => r.UserId);
            e.Property(r => r.UserId).HasMaxLength(200);
            e.Property(r => r.Email).HasMaxLength(254);
            e.Property(r => r.Name).HasMaxLength(SignUpFactsParser.MaxLength);
            e.Property(r => r.Organisation).HasMaxLength(SignUpFactsParser.MaxLength);
            e.Property(r => r.Country).HasMaxLength(2);
            e.Property(r => r.Region).HasMaxLength(20);
            e.Property(r => r.SignUpIp).HasMaxLength(64);
            e.Property(r => r.IpCountry).HasMaxLength(2);
            e.Property(r => r.TermsVersion).HasMaxLength(80);
            e.Property(r => r.StatementsVersion).HasMaxLength(80);
            e.Property(r => r.Hold).HasConversion<string>().HasMaxLength(20);
            e.Property(r => r.HoldReason).HasMaxLength(40);
        });
        modelBuilder.Entity<ComplianceRecord>(e =>
        {
            e.ToTable("compliance_records");
            e.HasKey(r => r.Id);
            e.Property(r => r.UserId).HasMaxLength(200);
            e.Property(r => r.Kind).HasMaxLength(40);
            e.HasIndex(r => new { r.UserId, r.At });
        });
    }
}
