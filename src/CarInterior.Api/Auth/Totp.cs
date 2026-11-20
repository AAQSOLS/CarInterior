using System.Security.Cryptography;

namespace CarInterior.Api.Auth;

/// <summary>
/// RFC 6238 TOTP (SHA-1, 30 s, 6 digits), the same scheme ASP.NET Identity's authenticator provider uses, with the same
/// ±2 step tolerance. Used to confirm a NEW authenticator key while the current one stays active (safe phone switch).
/// </summary>
public static class Totp
{
    const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>A new 160-bit key in the Base32 format Identity stores (32 characters, no padding).</summary>
    public static string NewKey() => ToBase32(RandomNumberGenerator.GetBytes(20));

    public static bool Verify(string base32Key, string code, DateTimeOffset now)
    {
        if (code.Length != 6 || !int.TryParse(code, out var expected)) return false;
        var key = FromBase32(base32Key);
        var step = now.ToUnixTimeSeconds() / 30;
        var ok = false;
        for (var i = -2; i <= 2; i++)
            ok |= Compute(key, step + i) == expected; // no early exit: constant work per check
        return ok;
    }

    static int Compute(byte[] key, long counter)
    {
        var msg = BitConverter.GetBytes(counter);
        if (BitConverter.IsLittleEndian) Array.Reverse(msg);
        var hash = HMACSHA1.HashData(key, msg);
        var o = hash[^1] & 0x0f;
        var bin = ((hash[o] & 0x7f) << 24) | (hash[o + 1] << 16) | (hash[o + 2] << 8) | hash[o + 3];
        return bin % 1_000_000;
    }

    static string ToBase32(byte[] data)
    {
        var chars = new char[(data.Length * 8 + 4) / 5];
        int buffer = 0, bits = 0, n = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                chars[n++] = Alphabet[(buffer >> (bits - 5)) & 31];
                bits -= 5;
            }
        }
        if (bits > 0) chars[n++] = Alphabet[(buffer << (5 - bits)) & 31];
        return new string(chars, 0, n);
    }

    static byte[] FromBase32(string s)
    {
        s = s.Trim().TrimEnd('=').Replace(" ", "").ToUpperInvariant();
        var bytes = new List<byte>(s.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (var c in s)
        {
            var v = Alphabet.IndexOf(c);
            if (v < 0) throw new FormatException("Invalid Base32 key");
            buffer = ((buffer << 5) | v) & 0xFFFF;
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        return bytes.ToArray();
    }
}
