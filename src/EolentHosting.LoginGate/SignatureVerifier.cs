using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace EolentHosting.LoginGate;

/// <summary>Checks the <c>Zitadel-Signature</c> header (<c>t=&lt;unix seconds&gt;,v1=&lt;hex HMAC-SHA256 of "t.body"&gt;</c>) of a call from the identity provider.</summary>
internal static class SignatureVerifier
{
    public static bool IsValid(string? header, ReadOnlySpan<byte> body, string key, DateTimeOffset now, TimeSpan tolerance)
    {
        if (string.IsNullOrWhiteSpace(header) || string.IsNullOrEmpty(key))
        {
            return false;
        }

        string? timestamp = null;
        var signatures = new System.Collections.Generic.List<string>();
        foreach (var part in header.Split(','))
        {
            var pair = part.Trim().Split('=', 2);
            if (pair.Length != 2)
            {
                continue;
            }

            if (pair[0] == "t")
            {
                timestamp = pair[1];
            }
            else if (pair[0] == "v1")
            {
                signatures.Add(pair[1]);
            }
        }

        if (timestamp is null || signatures.Count == 0 || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        if ((now - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() > tolerance)
        {
            return false;
        }

        var payload = new byte[Encoding.ASCII.GetByteCount(timestamp) + 1 + body.Length];
        var written = Encoding.ASCII.GetBytes(timestamp, payload);
        payload[written] = (byte)'.';
        body.CopyTo(payload.AsSpan(written + 1));
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), payload);

        var ok = false;
        foreach (var signature in signatures)
        {
            byte[] given;
            try
            {
                given = Convert.FromHexString(signature);
            }
            catch (FormatException)
            {
                continue;
            }

            // Every candidate is compared, in constant time.
            ok |= CryptographicOperations.FixedTimeEquals(expected, given);
        }

        return ok;
    }
}
