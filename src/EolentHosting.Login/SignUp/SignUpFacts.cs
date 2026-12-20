using System;
using System.Linq;

namespace EolentHosting.Login.SignUp;

/// <summary>What a person tells us at sign-up: their name, the organisation they sign up for (null: they sign up as an individual) and the country of that organisation (of the person, for an individual). For Ukraine a region is asked as well, because some regions are occupied.</summary>
public sealed record SignUpFacts(string Name, string? Organisation, string Country, string? Region)
{
    /// <summary>The name used for list screening of the organisation: the organisation, or the person for an individual.</summary>
    public string SubjectName => Organisation ?? Name;
}

/// <summary>Why the facts of a sign-up form were not accepted. Shown to the person as a plain sentence; counted under one fixed reason.</summary>
public enum FactsError
{
    /// <summary>No name, or one that is too short or too long.</summary>
    Name,

    /// <summary>Neither an organisation nor "individual".</summary>
    Organisation,

    /// <summary>No country chosen.</summary>
    NoCountry,

    /// <summary>A country that is not on the list.</summary>
    BadCountry,

    /// <summary>A region that is not on the list (Ukraine only).</summary>
    BadRegion,
}

/// <summary>Reads and checks the facts of the sign-up form.</summary>
public static class SignUpFactsParser
{
    /// <summary>The longest name or organisation name taken.</summary>
    public const int MaxLength = 120;

    /// <summary>The regions of Ukraine that the form offers; the occupied ones are named in <see cref="OccupiedRegions"/>. <c>other</c> is the rest of Ukraine.</summary>
    public static readonly string[] UkraineRegions = ["crimea", "sevastopol", "donetsk", "luhansk", "zaporizhzhia", "kherson", "other"];

    /// <summary>The regions that are occupied: a sign-up that names one is refused like a blocked country.</summary>
    public static readonly string[] OccupiedRegions = ["crimea", "sevastopol", "donetsk", "luhansk", "zaporizhzhia", "kherson"];

    /// <summary>Checks the form values. <paramref name="individual"/> is the "individual" box.</summary>
    public static (SignUpFacts? Facts, FactsError? Error) Parse(string? name, string? organisation, bool individual, string? country, string? region)
    {
        var person = Clean(name);
        if (person is null or { Length: < 2 })
        {
            return (null, FactsError.Name);
        }

        var org = Clean(organisation);
        if (individual == (org is not null))
        {
            // Both or neither.
            return (null, FactsError.Organisation);
        }

        if (string.IsNullOrWhiteSpace(country))
        {
            return (null, FactsError.NoCountry);
        }

        var code = Countries.Normalize(country);
        if (code is null)
        {
            return (null, FactsError.BadCountry);
        }

        string? cleanRegion = null;
        if (code == "UA")
        {
            cleanRegion = region?.Trim().ToLowerInvariant();
            if (cleanRegion is null || !UkraineRegions.Contains(cleanRegion, StringComparer.Ordinal))
            {
                return (null, FactsError.BadRegion);
            }
        }

        return (new SignUpFacts(person, org, code, cleanRegion), null);
    }

    // Trimmed, inner white space collapsed, no control characters; null when empty or too long.
    private static string? Clean(string? text)
    {
        if (text is null)
        {
            return null;
        }

        var cleaned = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return cleaned.Length is 0 or > MaxLength || cleaned.Any(char.IsControl) ? null : cleaned;
    }
}
