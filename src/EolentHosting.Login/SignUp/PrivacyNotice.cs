namespace EolentHosting.Login.SignUp;

/// <summary>The privacy notice shown at sign-up, from a text file like the terms: empty or missing means there is none, and sign-up stays closed.</summary>
public sealed class PrivacyNotice(ITermsSource source)
{
    /// <summary>The text, or null.</summary>
    public string? Text => source.Current?.Text;
}
