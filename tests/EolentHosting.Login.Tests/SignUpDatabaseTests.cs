using System;
using System.Linq;
using System.Threading.Tasks;
using EolentHosting.Login.SignUp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EolentHosting.Login.Tests;

/// <summary>The facts and the records in a real PostgreSQL database, after the migrations.</summary>
[Collection("login-postgres")]
public sealed class SignUpDatabaseTests(LoginPostgres postgres)
{
    [Fact]
    public async Task The_facts_of_an_account_are_kept_and_read_back()
    {
        await using var provider = await postgres.MigratedAsync("signup_facts");
        var store = provider.GetRequiredService<ISignUpStore>();
        var at = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

        await store.SaveAsync(new SignUpRecord { UserId = "u1", Email = "eva@example.test", Name = "Eva", Organisation = null, Country = "CZ", SignUpIp = "203.0.113.7", IpCountry = "DE", CreatedAt = at }, default);

        var found = await store.FindAsync("u1", default);
        Assert.NotNull(found);
        Assert.Equal(("Eva", null, "CZ", "DE", at), (found.Name, found.Organisation, found.Country, found.IpCountry, found.CreatedAt));
        Assert.Null(await store.FindAsync("nobody", default));
    }

    [Fact]
    public async Task A_record_is_appended_with_its_details()
    {
        await using var provider = await postgres.MigratedAsync("signup_records");
        var log = provider.GetRequiredService<IComplianceLog>();

        await log.AppendAsync("signup", "u1", new { Country = "CZ" }, default);

        await using var scope = provider.CreateAsyncScope();
        var entry = (await scope.ServiceProvider.GetRequiredService<LoginContext>().Records.ToListAsync()).Single();
        Assert.Equal(("signup", "u1"), (entry.Kind, entry.UserId));
        Assert.Contains("CZ", entry.Json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_record_cannot_be_changed_or_deleted_even_by_the_page_itself()
    {
        await using var provider = await postgres.MigratedAsync("signup_append_only");
        await provider.GetRequiredService<IComplianceLog>().AppendAsync("signup", "u1", new { Country = "CZ" }, default);

        await using var scope = provider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LoginContext>();
        var update = await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlRawAsync("UPDATE compliance_records SET \"Kind\" = 'x'"));
        Assert.Contains("append-only", update.ToString(), StringComparison.Ordinal);
        var delete = await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlRawAsync("DELETE FROM compliance_records"));
        Assert.Contains("append-only", delete.ToString(), StringComparison.Ordinal);
        var truncate = await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlRawAsync("TRUNCATE compliance_records"));
        Assert.Contains("append-only", truncate.ToString(), StringComparison.Ordinal);
        Assert.Single(await context.Records.ToListAsync());
    }
}
