using System.Linq;

namespace EolentHosting.Login.SignUp;

/// <summary>
/// The two statements the person confirms one by one, apart from the terms. The wording of the first is fixed, and so is the sentence of the second; the second names the countries of the blocked list as it is when the person confirms,
/// and the text with the list is what is stored, together with the version of the list.
/// </summary>
public static class Statements
{
    /// <summary>The version of the wording. Raise it when a word changes: everybody is asked again.</summary>
    public const string WordingVersion = "statements-1";

    /// <summary>The first statement: sanctions lists.</summary>
    public const string First = "To the best of my knowledge, neither I nor the organisation I sign up for is on an EU, UK or US sanctions list, and the organisation is not owned or controlled by anyone who is.";

    private const string SecondStart = "The organisation is not established in, and I will not use the service in or for, any of the countries listed here";

    /// <summary>The second statement with the countries of the list (and the occupied regions of Ukraine) written out.</summary>
    public static string Second(BlockedList list)
    {
        var places = list.CountryNames.ToList();
        if (list.Regions.Count > 0)
        {
            places.Add("the occupied regions of Ukraine (Crimea and Sevastopol, Donetsk, Luhansk, Zaporizhzhia and Kherson)");
        }

        return $"{SecondStart}: {string.Join(", ", places)}.";
    }

    /// <summary>The version of the statements as the person sees them: the wording and the list.</summary>
    public static string Version(BlockedList list) => $"{WordingVersion}/{list.Version}";
}

/// <summary>Everything a person is asked to accept right now: the terms, and the two statements as they would be stored.</summary>
public sealed record AcceptanceTexts(TermsDocument Terms, string StatementsVersion, string Statement1, string Statement2)
{
    /// <summary>Builds the texts from the terms in force and the blocked list.</summary>
    public static AcceptanceTexts Of(TermsDocument terms, BlockedList list) => new(terms, Statements.Version(list), Statements.First, Statements.Second(list));
}

/// <summary>What a sign-in still has to ask a person (flags).</summary>
[System.Flags]
public enum Pending
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>The facts of the sign-up (a person with no record).</summary>
    Facts = 1,

    /// <summary>The terms, never accepted or in a new version.</summary>
    Terms = 2,

    /// <summary>The two statements, never confirmed or in a new wording or list.</summary>
    Statements = 4,
}

/// <summary>What the person ticked on the form.</summary>
public sealed record Ticks(bool Terms, bool Statement1, bool Statement2);
