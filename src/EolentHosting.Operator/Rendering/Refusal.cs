using System;

namespace EolentHosting.Operator.Rendering;

/// <summary>
/// The renderer refuses to write a file for these instructions (PRD, F2 and F3). The task fails with <see cref="Code"/> and nothing is written. The message names the field and never a value:
/// it is sent to the Console as the failure of the task.
/// </summary>
public sealed class RenderRefusedException : Exception
{
    /// <summary>The failure code of every refusal of the renderer.</summary>
    public const string Code = "Operator.Render.Refused";

    /// <summary>Creates the exception.</summary>
    public RenderRefusedException()
        : this(string.Empty)
    {
    }

    /// <summary>Creates the exception for a field.</summary>
    /// <param name="field">The path of the field in the instructions, for example <c>/settings/FOO</c>.</param>
    public RenderRefusedException(string field)
        : base($"The instructions are refused at {field}.") => Field = field;

    /// <summary>Creates the exception for a field, with the exception that was its reason.</summary>
    /// <param name="field">The path of the field in the instructions.</param>
    /// <param name="innerException">The reason.</param>
    public RenderRefusedException(string field, Exception innerException)
        : base($"The instructions are refused at {field}.", innerException) => Field = field;

    /// <summary>The path of the field in the instructions.</summary>
    public string Field { get; } = string.Empty;
}
