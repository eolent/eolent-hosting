using System;
using System.Collections.Generic;
using System.Linq;

namespace EolentHosting.Operator.Work;

/// <summary>Takes every secret value out of a text before it leaves the process (PRD, T14, C1): each is replaced by its name between angle brackets.</summary>
public sealed class Scrubber
{
    /// <summary>The longest log that is sent: its end (the same limit as the Console keeps).</summary>
    public const int MaxLogLength = 64_000;

    private readonly (string Name, string Value)[] _secrets;

    /// <summary>Creates a scrubber for these secrets, name to value.</summary>
    public Scrubber(IReadOnlyDictionary<string, string>? secrets)
        => _secrets = [.. (secrets ?? new Dictionary<string, string>()).Where(static s => s.Value.Length > 0).OrderByDescending(static s => s.Value.Length).Select(static s => (s.Key, s.Value))];

    /// <summary>The end of the text, without any secret value; null stays null.</summary>
    public string? Clean(string? text)
    {
        if (text is null)
        {
            return null;
        }

        // Cut before, so that a value cannot be half cut and survive; one that straddles the cut is cut anyway and too short to be a secret that is left.
        var result = text;
        foreach (var (name, value) in _secrets)
        {
            result = result.Replace(value, $"<{name}>", StringComparison.Ordinal);
        }

        return result.Length <= MaxLogLength ? result : result[^MaxLogLength..];
    }
}
