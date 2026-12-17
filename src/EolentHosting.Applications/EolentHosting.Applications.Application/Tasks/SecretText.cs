using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Settings;
using EolentHosting.Applications.Domain;

namespace EolentHosting.Applications.Application.Tasks;

/// <summary>
/// Takes the secrets of an application out of a text before it is stored (L2, and the conventions of the ERDs). The operator has done it already, with the values it was given; this is the second lock, so that a
/// fault there does not put a secret into the database.
/// </summary>
public sealed class SecretText(IApplicationPartsStore parts, RecordSecret secrets)
{
    /// <summary>Stored instead of a text that could not be checked.</summary>
    public const string NotKept = "The log was not kept: a secret of the application cannot be read, so it could not be taken out of the log.";

    /// <summary>The plain values by name. Null for one that cannot be read. Only for instructions and for taking them out of a text.</summary>
    public async Task<IReadOnlyDictionary<string, string?>> ValuesAsync(Guid applicationId, CancellationToken cancellationToken)
        => (await parts.SecretsAsync(applicationId, cancellationToken).ConfigureAwait(false)).ToDictionary(static s => s.Name, s => secrets.Reveal(ApplicationSecrets.Value, s.Id, s.ValueSecret), StringComparer.Ordinal);

    /// <summary>The end of the text, at most <see cref="Release.LogLength"/> characters, each secret value replaced by its name.</summary>
    public async Task<string?> CleanAsync(Guid applicationId, string? text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in await ValuesAsync(applicationId, cancellationToken).ConfigureAwait(false))
        {
            if (value is null)
            {
                return NotKept;
            }

            names.TryAdd(value, name);
        }

        if (names.Count > 0)
        {
            // In one pass and the longest first: a value that contains another one is replaced whole, and what was put in is not searched again.
            var any = string.Join('|', names.Keys.OrderByDescending(static v => v.Length).Select(Regex.Escape));
            text = Regex.Replace(text, any, m => $"[{names[m.Value]}]", RegexOptions.CultureInvariant);
        }

        // PostgreSQL stores no NUL.
        text = text.Replace("\0", string.Empty, StringComparison.Ordinal);
        if (text.Length > Release.LogLength)
        {
            var start = text.Length - Release.LogLength;
            text = text[(char.IsLowSurrogate(text[start]) ? start + 1 : start)..];
        }

        return text;
    }
}
