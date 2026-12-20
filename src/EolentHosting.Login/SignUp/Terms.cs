using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace EolentHosting.Login.SignUp;

/// <summary>The terms of service a person accepts: the text and its version.</summary>
public sealed record TermsDocument(string Text, string Version);

/// <summary>Where the terms come from. Null: there are no terms in force, so nobody can sign up and nobody is asked to accept anything.</summary>
public interface ITermsSource
{
    /// <summary>The terms in force, or null.</summary>
    TermsDocument? Current { get; }
}

/// <summary>No file is configured: no terms in force.</summary>
internal sealed class NoTerms : ITermsSource
{
    public TermsDocument? Current => null;
}

/// <summary>
/// Reads the terms from a text file (re-read when it changes, checked every ten seconds). <b>An empty or missing file means no terms in force</b>: that is how the text stays off until it is approved. The version is the one in
/// <c>Login:TermsVersion</c> when it is set, else a fingerprint of the text, so any change of the text is a new version that everybody is asked to accept again.
/// </summary>
internal sealed class FileTermsSource(string path, string versionName, TimeProvider time) : ITermsSource
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(10);
    private readonly Lock _gate = new();
    private TermsDocument? _terms;
    private DateTimeOffset _checked = DateTimeOffset.MinValue;

    public TermsDocument? Current
    {
        get
        {
            var now = time.GetUtcNow();
            if (now - _checked >= CheckEvery)
            {
                lock (_gate)
                {
                    if (now - _checked >= CheckEvery)
                    {
                        _checked = now;
                        _terms = Load();
                    }
                }
            }

            return _terms;
        }
    }

    private TermsDocument? Load()
    {
        try
        {
            var text = File.ReadAllText(path).Trim();
            if (text.Length == 0)
            {
                return null;
            }

            var fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
            return new TermsDocument(text, string.IsNullOrWhiteSpace(versionName) ? fingerprint : versionName.Trim() + "-" + fingerprint);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // A file that is not there means no terms in force, the same as an empty one.
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A file that cannot be read right now (being replaced, a permission): the terms read last stay in force.
            return _terms;
        }
    }
}
