using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace EolentHosting.Login.SignUp.Screening;

/// <summary>
/// The matching rule of the screening, as a unit of its own. A name is <b>normalised</b> (lower case, accents and punctuation removed, Cyrillic written in Latin letters, legal forms such as "s.r.o.", "Ltd" or "LLC" dropped, the words
/// sorted); two names are a <b>possible match</b> when the normalised words are identical (<see cref="Exact"/>, score 1.0) or when their similarity is 0.9 or more. The similarity is the larger of two measures:
/// (1) the edit similarity of the sorted words written together without spaces (so "Jin Ping Xi" and "Jinping Xi" are the same, and the order of the words does not matter), and (2) containment: every word of the shorter name,
/// which must have at least two words, is paired one to one with a word of the longer name (words at least 0.8 alike), and the average of the pairs is the score (so "Vladimir Putin" is a hit for "Vladimir Vladimirovich Putin": a name
/// with or without the patronymic or a middle name). A different country or a different birth date never lowers a score: it is shown with the hit, because it is what an evader changes.
/// </summary>
public static partial class NameMatcher
{
    /// <summary>The similarity from which a name is a possible match.</summary>
    public const double Threshold = 0.9;

    /// <summary>The similarity of two words from which they are paired for containment.</summary>
    public const double WordThreshold = 0.8;

    private static readonly FrozenSet<string> LegalForms = new[]
    {
        "sro", "spol", "as", "ks", "vos", "zs", "ltd", "limited", "llc", "lc", "inc", "incorporated", "corp", "corporation", "co", "company", "plc", "llp", "lp", "gmbh", "ag", "kg", "ug", "mbh", "sa", "sas", "sarl", "srl", "spa",
        "bv", "nv", "oy", "oyj", "ab", "aps", "asa", "ooo", "zao", "oao", "pao", "ao", "jsc", "ojsc", "cjsc", "pjsc", "fze", "fzco", "pty", "pte", "bhd", "sdn", "doo", "dd", "ad", "kft", "zrt", "nyrt", "spzoo", "sp", "zoo", "ehf", "hf",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly Dictionary<char, string> Special = new()
    {
        ['ß'] = "ss",
        ['ø'] = "o",
        ['æ'] = "ae",
        ['œ'] = "oe",
        ['đ'] = "d",
        ['ð'] = "d",
        ['þ'] = "th",
        ['ł'] = "l",
        ['ı'] = "i",
        ['ə'] = "e",
    };

    private static readonly Dictionary<char, string> Cyrillic = new()
    {
        ['а'] = "a",
        ['б'] = "b",
        ['в'] = "v",
        ['г'] = "g",
        ['д'] = "d",
        ['е'] = "e",
        ['ё'] = "e",
        ['ж'] = "zh",
        ['з'] = "z",
        ['и'] = "i",
        ['й'] = "y",
        ['к'] = "k",
        ['л'] = "l",
        ['м'] = "m",
        ['н'] = "n",
        ['о'] = "o",
        ['п'] = "p",
        ['р'] = "r",
        ['с'] = "s",
        ['т'] = "t",
        ['у'] = "u",
        ['ф'] = "f",
        ['х'] = "kh",
        ['ц'] = "ts",
        ['ч'] = "ch",
        ['ш'] = "sh",
        ['щ'] = "shch",
        ['ъ'] = string.Empty,
        ['ы'] = "y",
        ['ь'] = string.Empty,
        ['э'] = "e",
        ['ю'] = "yu",
        ['я'] = "ya",
        ['і'] = "i",
        ['ї'] = "yi",
        ['є'] = "ye",
        ['ґ'] = "g",
        ['ў'] = "u",
    };

    /// <summary>The normalised words of a name, sorted. Legal forms are dropped (unless nothing else would be left).</summary>
    public static string[] Words(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return [];
        }

        var builder = new StringBuilder(name.Length);
        foreach (var rune in CzechForms().Replace(name.Normalize(NormalizationForm.FormD).ToLowerInvariant(), " "))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            if (Special.TryGetValue(rune, out var replaced) || Cyrillic.TryGetValue(rune, out replaced))
            {
                builder.Append(replaced);
            }
            else if (char.IsLetterOrDigit(rune))
            {
                builder.Append(rune);
            }
            else if (rune is '\'' or '’' or '`' or '.')
            {
                // "s.r.o." is "sro", "O'Brien" is "obrien": these do not split a word.
            }
            else
            {
                builder.Append(' ');
            }
        }

        var words = builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var content = words.Where(static w => !LegalForms.Contains(w)).ToArray();
        return [.. (content.Length > 0 ? content : words).Order(StringComparer.Ordinal)];
    }

    // Legal forms of several words: "spol. s r.o.", "s r.o.", "joint stock company", "limited liability company" and the like.
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:(?:public |open |closed |private )?joint[ -]stock company|(?:public |private )?limited (?:liability )?(?:company|partnership)|limited liability|spol\.?\s*s\s*r\.?\s*o|s\s*\.\s*r\s*\.\s*o|s\s+r\s+o)\.?(?![\p{L}\p{N}])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 500)]
    private static partial Regex CzechForms();

    /// <summary>Whether the two normalised word lists are identical.</summary>
    public static bool Exact(string[] a, string[] b) => a.Length > 0 && a.AsSpan().SequenceEqual(b);

    /// <summary>The similarity of two normalised word lists, from 0 to 1; 1.0 only when they are <see cref="Exact"/>.</summary>
    public static double Score(string[] a, string[] b)
    {
        if (a.Length == 0 || b.Length == 0)
        {
            return 0;
        }

        if (Exact(a, b))
        {
            return 1.0;
        }

        var best = Similarity(string.Concat(a), string.Concat(b));
        if (best >= 1.0)
        {
            // The same letters in other word breaks are alike, but not identical words.
            best = 0.99;
        }

        var (shorter, longer) = a.Length <= b.Length ? (a, b) : (b, a);
        if (shorter.Length >= 2 && best < Threshold)
        {
            best = Math.Max(best, Containment(shorter, longer));
        }

        return Math.Min(best, 0.99);
    }

    /// <summary>Whether the score makes a possible match.</summary>
    public static bool IsPossibleMatch(double score) => score >= Threshold;

    /// <summary>The edit similarity of two strings: 1 minus the edit distance over the longer length.</summary>
    public static double Similarity(string a, string b)
    {
        if (a.Length == 0 && b.Length == 0)
        {
            return 1.0;
        }

        var longest = Math.Max(a.Length, b.Length);
        var distance = Distance(a, b);
        return 1.0 - ((double)distance / longest);
    }

    // Every word of the shorter name is paired one to one with a word of the longer (best pairs first); the average of the pairs, or 0 when one word has no partner.
    private static double Containment(string[] shorter, string[] longer)
    {
        var pairs = new List<(int S, int L, double Score)>();
        for (var s = 0; s < shorter.Length; s++)
        {
            for (var l = 0; l < longer.Length; l++)
            {
                var score = Similarity(shorter[s], longer[l]);
                if (score >= WordThreshold)
                {
                    pairs.Add((s, l, score));
                }
            }
        }

        var usedShort = new HashSet<int>();
        var usedLong = new HashSet<int>();
        var total = 0.0;
        foreach (var (s, l, score) in pairs.OrderByDescending(static p => p.Score))
        {
            if (usedShort.Add(s))
            {
                if (usedLong.Add(l))
                {
                    total += score;
                }
                else
                {
                    usedShort.Remove(s);
                }
            }
        }

        return usedShort.Count == shorter.Length ? total / shorter.Length : 0;
    }

    private static int Distance(string a, string b)
    {
        if (a.Length == 0)
        {
            return b.Length;
        }

        if (b.Length == 0)
        {
            return a.Length;
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }
}
