using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using BookLook.Application.Abstractions;

namespace BookLook.Infrastructure.Security;

/// <summary>
/// RFC 6238 TOTP (HMAC-SHA1, 6 digits, 30-second window, ±1 step clock-skew tolerance)
/// compatible with Apple Passwords, Google Authenticator, Microsoft Authenticator, 1Password, and Bitwarden.
/// </summary>
public sealed class TotpService : ITotpService
{
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const int StepSeconds = 30;
    private const int Digits = 6;
    private const int Modulo = 1_000_000;

    public string GenerateBase32Secret(int byteCount = 20)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(byteCount, 10);
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        try
        {
            return Base32Encode(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    public string BuildOtpAuthUri(string issuer, string accountEmail, string base32Secret)
    {
        var label = $"{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(accountEmail)}";
        return $"otpauth://totp/{label}?secret={Uri.EscapeDataString(base32Secret)}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits={Digits}&period={StepSeconds}";
    }

    public string GenerateQrCodeSvg(string otpAuthUri) =>
        QrCodeSvgGenerator.GenerateSvg(otpAuthUri);

    public bool TryValidateCode(string base32Secret, string code, DateTimeOffset now, out long matchedTimeStep)
    {
        matchedTimeStep = 0;

        var normalized = NormalizeDigits(code);
        if (normalized.Length != Digits)
        {
            return false;
        }

        var key = Base32Decode(base32Secret);
        try
        {
            var currentStep = now.ToUnixTimeSeconds() / StepSeconds;
            var providedBytes = Encoding.ASCII.GetBytes(normalized);

            // Allow ±1 step (30s) clock drift; check all three steps without early exit on mismatch
            var matched = false;
            for (var delta = -1L; delta <= 1L; delta++)
            {
                var step = currentStep + delta;
                var expected = ComputeCodeForStep(key, step);
                var expectedBytes = Encoding.ASCII.GetBytes(expected);

                if (CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes) && !matched)
                {
                    matched = true;
                    matchedTimeStep = step;
                }
            }

            return matched;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public string ComputeCode(string base32Secret, DateTimeOffset now)
    {
        var key = Base32Decode(base32Secret);
        try
        {
            var step = now.ToUnixTimeSeconds() / StepSeconds;
            return ComputeCodeForStep(key, step);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    [SuppressMessage(
        "Security",
        "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "RFC 6238 TOTP requires HMAC-SHA1 for compatibility with Apple Passwords, 1Password, and Google Authenticator; HMAC-SHA1 is not vulnerable to SHA-1 collision attacks.")]
    private static string ComputeCodeForStep(byte[] key, long timeStep)
    {
        Span<byte> counterBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counterBytes, timeStep);

        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(key, counterBytes, hash);

        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
            | (hash[offset + 1] << 16)
            | (hash[offset + 2] << 8)
            | hash[offset + 3];

        var otp = binary % Modulo;
        return otp.ToString("D6", CultureInfo.InvariantCulture);
    }

    private static string NormalizeDigits(string code) =>
        string.IsNullOrWhiteSpace(code)
            ? string.Empty
            : new([.. code.Where(char.IsAsciiDigit)]);

    internal static string Base32Encode(ReadOnlySpan<byte> data)
    {
        var outputLength = ((data.Length * 8) + 4) / 5;
        var sb = new StringBuilder(outputLength);

        var buffer = 0;
        var bitsLeft = 0;

        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;

            while (bitsLeft >= 5)
            {
                var index = (buffer >> (bitsLeft - 5)) & 0x1F;
                bitsLeft -= 5;
                sb.Append(Base32Alphabet[index]);
            }
        }

        if (bitsLeft > 0)
        {
            var index = (buffer << (5 - bitsLeft)) & 0x1F;
            sb.Append(Base32Alphabet[index]);
        }

        return sb.ToString();
    }

    internal static byte[] Base32Decode(string base32)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(base32);

        var cleaned = new string([.. base32.Trim().ToUpperInvariant().Where(c => c != '=' && !char.IsWhiteSpace(c) && c != '-')]);
        var output = new byte[cleaned.Length * 5 / 8];

        var buffer = 0;
        var bitsLeft = 0;
        var outputIndex = 0;

        foreach (var c in cleaned)
        {
            var val = Base32Alphabet.IndexOf(c);
            if (val < 0)
            {
                throw new FormatException($"Invalid Base32 character '{c}'.");
            }

            buffer = (buffer << 5) | val;
            bitsLeft += 5;

            if (bitsLeft >= 8)
            {
                output[outputIndex++] = (byte)((buffer >> (bitsLeft - 8)) & 0xFF);
                bitsLeft -= 8;
            }
        }

        return outputIndex == output.Length ? output : output[..outputIndex];
    }
}
