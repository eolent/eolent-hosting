using System.Collections.Generic;
using Eolent.Kernel.Data;
using Eolent.Kernel.Modules;
using Eolent.Kernel.Tenants;
using EolentHosting.Login.SignUp;
using EolentHosting.Login.SignUp.Screening;
using Microsoft.EntityFrameworkCore;

namespace EolentHosting.Login;

/// <summary>The page's database: what the modules it installs keep (the mail queue, the settings, the job runs), and the sign-up gate's own tables: the facts of each account and the append-only records.</summary>
internal sealed class LoginContext(DbContextOptions<LoginContext> options, ITenantContext tenant, IModuleCatalog catalog, IEnumerable<IModuleModel> models)
    : EolentDbContext(options, tenant, catalog, models)
{
    public DbSet<SignUpRecord> SignUps => Set<SignUpRecord>();

    public DbSet<ComplianceRecord> Records => Set<ComplianceRecord>();

    public DbSet<ScreeningCase> Cases => Set<ScreeningCase>();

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
        modelBuilder.Entity<ScreeningCase>(e =>
        {
            e.ToTable("screening_cases");
            e.HasKey(c => c.Id);
            e.Property(c => c.UserId).HasMaxLength(200);
            e.Property(c => c.Subject).HasMaxLength(20);
            e.Property(c => c.Name).HasMaxLength(SignUpFactsParser.MaxLength);
            e.Property(c => c.Country).HasMaxLength(2);
            e.Property(c => c.Stage).HasMaxLength(10);
            e.Property(c => c.List).HasMaxLength(10);
            e.Property(c => c.EntryId).HasMaxLength(100);
            e.Property(c => c.MatchedName).HasMaxLength(500);
            e.Property(c => c.ListedCountries).HasMaxLength(500);
            e.Property(c => c.BirthDates).HasMaxLength(500);
            e.Property(c => c.ListsVersion).HasMaxLength(40);
            e.Property(c => c.Status).HasConversion<string>().HasMaxLength(10);
            e.Property(c => c.DecidedBy).HasMaxLength(200);
            e.Property(c => c.Note).HasMaxLength(2000);
            e.HasIndex(c => new { c.UserId, c.List, c.EntryId }).IsUnique();
            e.HasIndex(c => c.Status);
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
