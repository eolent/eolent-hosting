using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;

namespace EolentHosting.Login.SignUp.Screening;

/// <summary>
/// The export of what the gate kept, for an authority or a customer's questionnaire, run on the page's host: <c>--export &lt;user id&gt;</c> writes one account's facts, hold, cases and every record about it (the sign-up, the acceptances with their exact text and
/// answers, the checks, the holds and releases, the decisions with who decided and why) as JSON to the standard output; <c>--export-unattached</c> writes the records about nobody (the refused attempts, the applications of a changed blocked list or list update).
/// The export holds personal data: it goes to the person who asked for it and is not kept elsewhere. The records are append-only (the database refuses a change or a delete) and are kept five years from the entry (the attorney confirms the period).
/// </summary>
public static class ExportCommand
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    /// <summary>Runs the command; 0 on success, 1 when the account is unknown or the arguments are wrong.</summary>
    public static async Task<int> RunAsync(string[] args, IServiceProvider services, TextWriter output, TextWriter error)
    {
        var signUps = services.GetRequiredService<SignUpService>();
        var screening = services.GetRequiredService<ScreeningService>();
        var log = services.GetRequiredService<IComplianceLog>();
        var at = Array.IndexOf(args, "--export");
        if (at < 0)
        {
            output.WriteLine(JsonSerializer.Serialize(new { records = Shape(await log.ForAsync(null, default)) }, Pretty));
            return 0;
        }

        var userId = at + 1 < args.Length ? args[at + 1] : null;
        if (string.IsNullOrWhiteSpace(userId) || userId.StartsWith("--", StringComparison.Ordinal))
        {
            error.WriteLine("Usage: --export <user id>   or   --export-unattached");
            return 1;
        }

        var record = await signUps.FindAsync(userId, default);
        var records = await log.ForAsync(userId, default);
        if (record is null && records.Count == 0)
        {
            error.WriteLine("No facts or records are kept for that account.");
            return 1;
        }

        var cases = await screening.CasesOfAsync(userId, default);
        output.WriteLine(JsonSerializer.Serialize(new { account = record, cases, records = Shape(records) }, Pretty));
        return 0;
    }

    // The details are JSON text in the table; they are written as JSON, not as a string inside JSON.
    private static object[] Shape(System.Collections.Generic.IReadOnlyList<ComplianceRecord> records)
        => [.. records.Select(static r => new { r.At, r.Kind, r.UserId, details = JsonDocument.Parse(r.Json).RootElement.Clone() })];
}
