using System;
using System.Linq;
using System.Threading.Tasks;
using EolentHosting.Login.SignUp;
using EolentHosting.Login.SignUp.Screening;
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

    [Fact]
    public async Task A_hold_is_set_listed_and_the_latest_record_of_a_kind_is_found()
    {
        await using var provider = await postgres.MigratedAsync("signup_hold");
        var store = provider.GetRequiredService<ISignUpStore>();
        var log = provider.GetRequiredService<IComplianceLog>();
        var at = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        await store.SaveAsync(new SignUpRecord { UserId = "u1", Email = "a@example.test", Name = "A", Country = "CN", SignUpIp = "203.0.113.7", CreatedAt = at }, default);

        Assert.Equal(HoldKind.None, (await store.ListAsync(default)).Single().Hold);
        Assert.True(await store.SetHoldAsync("u1", HoldKind.Full, "blocked_country", at, default));
        Assert.False(await store.SetHoldAsync("nobody", HoldKind.Full, "x", at, default));
        var held = (await store.ListAsync(default)).Single();
        Assert.Equal((HoldKind.Full, "blocked_country", (DateTimeOffset?)at), (held.Hold, held.HoldReason, held.HoldAt));

        await log.AppendAsync("blocked_list_applied", null, new { version = "one" }, default);
        await Task.Delay(20);
        await log.AppendAsync("blocked_list_applied", null, new { version = "two" }, default);
        Assert.Contains("two", (await log.LatestAsync("blocked_list_applied", default))!.Json, StringComparison.Ordinal);
        Assert.Null(await log.LatestAsync("nothing", default));
    }

    [Fact]
    public async Task A_case_is_kept_once_per_account_and_entry_and_a_decision_is_not_reopened()
    {
        await using var provider = await postgres.MigratedAsync("screening_cases");
        var cases = provider.GetRequiredService<IScreeningCases>();
        var at = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        ScreeningCase Make() => new() { Id = Guid.NewGuid(), UserId = "u1", Subject = "person", Name = "A", Country = "CZ", Stage = "recheck", List = "Uk", EntryId = "RUS1", MatchedName = "A", Score = 1, Exact = true, ListsVersion = "v1", CreatedAt = at };
        var first = Make();

        Assert.True(await cases.AddAsync(first, default));
        Assert.False(await cases.AddAsync(Make(), default));
        Assert.True(await cases.ExistsAsync("u1", "Uk", "RUS1", default));
        Assert.True(await cases.DecideAsync(first.Id, CaseStatus.Cleared, "David", "other person", at, default));
        Assert.False(await cases.DecideAsync(first.Id, CaseStatus.Confirmed, "David", null, at, default));
        Assert.False(await cases.AddAsync(Make(), default));
        var kept = Assert.Single(await cases.ListAsync("u1", default));
        Assert.Equal((CaseStatus.Cleared, "David"), (kept.Status, kept.DecidedBy));
    }
}
