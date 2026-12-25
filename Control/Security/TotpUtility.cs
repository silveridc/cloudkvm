using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Control.Security;

// Pure RFC 6238 TOTP (HMAC-SHA1, 6 digits, 30-second step) implementation with zero external dependencies.
public static class TotpUtility
{
    private const string _base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string GenerateSecretBase32(int byteLength = 20)
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(Math.Clamp(byteLength, 16, 64));
        return Base32Encode(bytes);
    }

    public static string BuildOtpAuthUri(string issuer, string accountName, string secretBase32)
    {
        string safeIssuer = Uri.EscapeDataString(issuer.Trim());
        string safeAccount = Uri.EscapeDataString(accountName.Trim());
        return $"otpauth://totp/{safeIssuer}:{safeAccount}?secret={secretBase32}&issuer={safeIssuer}&algorithm=SHA1&digits=6&period=30";
    }

    public static string ComputeCode(string secretBase32, DateTimeOffset timestampUtc)
    {
        byte[] key = Base32Decode(secretBase32);
        long counter = timestampUtc.ToUnixTimeSeconds() / 30L;
        Span<byte> counterBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counterBytes, counter);

        byte[] hash = HMACSHA1.HashData(key, counterBytes);
        int offset = hash[^1] & 0x0F;
        int binary = ((hash[offset] & 0x7F) << 24)
            | ((hash[offset + 1] & 0xFF) << 16)
            | ((hash[offset + 2] & 0xFF) << 8)
            | (hash[offset + 3] & 0xFF);
        int code = binary % 1_000_000;
        return code.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static bool VerifyCode(string secretBase32, string? candidateCode, DateTimeOffset timestampUtc, int allowedDriftSteps = 1)
    {
        string trimmed = (candidateCode ?? string.Empty).Trim();
        if (trimmed.Length != 6 || !trimmed.All(char.IsAsciiDigit))
        {
            return false;
        }

        byte[] candidateBytes = Encoding.ASCII.GetBytes(trimmed);
        for (int step = -Math.Abs(allowedDriftSteps); step <= Math.Abs(allowedDriftSteps); step++)
        {
            string expected = ComputeCode(secretBase32, timestampUtc.AddSeconds(step * 30));
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), candidateBytes))
            {
                return true;
            }
        }

        return false;
    }

    public static string HashValue(string raw)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    internal static string Base32Encode(ReadOnlySpan<byte> data)
    {
        StringBuilder output = new(((data.Length * 8) + 4) / 5);
        int buffer = 0;
        int bitsLeft = 0;
        foreach (byte b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                int index = (buffer >> (bitsLeft - 5)) & 0x1F;
                bitsLeft -= 5;
                output.Append(_base32Alphabet[index]);
            }
        }

        if (bitsLeft > 0)
        {
            int index = (buffer << (5 - bitsLeft)) & 0x1F;
            output.Append(_base32Alphabet[index]);
        }

        return output.ToString();
    }

    internal static byte[] Base32Decode(string base32)
    {
        string cleaned = base32.Trim().TrimEnd('=').Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        if (cleaned.Length == 0)
        {
            throw new ArgumentException("Base32 secret must not be empty.", nameof(base32));
        }

        List<byte> result = new((cleaned.Length * 5) / 8);
        int buffer = 0;
        int bitsLeft = 0;
        foreach (char c in cleaned)
        {
            int value = _base32Alphabet.IndexOf(c, StringComparison.Ordinal);
            if (value < 0)
            {
                throw new ArgumentException("Invalid Base32 character.", nameof(base32));
            }

            buffer = (buffer << 5) | value;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                result.Add((byte)((buffer >> (bitsLeft - 8)) & 0xFF));
                bitsLeft -= 8;
            }
        }

        return result.ToArray();
    }
}
