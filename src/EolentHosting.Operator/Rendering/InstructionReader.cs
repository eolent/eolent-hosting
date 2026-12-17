using System.Text.Json;
using System.Text.Json.Serialization;

namespace EolentHosting.Operator.Rendering;

/// <summary>
/// Reads the instructions of a task strictly (PRD, F2): a field that the record of the Contracts does not have is refused, naming the field, instead of being dropped without a word. What the Console can say is
/// the record and nothing more.
/// </summary>
public static class InstructionReader
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    /// <summary>Reads the instructions as the record <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The record of the Contracts that the kind of task uses.</typeparam>
    /// <param name="instructions">What the claim carried.</param>
    /// <exception cref="RenderRefusedException">The instructions have a field that the record has not, or are not of its form.</exception>
    public static T Read<T>(JsonElement instructions)
        where T : class
    {
        try
        {
            return instructions.Deserialize<T>(Options) ?? throw new RenderRefusedException("/");
        }
        catch (JsonException exception)
        {
            // The path only: the message of the exception may quote what was read.
            throw new RenderRefusedException(Field(exception.Path), exception);
        }
    }

    private static string Field(string? path) => string.IsNullOrEmpty(path) || path == "$" ? "/" : path.TrimStart('$').Replace('.', '/');
}
