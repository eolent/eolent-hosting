using System;
using System.Collections.Generic;
using System.Linq;

namespace EolentHosting.Login.SignUp.Screening;

/// <summary>The kind of party an entry of a list is. Persons are compared with persons and organisations with organisations; ships and aircraft are not parties we serve and are left out when a list is read.</summary>
public enum PartyKind
{
    /// <summary>A natural person.</summary>
    Person,

    /// <summary>A company or other organisation.</summary>
    Organisation,
}

/// <summary>The three official lists.</summary>
public enum SanctionsList
{
    /// <summary>The EU consolidated list of financial sanctions.</summary>
    Eu,

    /// <summary>The UK sanctions list.</summary>
    Uk,

    /// <summary>The OFAC Specially Designated Nationals list.</summary>
    Ofac,
}

/// <summary>One listed party with every name and alias, and what the list says about its countries and birth dates (shown with a hit; they never clear one).</summary>
public sealed record ListEntry(SanctionsList List, string Id, PartyKind Kind, IReadOnlyList<string> Names, IReadOnlyList<string> Countries, IReadOnlyList<string> BirthDates)
{
    /// <summary>The first name (the list's primary one).</summary>
    public string PrimaryName => Names.Count > 0 ? Names[0] : string.Empty;
}

/// <summary>A possible match of a name against an entry: the entry, the name or alias that matched, the score and whether the words are identical.</summary>
public sealed record Hit(ListEntry Entry, string MatchedName, double Score, bool Exact)
{
    /// <summary>The list and the entry's id, as one text (the key of a decision about this entry).</summary>
    public string Key => $"{Entry.List}:{Entry.Id}";
}

/// <summary>The loaded lists, with names normalised once. Searching compares a name with every name and alias of the entries of the same kind.</summary>
public sealed class ScreeningIndex
{
    private readonly (ListEntry Entry, string Name, string[] Words, int Letters)[] _names;

    /// <summary>Indexes the entries.</summary>
    public ScreeningIndex(IEnumerable<ListEntry> entries)
    {
        Entries = [.. entries];
        _names =
        [
            .. Entries.SelectMany(static e => e.Names.Select(n => (Entry: e, Name: n, Words: NameMatcher.Words(n))))
                .Where(static n => n.Words.Length > 0)
                .Select(static n => (n.Entry, n.Name, n.Words, Letters: string.Concat(n.Words).Length)),
        ];
    }

    /// <summary>All entries.</summary>
    public IReadOnlyList<ListEntry> Entries { get; }

    /// <summary>The number of names and aliases that can be matched.</summary>
    public int NameCount => _names.Length;

    /// <summary>Every entry of the kind that has a name that is a possible match of <paramref name="name"/> (one hit per entry: its best name), the best first: exact matches, then the higher score.</summary>
    public IReadOnlyList<Hit> Search(string? name, PartyKind kind)
    {
        var words = NameMatcher.Words(name);
        if (words.Length == 0)
        {
            return [];
        }

        var letters = string.Concat(words).Length;
        var best = new Dictionary<ListEntry, Hit>();
        foreach (var (entry, listed, listedWords, listedLetters) in _names)
        {
            if (entry.Kind != kind)
            {
                continue;
            }

            // Cheap exits: the whole-name measure needs a similar length; containment needs two words on the shorter side.
            var similarLength = Math.Abs(listedLetters - letters) <= 0.1 * Math.Max(listedLetters, letters) + 0.5;
            if (!similarLength && Math.Min(words.Length, listedWords.Length) < 2)
            {
                continue;
            }

            var score = NameMatcher.Score(words, listedWords);
            if (!NameMatcher.IsPossibleMatch(score))
            {
                continue;
            }

            if (!best.TryGetValue(entry, out var current) || score > current.Score)
            {
                best[entry] = new Hit(entry, listed, score, NameMatcher.Exact(words, listedWords));
            }
        }

        return [.. best.Values.OrderByDescending(static h => h.Exact).ThenByDescending(static h => h.Score).ThenBy(static h => h.Key, StringComparer.Ordinal)];
    }
}
