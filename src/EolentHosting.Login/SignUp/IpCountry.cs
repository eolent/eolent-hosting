using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace EolentHosting.Login.SignUp;

/// <summary>The country of an IP address, as a second signal at sign-up (never a proof). Null when the address is not in the list or no list is loaded.</summary>
public interface IIpCountryLookup
{
    /// <summary>The ISO 3166-1 alpha-2 code of the address's country, or null.</summary>
    string? CountryOf(IPAddress address);
}

/// <summary>No list is loaded: no address has a country.</summary>
internal sealed class NoIpCountry : IIpCountryLookup
{
    public string? CountryOf(IPAddress address) => null;
}

/// <summary>
/// The "IP to Country Lite" list of DB-IP.com (licence Creative Commons Attribution 4.0, free to download without an account; the page and the documentation carry the attribution). A CSV file, optionally gzip-compressed, of lines
/// <c>first address,last address,country code</c>, IPv4 and IPv6 mixed. It is read whole into two sorted tables and looked up by binary search. The file is re-read when its time stamp changes (checked at most every five minutes), so a monthly download needs no restart.
/// </summary>
internal sealed class FileIpCountry(string path, TimeProvider time) : IIpCountryLookup
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(5);
    private readonly Lock _gate = new();
    private Tables _tables = Tables.Empty;
    private DateTimeOffset _checked = DateTimeOffset.MinValue;
    private DateTime _loadedStamp;

    public string? CountryOf(IPAddress address)
    {
        Refresh();
        return _tables.Lookup(address);
    }

    /// <summary>Reads a list from a stream (used by the tests and by the file loader).</summary>
    internal static Tables Read(TextReader reader)
    {
        var v4 = new List<(uint First, uint Last, string Country)>();
        var v6 = new List<(UInt128 First, UInt128 Last, string Country)>();
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split(',');
            if (parts.Length < 3 || !IPAddress.TryParse(parts[0].Trim('"'), out var first) || !IPAddress.TryParse(parts[1].Trim('"'), out var last))
            {
                continue;
            }

            var country = Countries.Normalize(parts[2].Trim('"', ' '));
            if (country is null)
            {
                continue;
            }

            if (first.AddressFamily == AddressFamily.InterNetwork && last.AddressFamily == AddressFamily.InterNetwork)
            {
                v4.Add((ToUInt(first), ToUInt(last), country));
            }
            else if (first.AddressFamily == AddressFamily.InterNetworkV6 && last.AddressFamily == AddressFamily.InterNetworkV6)
            {
                v6.Add((ToUInt128(first), ToUInt128(last), country));
            }
        }

        v4.Sort(static (a, b) => a.First.CompareTo(b.First));
        v6.Sort(static (a, b) => a.First.CompareTo(b.First));
        return new Tables([.. v4], [.. v6]);
    }

    private void Refresh()
    {
        var now = time.GetUtcNow();
        if (now - _checked < CheckEvery && _tables != Tables.Empty)
        {
            return;
        }

        lock (_gate)
        {
            if (now - _checked < CheckEvery && _tables != Tables.Empty)
            {
                return;
            }

            _checked = now;
            try
            {
                var stamp = File.GetLastWriteTimeUtc(path);
                if (stamp == _loadedStamp && _tables != Tables.Empty)
                {
                    return;
                }

                using var file = File.OpenRead(path);
                using Stream stream = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new GZipStream(file, CompressionMode.Decompress) : file;
                using var reader = new StreamReader(stream);
                _tables = Read(reader);
                _loadedStamp = stamp;
            }
            catch (IOException)
            {
                // The file is missing or being replaced: keep what is loaded (or nothing).
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (InvalidDataException)
            {
                // Not a readable list (for example a corrupt .gz): keep what is loaded and treat the signal as off.
            }
        }
    }

    private static uint ToUInt(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return (uint)((b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3]);
    }

    private static UInt128 ToUInt128(IPAddress a)
    {
        var value = UInt128.Zero;
        foreach (var b in a.GetAddressBytes())
        {
            value = (value << 8) | b;
        }

        return value;
    }

    internal sealed class Tables((uint First, uint Last, string Country)[] v4, (UInt128 First, UInt128 Last, string Country)[] v6)
    {
        public static Tables Empty { get; } = new([], []);

        public int Count => v4.Length + v6.Length;

        public string? Lookup(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                var value = ToUInt(address);
                var index = Search(v4.Length, i => v4[i].First <= value);
                return index >= 0 && value <= v4[index].Last ? v4[index].Country : null;
            }

            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var value = ToUInt128(address);
                var index = Search(v6.Length, i => v6[i].First <= value);
                return index >= 0 && value <= v6[index].Last ? v6[index].Country : null;
            }

            return null;
        }

        // The last index whose range starts at or before the value; -1 when none does.
        private static int Search(int length, Func<int, bool> startsBefore)
        {
            int low = 0, high = length - 1, found = -1;
            while (low <= high)
            {
                var mid = (low + high) >>> 1;
                if (startsBefore(mid))
                {
                    found = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return found;
        }
    }
}
