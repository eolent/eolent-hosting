using System.Linq;

namespace EolentHosting.Applications.Application.Tasks;

/// <summary>Why a task or a deployment did not succeed, as far as the Console says it; the operator has codes of its own.</summary>
public static class OperatorTaskErrors
{
    /// <summary>The operator went silent; how the task ended is unknown (T5, T6).</summary>
    public const string Lost = "Applications.Tasks.Lost";

    /// <summary>The task it needed did not succeed (T3).</summary>
    public const string RequiredFailed = "Applications.Tasks.RequiredFailed";

    /// <summary>A newer request took its place (D2).</summary>
    public const string Superseded = "Applications.Tasks.Superseded";

    /// <summary>A person cancelled it (D8).</summary>
    public const string CancelledByPerson = "Applications.Tasks.Cancelled";

    /// <summary>The task has ended, or another claim holds it: the answer to a late heartbeat or result (T5).</summary>
    public const string Ended = "Applications.Tasks.Ended";

    /// <summary>Whether the operator may report this: three parts of letters, so that it can be looked up and never carries text of an application.</summary>
    public static bool IsCode(string? code)
        => code is { Length: <= 100 } && code.Split('.') is { Length: 3 } parts && parts.All(static p => p.Length > 0 && char.IsAsciiLetterUpper(p[0]) && p.All(char.IsAsciiLetterOrDigit));
}
