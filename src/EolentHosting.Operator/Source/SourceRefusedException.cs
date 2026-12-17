using System;
using System.Linq;

namespace EolentHosting.Operator.Source;

/// <summary>The source of a build is refused: what was downloaded is not the archive that the instructions name, or it is not a safe one (PRD, T9). The task fails with <see cref="Code"/>.</summary>
public sealed class SourceRefusedException : Exception
{
    /// <summary>The failure code of every refusal of the source.</summary>
    public const string Code = "Operator.Source.Refused";

    /// <summary>Creates the exception.</summary>
    public SourceRefusedException()
        : this("Refused")
    {
    }

    /// <summary>Creates the exception with the reason.</summary>
    /// <param name="reason">What was wrong, in a word of this process, for example <c>UnsafePath</c>.</param>
    public SourceRefusedException(string reason)
        : this(reason, null)
    {
    }

    /// <summary>Creates the exception with the reason and the path of the entry. A path is the archive's text, so it is shortened and has no control character.</summary>
    /// <param name="reason">What was wrong.</param>
    /// <param name="path">The entry, or null.</param>
    public SourceRefusedException(string reason, string? path)
        : base(path is null ? $"The source is refused: {reason}." : $"The source is refused: {reason} at {Shown(path)}.")
    {
        Reason = reason;
    }

    /// <summary>What was wrong.</summary>
    public string Reason { get; } = string.Empty;

    private static string Shown(string path)
    {
        var clean = new string([.. path.Select(static c => char.IsControl(c) ? '?' : c)]);
        return clean.Length <= 200 ? clean : clean[..200] + "...";
    }
}
