using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EolentHosting.Login.SignIn;
using Microsoft.Extensions.Logging;

namespace EolentHosting.Login.SignUp.Screening;

/// <summary>What was decided about a case.</summary>
public enum Decision
{
    /// <summary>Not the listed party.</summary>
    Clear,

    /// <summary>The listed party.</summary>
    Confirm,
}

/// <summary>
/// Screens the names of accounts against the three lists. At sign-up a possible match holds the new account fully at once (it has no applications), on a recheck an exact match holds fully and a possible match only blocks new deployments;
/// a person decides every case and an undecided case never turns into anything by itself. A decision about an account and a list entry is not reopened. No name goes to a log or a counter: the cases and the records hold them.
/// </summary>
public sealed partial class ScreeningService(ISignUpStore store, IComplianceLog log, IScreeningCases cases, IScreeningLists lists, LoginMetrics metrics, TimeProvider time, ILogger<ScreeningService> logger)
{
    private const string RecheckKind = "screening_lists_applied";

    /// <summary>The loaded lists, or null (not loaded, not plausible or stale): sign-up is then closed.</summary>
    public LoadedLists? Lists => lists.Current;

    /// <summary>Screens a new account (just saved). Returns true when it was held for a person to look at.</summary>
    public async Task<bool> ScreenNewAsync(SignUpRecord record, CancellationToken cancellationToken)
    {
        if (lists.Current is not { } loaded)
        {
            // Sign-up checks this before it creates anybody; if the lists went stale in between, the account waits for a person.
            await HoldAsync(record.UserId, HoldKind.Full, "screening_error", cancellationToken);
            return true;
        }

        var opened = await OpenCasesAsync(record, loaded, "signup", cancellationToken);
        if (opened.Count == 0)
        {
            await log.AppendAsync("screened", record.UserId, new { stage = "signup", listsVersion = loaded.Version, matches = 0 }, cancellationToken);
            return false;
        }

        await HoldAsync(record.UserId, HoldKind.Full, "screening_match", cancellationToken);
        await log.AppendAsync("screened", record.UserId, new { stage = "signup", listsVersion = loaded.Version, matches = opened.Count, held = "Full" }, cancellationToken);
        return true;
    }

    /// <summary>
    /// Rechecks every account when the lists have changed since the last pass (and retries those that a failed screening left held). An exact match holds the account fully, a possible match blocks new deployments; both open a case.
    /// Returns how many accounts got a new case; -1 when there are no lists or nothing changed.
    /// </summary>
    public async Task<int> RecheckAsync(CancellationToken cancellationToken)
    {
        if (lists.Current is not { } loaded)
        {
            return -1;
        }

        var last = await log.LatestAsync(RecheckKind, cancellationToken);
        var changed = last is null || !last.Json.Contains(loaded.Version, StringComparison.Ordinal);
        var accounts = 0;
        foreach (var record in await store.ListAsync(cancellationToken))
        {
            // An account made since the last pass is looked at too, so one whose screening at sign-up failed is not left unscreened until the next list change.
            var retry = record is { Hold: HoldKind.Full, HoldReason: "screening_error" } || (last is not null && record.CreatedAt >= last.At);
            if (!changed && !retry)
            {
                continue;
            }

            var opened = await OpenCasesAsync(record, loaded, "recheck", cancellationToken);
            if (opened.Count > 0)
            {
                accounts++;
            }

            if (record is { Hold: HoldKind.Full, HoldReason: "screening_error" })
            {
                // The hold of a failed screening is replaced by what the screening now says: nothing open releases it, an exact match keeps it full, a possible match narrows it to new deployments. It is never released while a case is open.
                var open = (await cases.ListAsync(record.UserId, cancellationToken)).Where(static c => c.Status == CaseStatus.Open).ToList();
                if (open.Count == 0)
                {
                    await store.SetHoldAsync(record.UserId, HoldKind.None, null, time.GetUtcNow(), cancellationToken);
                    await log.AppendAsync("hold_released", record.UserId, new { reason = "screening_error", listsVersion = loaded.Version }, cancellationToken);
                }
                else if (open.Any(static c => c.Exact))
                {
                    await HoldAsync(record.UserId, HoldKind.Full, "screening_exact", cancellationToken);
                }
                else
                {
                    await log.AppendAsync("held", record.UserId, new { reason = "screening_review", hold = nameof(HoldKind.NewDeployments) }, cancellationToken);
                    await store.SetHoldAsync(record.UserId, HoldKind.NewDeployments, "screening_review", time.GetUtcNow(), cancellationToken);
                }
            }
            else if (opened.Count > 0)
            {
                if (opened.Any(static c => c.Exact))
                {
                    await HoldAsync(record.UserId, HoldKind.Full, "screening_exact", cancellationToken);
                }
                else if (record.Hold == HoldKind.None)
                {
                    await HoldAsync(record.UserId, HoldKind.NewDeployments, "screening_review", cancellationToken);
                }
            }
        }

        if (changed)
        {
            await log.AppendAsync(RecheckKind, null, new { version = loaded.Version, accounts }, cancellationToken);
        }

        LogRechecked(logger, accounts);
        await RefreshGaugesAsync(cancellationToken);
        return changed || accounts > 0 ? accounts : -1;
    }

    /// <summary>Records a person's decision, changes the account's hold to match, and writes the record. False when the case is not open.</summary>
    public async Task<bool> DecideAsync(Guid caseId, Decision decision, string by, string? note, CancellationToken cancellationToken)
    {
        var found = await cases.FindAsync(caseId, cancellationToken);
        if (found is null || string.IsNullOrWhiteSpace(by))
        {
            return false;
        }

        var status = decision == Decision.Confirm ? CaseStatus.Confirmed : CaseStatus.Cleared;
        var now = time.GetUtcNow();
        if (!await cases.DecideAsync(caseId, status, by.Trim(), note?.Trim(), now, cancellationToken))
        {
            return false;
        }

        await log.AppendAsync("screening_decision", found.UserId, new { caseId, decision = status.ToString(), by = by.Trim(), note = note?.Trim(), list = found.List, entryId = found.EntryId, matchedName = found.MatchedName, exact = found.Exact }, cancellationToken);
        var all = await cases.ListAsync(found.UserId, cancellationToken);
        var record = await store.FindAsync(found.UserId, cancellationToken);
        if (decision == Decision.Confirm)
        {
            await HoldAsync(found.UserId, HoldKind.Full, "screening_confirmed", cancellationToken);
        }
        else if (record is not null && record.HoldReason is { } reason && reason.StartsWith("screening", StringComparison.Ordinal) && !all.Any(static c => c.Status != CaseStatus.Cleared))
        {
            await store.SetHoldAsync(found.UserId, HoldKind.None, null, now, cancellationToken);
            await log.AppendAsync("hold_released", found.UserId, new { reason, by = by.Trim() }, cancellationToken);
        }

        await RefreshGaugesAsync(cancellationToken);
        return true;
    }

    /// <summary>The open cases in the order a person should look at them.</summary>
    public async Task<IReadOnlyList<ScreeningCase>> QueueAsync(CancellationToken cancellationToken)
        => [.. CaseOrder.Queue((await cases.ListAsync(null, cancellationToken)).Where(static c => c.Status == CaseStatus.Open))];

    /// <summary>Every case of an account (for the export).</summary>
    public Task<IReadOnlyList<ScreeningCase>> CasesOfAsync(string userId, CancellationToken cancellationToken) => cases.ListAsync(userId, cancellationToken);

    /// <summary>Updates the gauges of the open cases (how many, and how old the oldest is).</summary>
    public async Task RefreshGaugesAsync(CancellationToken cancellationToken)
    {
        var open = (await cases.ListAsync(null, cancellationToken)).Where(static c => c.Status == CaseStatus.Open).ToList();
        metrics.SetGauge("screening_open_cases", open.Count);
        metrics.SetGauge("screening_oldest_open_case_seconds", open.Count == 0 ? 0 : Math.Max(0, (time.GetUtcNow() - open.Min(static c => c.CreatedAt)).TotalSeconds));
    }

    private async Task<List<ScreeningCase>> OpenCasesAsync(SignUpRecord record, LoadedLists loaded, string stage, CancellationToken cancellationToken)
    {
        var opened = new List<ScreeningCase>();
        var checks = new List<(string Subject, string Name, IReadOnlyList<Hit> Hits)> { ("person", record.Name, loaded.Index.Search(record.Name, PartyKind.Person)) };
        if (!string.IsNullOrWhiteSpace(record.Organisation))
        {
            checks.Add(("organisation", record.Organisation, loaded.Index.Search(record.Organisation, PartyKind.Organisation)));
        }

        foreach (var (subject, name, hits) in checks)
        {
            foreach (var hit in hits)
            {
                var list = hit.Entry.List.ToString();
                if (await cases.ExistsAsync(record.UserId, list, hit.Entry.Id, cancellationToken))
                {
                    continue;
                }

                var screeningCase = new ScreeningCase
                {
                    Id = Guid.NewGuid(),
                    UserId = record.UserId,
                    Subject = subject,
                    Name = name,
                    Country = record.Country,
                    Stage = stage,
                    List = list,
                    EntryId = hit.Entry.Id,
                    MatchedName = Cut(hit.MatchedName),
                    Score = Math.Round(hit.Score, 3),
                    Exact = hit.Exact,
                    SameCountry = ListsCountry(hit.Entry, record.Country),
                    ListedCountries = Cut(string.Join("; ", hit.Entry.Countries)),
                    BirthDates = Cut(string.Join("; ", hit.Entry.BirthDates)),
                    ListsVersion = loaded.Version,
                    Status = CaseStatus.Open,
                    CreatedAt = time.GetUtcNow(),
                };
                if (await cases.AddAsync(screeningCase, cancellationToken))
                {
                    opened.Add(screeningCase);
                    await log.AppendAsync("screening_case", record.UserId, new { caseId = screeningCase.Id, stage, subject, list, entryId = hit.Entry.Id, exact = hit.Exact, score = screeningCase.Score, listsVersion = loaded.Version }, cancellationToken);
                }
            }
        }

        return opened;
    }

    // The columns hold 500 characters: a longer listing is cut, never allowed to fail the insert and lose the case.
    private static string Cut(string text) => text.Length <= 500 ? text : text[..497] + "...";

    // The lists name countries in words ("Russia"), the account has a code; compare through the country names.
    private static bool ListsCountry(ListEntry entry, string code)
    {
        var name = Countries.NameOf(code);
        return entry.Countries.Any(c => c.Equals(code, StringComparison.OrdinalIgnoreCase) || (name is not null && string.Equals(c.Trim(), name, StringComparison.OrdinalIgnoreCase)));
    }

    private async Task HoldAsync(string userId, HoldKind hold, string reason, CancellationToken cancellationToken)
    {
        var record = await store.FindAsync(userId, cancellationToken);
        if (record is null)
        {
            return;
        }

        // A full hold that screening did not set (a blocked country) keeps its reason, and so does a confirmed match: a clearance later must never lift either.
        var screeningHold = record.HoldReason?.StartsWith("screening", StringComparison.Ordinal) ?? false;
        if (record.Hold == HoldKind.Full && (record.HoldReason == reason || hold != HoldKind.Full || !screeningHold || record.HoldReason == "screening_confirmed"))
        {
            return;
        }

        // The record first: a hold never lacks its record, and a failed hold is seen again by the next pass.
        await log.AppendAsync("held", userId, new { reason, hold = hold.ToString() }, cancellationToken);
        await store.SetHoldAsync(userId, hold, reason, time.GetUtcNow(), cancellationToken);
    }

    [LoggerMessage(EventId = 14, Level = LogLevel.Information, Message = "screening_recheck accounts_with_new_cases={Accounts}")]
    private static partial void LogRechecked(ILogger logger, int accounts);
}
