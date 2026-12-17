using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace EolentHosting.Operator.Engine.Komodo;

/// <summary>
/// The text of the environment file that the engine writes for a stack and compose reads (<c>docs/plans/komodo-wire.md</c>). A value in single quotes is taken as it is; one with an apostrophe goes in double quotes with
/// <c>\</c>, <c>"</c> and <c>$</c> escaped. The engine cuts a line at a white space followed by <c>#</c>, quotes or not, so a value that has that is refused and never changed.
/// </summary>
public static partial class EnvironmentFile
{
    /// <summary>The failure code of a value that the engine cannot hold.</summary>
    public const string Refused = "Operator.Render.Refused";

    /// <summary>Writes the file. The values are not in the exception.</summary>
    /// <param name="environment">The variables.</param>
    /// <exception cref="EngineException">A value has a white space followed by <c>#</c>, or a line break.</exception>
    public static string Write(IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var text = new StringBuilder();
        foreach (var (name, value) in environment)
        {
            if (!NamePattern().IsMatch(name))
            {
                throw new EngineException(Refused, "A variable has a name that an environment file cannot hold.");
            }

            if (CommentPattern().IsMatch(value) || value.Contains('\n', StringComparison.Ordinal) || value.Contains('\r', StringComparison.Ordinal))
            {
                throw new EngineException(Refused, $"The value of {name} cannot be held by the engine's environment (a white space followed by a #, or a line break).");
            }

            _ = text.Append(name).Append('=').Append(value.Contains('\'', StringComparison.Ordinal)
                ? "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("$", "$$", StringComparison.Ordinal) + "\""
                : "'" + value + "'").Append('\n');
        }

        return text.ToString();
    }

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"\s#", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CommentPattern();
}
