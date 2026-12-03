using System.Security.Cryptography;
using System.Text;
using BookLook.Application.Abstractions;
using BookLook.Domain.Enums;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BookLook.Infrastructure.Security;

/// <summary>
/// Encrypts library credentials at rest using AES-256-GCM with per-value random 96-bit nonces
/// and HKDF-derived subkeys for encryption vs. deterministic HMAC-SHA256 card hashing.
/// </summary>
public sealed class AesGcmCredentialProtector : ICredentialProtector
{
    private const string EnvelopeVersion = "v1";
    private const int NonceLengthBytes = 12;
    private const int TagLengthBytes = 16;

    private readonly byte[] _encryptionKey;
    private readonly byte[] _hashingKey;

    public AesGcmCredentialProtector(
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger<AesGcmCredentialProtector> logger)
    {
        var configuredKey = configuration["BOOKLOOK_ENCRYPTION_KEY"]
            ?? configuration["BookLook:EncryptionKey"];

        byte[] masterKey;

        if (!string.IsNullOrWhiteSpace(configuredKey))
        {
            masterKey = DecodeAndValidateKey(configuredKey);
        }
        else if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            logger.LogWarning(
                "BOOKLOOK_ENCRYPTION_KEY is not configured. Using a deterministic local development key. " +
                "NEVER run in Production without setting BOOKLOOK_ENCRYPTION_KEY.");

            masterKey = SHA256.HashData(Encoding.UTF8.GetBytes("book-look-local-development-only-key-do-not-use-in-prod"));
        }
        else
        {
            throw new InvalidOperationException(
                "BOOKLOOK_ENCRYPTION_KEY must be set to a 32-byte Base64 key in Production. " +
                "Generate one with: openssl rand -base64 32");
        }

        _encryptionKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            masterKey,
            32,
            info: "BookLook.Credentials.AesGcm.v1"u8.ToArray());

        _hashingKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            masterKey,
            32,
            info: "BookLook.Credentials.CardHash.v1"u8.ToArray());
    }

    /// <summary>
    /// Creates an instance from an explicit 32-byte master key (used in unit tests).
    /// </summary>
    public static AesGcmCredentialProtector FromMasterKey(byte[] masterKey) => new(masterKey);

    private AesGcmCredentialProtector(byte[] masterKey)
    {
        if (masterKey.Length != 32)
        {
            throw new ArgumentException("Master key must be exactly 32 bytes (256 bits).", nameof(masterKey));
        }

        _encryptionKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            masterKey,
            32,
            info: "BookLook.Credentials.AesGcm.v1"u8.ToArray());

        _hashingKey = HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            masterKey,
            32,
            info: "BookLook.Credentials.CardHash.v1"u8.ToArray());
    }

    public string Protect(string plaintext)
    {
        ArgumentException.ThrowIfNullOrEmpty(plaintext);

        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceLengthBytes);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagLengthBytes];

        using var aesGcm = new AesGcm(_encryptionKey, TagLengthBytes);
        aesGcm.Encrypt(nonce, plaintextBytes, ciphertext, tag);

        return string.Concat(
            EnvelopeVersion,
            ":",
            Convert.ToBase64String(nonce),
            ":",
            Convert.ToBase64String(tag),
            ":",
            Convert.ToBase64String(ciphertext));
    }

    public string Unprotect(string ciphertext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ciphertext);

        var parts = ciphertext.Split(':');
        if (parts.Length != 4 || !string.Equals(parts[0], EnvelopeVersion, StringComparison.Ordinal))
        {
            throw new CryptographicException("Invalid or unsupported credential ciphertext envelope.");
        }

        var nonce = Convert.FromBase64String(parts[1]);
        var tag = Convert.FromBase64String(parts[2]);
        var encryptedBytes = Convert.FromBase64String(parts[3]);
        var plaintextBytes = new byte[encryptedBytes.Length];

        using var aesGcm = new AesGcm(_encryptionKey, TagLengthBytes);
        aesGcm.Decrypt(nonce, encryptedBytes, tag, plaintextBytes);

        return Encoding.UTF8.GetString(plaintextBytes);
    }

    public string ComputeCardHash(LibrarySystem librarySystem, string cardNumber)
    {
        var normalized = NormalizeCardNumber(cardNumber);
        var input = $"{librarySystem.ShortCode()}:{normalized}";
        var mac = HMACSHA256.HashData(_hashingKey, Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(mac);
    }

    public string MaskCardNumber(string cardNumber)
    {
        var normalized = NormalizeCardNumber(cardNumber);
        if (normalized.Length <= 4)
        {
            return new string('•', Math.Max(4, normalized.Length));
        }

        var visibleTail = normalized[^4..];
        return $"••••{visibleTail}";
    }

    private static string NormalizeCardNumber(string cardNumber) =>
        new([.. cardNumber.Trim().Where(c => !char.IsWhiteSpace(c) && c != '-')]);

    private static byte[] DecodeAndValidateKey(string base64Key)
    {
        try
        {
            var bytes = Convert.FromBase64String(base64Key.Trim());
            if (bytes.Length != 32)
            {
                throw new InvalidOperationException(
                    $"BOOKLOOK_ENCRYPTION_KEY must decode to exactly 32 bytes (256 bits), but decoded to {bytes.Length} bytes.");
            }

            return bytes;
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException(
                "BOOKLOOK_ENCRYPTION_KEY is not valid Base64. Generate one with: openssl rand -base64 32",
                ex);
        }
    }
}
