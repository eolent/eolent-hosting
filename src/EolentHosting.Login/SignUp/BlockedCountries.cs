using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace EolentHosting.Login.SignUp;

/// <summary>The countries (and occupied regions of Ukraine) we cannot serve, as one installation setting, with a version that changes whenever the list does.</summary>
public sealed class BlockedList
{
    /// <summary>Creates the list from country codes and region keys.</summary>
    public BlockedList(IEnumerable<string> countries, IEnumerable<string> regions)
    {
        Countries = countries.Select(Countries_Normalize).Where(static c => c is not null).Select(static c => c!).ToFrozenSet(StringComparer.Ordinal);
        Regions = regions.Select(static r => r.Trim().ToLowerInvariant()).Where(static r => r.Length > 0).ToFrozenSet(StringComparer.Ordinal);
        Version = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical())))[..16];
    }

    /// <summary>The blocked country codes.</summary>
    public FrozenSet<string> Countries { get; }

    /// <summary>The blocked region keys (Ukraine).</summary>
    public FrozenSet<string> Regions { get; }

    /// <summary>A short fingerprint of the list: the same lists have the same version, and any change gives a new one.</summary>
    public string Version { get; }

    /// <summary>The countries by name, in the order of the alphabet, for the text a person confirms.</summary>
    public IReadOnlyList<string> CountryNames => [.. Countries.Select(static c => SignUp.Countries.NameOf(c)).Order(StringComparer.Ordinal)];

    /// <summary>Whether the stated country (and region) is blocked.</summary>
    public bool BlocksStated(string country, string? region) => Countries.Contains(country) || (country == "UA" && region is not null && Regions.Contains(region));

    /// <summary>Whether the country of an IP address is blocked.</summary>
    public bool BlocksIp(string? country) => country is not null && Countries.Contains(country);

    private static string? Countries_Normalize(string code) => SignUp.Countries.Normalize(code);

    private string Canonical() => string.Join(',', Countries.Order(StringComparer.Ordinal)) + ";" + string.Join(',', Regions.Order(StringComparer.Ordinal));
}

/// <summary>Where the page gets the blocked list. Null: no list (the page then refuses every sign-up: with no list we do not know what we refuse).</summary>
public interface IBlockedCountries
{
    /// <summary>The list as it is now, or null when there is none or it cannot be read.</summary>
    BlockedList? Current { get; }
}

/// <summary>
/// Reads the list from a JSON file, <c>{"countries":["RU",...],"regions":["crimea",...]}</c>, and again when the file changes (checked every ten seconds), so the list changes without a release. A file that cannot be read keeps the
/// list that was loaded before; with none loaded the answer is null.
/// </summary>
internal sealed class FileBlockedCountries(string path, TimeProvider time) : IBlockedCountries
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(10);
    private readonly Lock _gate = new();
    private BlockedList? _list;
    private DateTimeOffset _checked = DateTimeOffset.MinValue;
    private DateTime _stamp;

    public BlockedList? Current
    {
        get
        {
            var now = time.GetUtcNow();
            if (now - _checked >= CheckEvery || _list is null)
            {
                lock (_gate)
                {
                    if (now - _checked >= CheckEvery || _list is null)
                    {
                        _checked = now;
                        Load();
                    }
                }
            }

            return _list;
        }
    }

    internal static BlockedList? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("countries", out var countries) || countries.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var codes = countries.EnumerateArray().Select(static e => e.GetString() ?? string.Empty).ToList();
            if (codes.Any(static c => Countries.Normalize(c) is null))
            {
                // A code that is not a country is a typo: better no list (every sign-up refused) than a list with a silent hole.
                return null;
            }

            var regions = root.TryGetProperty("regions", out var r) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().Select(static e => e.GetString() ?? string.Empty).ToList() : [];
            return regions.Any(static x => !SignUpFactsParser.OccupiedRegions.Contains(x.Trim().ToLowerInvariant(), StringComparer.Ordinal)) ? null : new BlockedList(codes, regions);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private void Load()
    {
        try
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            if (_list is not null && stamp == _stamp)
            {
                return;
            }

            if (Parse(File.ReadAllText(path)) is { } list)
            {
                _list = list;
                _stamp = stamp;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>No file is configured: no list.</summary>
internal sealed class NoBlockedList : IBlockedCountries
{
    public BlockedList? Current => null;
}
