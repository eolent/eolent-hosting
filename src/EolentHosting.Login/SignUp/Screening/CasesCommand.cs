using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace EolentHosting.Login.SignUp.Screening;

/// <summary>
/// The person's tool for the screening queue, run on the page's host (it reads and writes the page's database; nothing else is started):
/// <c>--cases</c> lists the open cases, the first to look at first, with the account, the matched list entry and what the list says about its countries and birth dates;
/// <c>--decide &lt;case id&gt; clear|confirm --by &lt;name&gt; --note &lt;reason&gt;</c> records the decision. A confirmed match holds the account fully and is recorded; a cleared one is not looked at again for that list entry.
/// </summary>
public static class CasesCommand
{
    /// <summary>Runs the command; 0 on success, 1 on an error, 2 when <c>--cases</c> found open cases.</summary>
    public static async Task<int> RunAsync(string[] args, IServiceProvider services, TextWriter output, TextWriter error)
    {
        var screening = services.GetRequiredService<ScreeningService>();
        var signUps = services.GetRequiredService<SignUpService>();
        if (Array.IndexOf(args, "--decide") >= 0)
        {
            var id = Value(args, "--decide");
            var outcome = args.Length > Array.IndexOf(args, "--decide") + 2 ? args[Array.IndexOf(args, "--decide") + 2] : string.Empty;
            var by = Value(args, "--by");
            if (!Guid.TryParse(id, out var caseId) || !(outcome is "clear" or "confirm") || string.IsNullOrWhiteSpace(by))
            {
                error.WriteLine("Usage: --decide <case id> clear|confirm --by <your name> [--note <reason>]");
                return 1;
            }

            if (!await screening.DecideAsync(caseId, outcome == "clear" ? Decision.Clear : Decision.Confirm, by, Value(args, "--note"), default))
            {
                error.WriteLine("No such open case.");
                return 1;
            }

            output.WriteLine($"Recorded: {outcome}.");
            return 0;
        }

        var queue = await screening.QueueAsync(default);
        foreach (var c in queue)
        {
            var record = await signUps.FindAsync(c.UserId, default);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{c.Id}  {(c.Exact ? "EXACT" : "possible")}  score {c.Score:0.00}  {c.Stage}  opened {c.CreatedAt:yyyy-MM-dd HH:mm}"));
            output.WriteLine($"    account {c.UserId} {record?.Email}: {c.Subject} '{c.Name}', stated country {c.Country}{(c.SameCountry ? " (listed too)" : string.Empty)}, hold {record?.Hold}");
            output.WriteLine($"    {c.List} entry {c.EntryId} '{c.MatchedName}': countries {Or(c.ListedCountries)}; birth dates {Or(c.BirthDates)}");
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{queue.Count} open cases."));
        return queue.Count == 0 ? 0 : 2;
    }

    private static string Or(string text) => text.Length == 0 ? "none listed" : text;

    private static string? Value(string[] args, string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }
}
