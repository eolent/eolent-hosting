using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace EolentHosting.Login.SignUp.Screening;

/// <summary>Reads the three official lists from files on disk into <see cref="ListEntry"/> values. Nothing is fetched here: the files are put in place by the operator (see <c>tools/fetch-sanctions-lists.sh</c>).</summary>
public static partial class ListParsers
{
    private static readonly string[] NameParts = ["Name1", "Name2", "Name3", "Name4", "Name5", "Name6"];
    private static readonly string[] WholeNameParts = ["firstName", "middleName", "lastName"];

    /// <summary>The UK sanctions list, XML (<c>UK-Sanctions-List.xml</c>): every designation of an individual or an entity with its names (the name parts written out, and the non-Latin names).</summary>
    public static IReadOnlyList<ListEntry> ReadUk(Stream xml)
    {
        var entries = new List<ListEntry>();
        foreach (var designation in Elements(xml, "Designation"))
        {
            var kind = designation.Element("IndividualEntityShip")?.Value.Trim() switch
            {
                "Individual" => PartyKind.Person,
                "Entity" => PartyKind.Organisation,
                _ => (PartyKind?)null,
            };
            var id = designation.Element("UniqueID")?.Value.Trim();
            if (kind is null || string.IsNullOrEmpty(id))
            {
                continue;
            }

            var names = new List<string>();
            foreach (var name in designation.Element("Names")?.Elements("Name") ?? [])
            {
                var text = string.Join(' ', NameParts.Select(n => name.Element(n)?.Value.Trim()).Where(static v => !string.IsNullOrEmpty(v)));
                if (text.Length > 0)
                {
                    // The primary name first.
                    if (name.Element("NameType")?.Value.Trim() == "Primary Name")
                    {
                        names.Insert(0, text);
                    }
                    else
                    {
                        names.Add(text);
                    }
                }
            }

            names.AddRange((designation.Element("NonLatinNames")?.Elements("NonLatinName") ?? []).Select(static n => n.Element("NameNonLatinScript")?.Value.Trim() ?? string.Empty).Where(static n => n.Length > 0));
            var countries = (designation.Element("Addresses")?.Elements("Address") ?? []).Select(static a => a.Element("AddressCountry")?.Value.Trim() ?? string.Empty)
                .Concat((designation.Descendants("Nationality") ?? []).Select(static n => n.Value.Trim()))
                .Where(static c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var births = designation.Descendants("DOB").Select(static d => d.Value.Trim()).Where(static d => d.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            if (names.Count > 0)
            {
                entries.Add(new ListEntry(SanctionsList.Uk, id, kind.Value, names, countries, births));
            }
        }

        return entries;
    }

    /// <summary>
    /// The EU consolidated list of financial sanctions, XML in the format of the Financial Sanctions Files (<c>sanctionEntity</c> with <c>subjectType</c>, <c>nameAlias</c>, <c>birthdate</c>, <c>citizenship</c>, <c>address</c>). Elements are found by
    /// their local names, so the namespace and the version of the schema do not matter.
    /// </summary>
    public static IReadOnlyList<ListEntry> ReadEu(Stream xml)
    {
        var entries = new List<ListEntry>();
        foreach (var entity in Elements(xml, "sanctionEntity"))
        {
            var id = entity.Attribute("logicalId")?.Value ?? entity.Attribute("euReferenceNumber")?.Value;
            var subject = entity.Elements().FirstOrDefault(static e => e.Name.LocalName == "subjectType");
            var code = (subject?.Attribute("classificationCode")?.Value ?? subject?.Attribute("code")?.Value ?? string.Empty).Trim().ToLowerInvariant();
            var kind = code switch
            {
                "p" or "person" => PartyKind.Person,
                "e" or "enterprise" => PartyKind.Organisation,
                _ => (PartyKind?)null,
            };
            if (kind is null || string.IsNullOrEmpty(id))
            {
                continue;
            }

            var names = entity.Elements().Where(static e => e.Name.LocalName == "nameAlias").Select(static a =>
            {
                var whole = a.Attribute("wholeName")?.Value.Trim();
                return string.IsNullOrEmpty(whole) ? string.Join(' ', WholeNameParts.Select(n => a.Attribute(n)?.Value.Trim()).Where(static v => !string.IsNullOrEmpty(v))) : whole;
            }).Where(static n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal).ToList();
            var countries = entity.Elements().Where(static e => e.Name.LocalName is "citizenship" or "address").Select(static e => e.Attribute("countryDescription")?.Value.Trim() ?? e.Attribute("countryIso2Code")?.Value.Trim() ?? string.Empty)
                .Where(static c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var births = entity.Elements().Where(static e => e.Name.LocalName == "birthdate").Select(static b => b.Attribute("birthdate")?.Value.Trim() ?? b.Attribute("year")?.Value.Trim() ?? string.Empty)
                .Where(static b => b.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            if (names.Count > 0)
            {
                entries.Add(new ListEntry(SanctionsList.Eu, id, kind.Value, names, countries, births));
            }
        }

        return entries;
    }

    /// <summary>
    /// The OFAC SDN list from its three CSV files: <c>SDN.CSV</c> (entry, name, type, programme, ..., remarks), <c>ALT.CSV</c> (aliases) and <c>ADD.CSV</c> (addresses, for the countries). There are no headers; a missing value is <c>-0-</c>.
    /// Ships and aircraft are left out. Birth dates and nationalities are read from the remarks.
    /// </summary>
    public static IReadOnlyList<ListEntry> ReadOfac(Stream sdn, Stream? alt, Stream? add)
    {
        var aliases = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (alt is not null)
        {
            foreach (var row in Csv(alt).Where(static r => r.Count >= 4))
            {
                if (Value(row[3]) is { } name)
                {
                    (aliases.TryGetValue(row[0], out var list) ? list : aliases[row[0]] = []).Add(name);
                }
            }
        }

        var addressCountries = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (add is not null)
        {
            foreach (var row in Csv(add).Where(static r => r.Count >= 5))
            {
                if (Value(row[4]) is { } country)
                {
                    (addressCountries.TryGetValue(row[0], out var list) ? list : addressCountries[row[0]] = []).Add(country);
                }
            }
        }

        var entries = new List<ListEntry>();
        foreach (var row in Csv(sdn).Where(static r => r.Count >= 3))
        {
            var id = row[0];
            var type = Value(row[2])?.ToLowerInvariant();
            var kind = type switch
            {
                "individual" => PartyKind.Person,
                null => PartyKind.Organisation,
                _ => (PartyKind?)null,
            };
            if (kind is null || Value(row[1]) is not { } name)
            {
                continue;
            }

            var remarks = row.Count >= 12 ? Value(row[11]) ?? string.Empty : string.Empty;
            var names = new List<string> { name };
            if (aliases.TryGetValue(id, out var more))
            {
                names.AddRange(more);
            }

            var countries = Nationality().Matches(remarks).Select(static m => m.Groups[1].Value.Trim()).Concat(addressCountries.GetValueOrDefault(id) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var births = BirthDate().Matches(remarks).Select(static m => m.Groups[1].Value.Trim()).Distinct(StringComparer.Ordinal).ToList();
            entries.Add(new ListEntry(SanctionsList.Ofac, id, kind.Value, names, countries, births));
        }

        return entries;
    }

    // The elements with this local name, one at a time, so that a list of a hundred megabytes is never held whole.
    private static IEnumerable<XElement> Elements(Stream xml, string localName)
    {
        using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true, IgnoreComments = true });
        reader.MoveToContent();
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == localName)
            {
                yield return (XElement)XNode.ReadFrom(reader);
            }
            else
            {
                reader.Read();
            }
        }
    }

    private static string? Value(string cell)
    {
        var text = cell.Trim();
        return text.Length == 0 || text == "-0-" ? null : text;
    }

    // A small CSV reader: quoted cells with doubled quotes, commas and new lines inside quotes.
    private static IEnumerable<List<string>> Csv(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        int c;
        while ((c = reader.Read()) >= 0)
        {
            var ch = (char)c;
            if (quoted)
            {
                if (ch == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        reader.Read();
                        cell.Append('"');
                    }
                    else
                    {
                        quoted = false;
                    }
                }
                else
                {
                    cell.Append(ch);
                }

                continue;
            }

            switch (ch)
            {
                case '"':
                    quoted = true;
                    break;
                case ',':
                    row.Add(cell.ToString());
                    cell.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    row.Add(cell.ToString());
                    cell.Clear();
                    if (row.Count > 1 || row[0].Trim().Length > 0)
                    {
                        yield return row;
                    }

                    row = [];
                    break;
                case '\u001a':
                    break;
                default:
                    cell.Append(ch);
                    break;
            }
        }

        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            yield return row;
        }
    }

    [GeneratedRegex(@"DOB ([^;]+)", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex BirthDate();

    [GeneratedRegex(@"(?:nationality|citizen) ([^;]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 500)]
    private static partial Regex Nationality();
}

/// <summary>What one list on disk is: its file fingerprint (name, size and time of the files) and how many entries it gave.</summary>
public sealed record ListInfo(SanctionsList List, int Entries, string Fingerprint, DateTimeOffset FileTime);

/// <summary>The three lists loaded from a directory.</summary>
public sealed class LoadedLists
{
    /// <summary>Creates the result.</summary>
    public LoadedLists(ScreeningIndex index, IReadOnlyList<ListInfo> infos)
    {
        Index = index;
        Infos = infos;
        Version = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', infos.OrderBy(static i => i.List).Select(static i => i.Fingerprint)))))[..16];
    }

    /// <summary>The index over all three lists.</summary>
    public ScreeningIndex Index { get; }

    /// <summary>One entry per list.</summary>
    public IReadOnlyList<ListInfo> Infos { get; }

    /// <summary>A fingerprint of the files: it changes whenever any list file does (that is, whenever a list was updated).</summary>
    public string Version { get; }

    /// <summary>The time of the oldest list file.</summary>
    public DateTimeOffset OldestFile => Infos.Min(static i => i.FileTime);
}

/// <summary>Why the lists could not be loaded.</summary>
public sealed class ListLoadException(string message) : Exception(message);

/// <summary>Loads the lists from a directory: <c>eu.xml</c>, <c>uk.xml</c>, <c>sdn.csv</c> with <c>alt.csv</c> and <c>add.csv</c>. All three lists must be there and plausible (a minimum number of entries each), or none is used: a screening against two of three lists is not a screening.</summary>
public static class ListLoader
{
    /// <summary>The fewest entries a list must give to be believed (an empty or cut-off download gives fewer).</summary>
    public sealed record Minimums(int Eu = 1000, int Uk = 1000, int Ofac = 3000);

    /// <summary>Reads the three lists; throws <see cref="ListLoadException"/> naming the list that is missing or implausible.</summary>
    public static LoadedLists Load(string directory, Minimums? minimums = null)
    {
        var min = minimums ?? new Minimums();
        var eu = Read(directory, SanctionsList.Eu, min.Eu, ["eu.xml"], static files => ListParsers.ReadEu(files[0]));
        var uk = Read(directory, SanctionsList.Uk, min.Uk, ["uk.xml"], static files => ListParsers.ReadUk(files[0]));
        var ofac = Read(directory, SanctionsList.Ofac, min.Ofac, ["sdn.csv", "alt.csv", "add.csv"], static files => ListParsers.ReadOfac(files[0], files[1], files[2]));
        return new LoadedLists(new ScreeningIndex(eu.Entries.Concat(uk.Entries).Concat(ofac.Entries)), [eu.Info, uk.Info, ofac.Info]);
    }

    private static (IReadOnlyList<ListEntry> Entries, ListInfo Info) Read(string directory, SanctionsList list, int minimum, string[] names, Func<Stream[], IReadOnlyList<ListEntry>> parse)
    {
        var paths = names.Select(n => Path.Combine(directory, n)).ToArray();
        if (paths.Any(static p => !File.Exists(p)))
        {
            throw new ListLoadException($"The {list} list is not there ({string.Join(", ", names)} in the lists directory).");
        }

        var streams = paths.Select(static p => (Stream)File.OpenRead(p)).ToArray();
        try
        {
            IReadOnlyList<ListEntry> entries;
            try
            {
                entries = parse(streams);
            }
            catch (XmlException exception)
            {
                throw new ListLoadException($"The {list} list could not be read: {exception.Message}");
            }

            if (entries.Count < minimum)
            {
                throw new ListLoadException($"The {list} list gave only {entries.Count.ToString(CultureInfo.InvariantCulture)} entries (at least {minimum.ToString(CultureInfo.InvariantCulture)} expected); the file is probably cut off or not the list.");
            }

            var infos = paths.Select(static p => new FileInfo(p)).ToArray();
            var fingerprint = string.Join(';', infos.Select(static i => $"{i.Name}:{i.Length.ToString(CultureInfo.InvariantCulture)}:{i.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)}"));
            return (entries, new ListInfo(list, entries.Count, fingerprint, new DateTimeOffset(infos.Max(static i => i.LastWriteTimeUtc), TimeSpan.Zero)));
        }
        finally
        {
            foreach (var stream in streams)
            {
                stream.Dispose();
            }
        }
    }
}
