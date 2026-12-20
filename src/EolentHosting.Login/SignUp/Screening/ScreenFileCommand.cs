using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace EolentHosting.Login.SignUp.Screening;

/// <summary>
/// The one-time check of the accounts that exist (and a check that can be repeated whenever a person is added by hand). The operator exports a CSV of the accounts (<c>label,name,organisation,country</c>; the label is their own key, for example the user
/// id; an empty organisation means an individual) and runs <c>dotnet EolentHosting.Login.dll --screen-file accounts.csv --lists &lt;directory&gt; --blocked blocked-countries.json</c>. It reads local files only: no network, no database, nothing is
/// sent anywhere. It prints, for each account, the blocked-country result and every possible match of the name and of the organisation (the list, the entry, the matched name, the score, whether the words are identical, the listed countries and
/// birth dates next to the stated country), and exits 0 when no account needs a look, 2 when some does, 1 on an error. A person looks at every line that is not OK; the report has personal data, so it goes to the terminal, not to a log.
/// </summary>
public static class ScreenFileCommand
{
    /// <summary>Runs the command with its arguments, writing the report to <paramref name="output"/>.</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error, ListLoader.Minimums? minimums = null)
    {
        var accounts = Value(args, "--screen-file");
        var lists = Value(args, "--lists");
        if (accounts is null || lists is null)
        {
            error.WriteLine("Usage: --screen-file <accounts.csv> --lists <directory with eu.xml, uk.xml, sdn.csv, alt.csv, add.csv> <--blocked blocked-countries.json>");
            return 1;
        }

        LoadedLists loaded;
        try
        {
            loaded = ListLoader.Load(lists, minimums);
        }
        catch (Exception exception) when (exception is ListLoadException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine(exception.Message);
            return 1;
        }

        // The blocked countries are required, as the sign-up page is closed without them: leaving them out would report accounts from a blocked country as clean.
        if (Value(args, "--blocked") is not { } blockedPath)
        {
            error.WriteLine("The blocked-country file is required: add --blocked <blocked-countries.json>.");
            return 1;
        }

        BlockedList? blocked;
        try
        {
            blocked = FileBlockedCountries.Parse(File.ReadAllText(blockedPath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error.WriteLine(exception.Message);
            return 1;
        }

        if (blocked is null)
        {
            error.WriteLine("The blocked-country file could not be read.");
            return 1;
        }

        List<(int Line, string Label, string Name, string? Organisation, string Country, string Region)> rows;
        try
        {
            rows = ReadAccounts(accounts);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine(exception.Message);
            return 1;
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Lists loaded: {string.Join(", ", loaded.Infos.Select(static i => $"{i.List} {i.Entries}"))} entries (version {loaded.Version}); the oldest file is from {loaded.OldestFile:yyyy-MM-dd}."));
        var review = 0;
        foreach (var (line, label, name, organisation, countryText, region) in rows)
        {
            var country = Countries.Normalize(countryText);
            var findings = new List<string>();
            if (country is null)
            {
                findings.Add(countryText.Length == 0 ? "no country" : $"country '{countryText}' is not a country code");
            }
            else if (blocked.Countries.Contains(country))
            {
                findings.Add($"BLOCKED COUNTRY {country}");
            }
            else if (country == "UA" && blocked.BlocksStated(country, region.Length == 0 ? null : region.ToLowerInvariant()))
            {
                findings.Add($"BLOCKED REGION {region}");
            }
            else if (country == "UA" && region.Length == 0 && blocked.Regions.Count > 0)
            {
                findings.Add("UA: the export has no region, so the occupied-region rule cannot be checked; look at the account");
            }

            foreach (var hit in loaded.Index.Search(name, PartyKind.Person))
            {
                findings.Add(Describe("person", hit, country));
            }

            if (!string.IsNullOrWhiteSpace(organisation))
            {
                foreach (var hit in loaded.Index.Search(organisation, PartyKind.Organisation))
                {
                    findings.Add(Describe("organisation", hit, country));
                }
            }

            if (findings.Count == 0)
            {
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"line {line} [{label}] OK"));
                continue;
            }

            review++;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"line {line} [{label}] REVIEW"));
            foreach (var finding in findings)
            {
                output.WriteLine("    " + finding);
            }
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{rows.Count} accounts checked, {review} to look at."));
        return review == 0 ? 0 : 2;
    }

    private static string Describe(string subject, Hit hit, string? country)
    {
        var listed = hit.Entry.Countries.Count == 0 ? "no country listed" : "listed countries: " + string.Join(", ", hit.Entry.Countries);
        var births = hit.Entry.BirthDates.Count == 0 ? "no birth date listed" : "birth dates: " + string.Join(", ", hit.Entry.BirthDates.Take(4));
        return string.Create(CultureInfo.InvariantCulture, $"{subject} matches {hit.Key} '{hit.MatchedName}' (primary '{hit.Entry.PrimaryName}') score {hit.Score:0.00}{(hit.Exact ? " EXACT" : string.Empty)}; stated country {country ?? "?"}; {listed}; {births}");
    }

    private static string? Value(string[] args, string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    private static List<(int Line, string Label, string Name, string? Organisation, string Country, string Region)> ReadAccounts(string path)
    {
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        if (lines.Length == 0)
        {
            throw new InvalidDataException("The accounts file is empty.");
        }

        var header = Split(lines[0]).Select(static h => h.Trim().ToLowerInvariant()).ToList();
        int Column(string name) => header.IndexOf(name) is var i and >= 0 ? i : throw new InvalidDataException($"The accounts file has no column '{name}' (expected label,name,organisation,country).");
        var (label, name, organisation, country) = (Column("label"), Column("name"), Column("organisation"), Column("country"));
        var regionColumn = header.IndexOf("region");
        var rows = new List<(int, string, string, string?, string, string)>();
        for (var i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i]))
            {
                continue;
            }

            var cells = Split(lines[i]);
            string Cell(int column) => column < cells.Count ? cells[column].Trim() : string.Empty;
            var org = Cell(organisation);
            rows.Add((i + 1, Cell(label), Cell(name), org.Length == 0 || org.Equals("individual", StringComparison.OrdinalIgnoreCase) ? null : org, Cell(country), regionColumn >= 0 ? Cell(regionColumn) : string.Empty));
        }

        return rows;
    }

    // One CSV line: commas, with double quotes around a cell that has a comma.
    private static List<string> Split(string line)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else if (ch == '"')
                {
                    quoted = false;
                }
                else
                {
                    cell.Append(ch);
                }
            }
            else if (ch == '"')
            {
                quoted = true;
            }
            else if (ch == ',')
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else
            {
                cell.Append(ch);
            }
        }

        cells.Add(cell.ToString());
        return cells;
    }
}
