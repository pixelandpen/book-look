using System.Security.Cryptography;
using System.Text;
using BookLook.Application.Abstractions;
using BookLook.Domain.Enums;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BookLook.Infrastructure.Security;

/// <summary>
/// Encrypts library credentials and TOTP MFA secrets at rest using AES-256-GCM with per-value random 96-bit nonces.
/// Supports v2 AEAD envelopes (per-context HKDF subkey + Associated Data binding ciphertext to its tenant/purpose)
/// as well as legacy v1 envelopes for backward compatibility.
/// </summary>
public sealed class AesGcmCredentialProtector : ICredentialProtector
{
    private const string EnvelopeVersionV1 = "v1";
    private const string EnvelopeVersionV2 = "v2";
    private const int NonceLengthBytes = 12;
    private const int TagLengthBytes = 16;

    private readonly byte[] _masterKey;
    private readonly byte[] _legacyEncryptionKey;
    private readonly byte[] _hashingKey;
    private readonly byte[] _tokenHashingKey;

    public AesGcmCredentialProtector(
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger<AesGcmCredentialProtector> logger)
    {
        var configuredKey = configuration["BOOKLOOK_ENCRYPTION_KEY"]
            ?? configuration["BookLook:EncryptionKey"];

        if (!string.IsNullOrWhiteSpace(configuredKey))
        {
            _masterKey = DecodeAndValidateKey(configuredKey);
        }
        else if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            logger.LogWarning(
                "BOOKLOOK_ENCRYPTION_KEY is not configured. Using a deterministic local development key. " +
                "NEVER run in Production without setting BOOKLOOK_ENCRYPTION_KEY.");

            _masterKey = SHA256.HashData(Encoding.UTF8.GetBytes("book-look-local-development-only-key-do-not-use-in-prod"));
        }
        else
        {
            throw new InvalidOperationException(
                "BOOKLOOK_ENCRYPTION_KEY must be set to a 32-byte Base64 key in Production. " +
                "Generate one with: openssl rand -base64 32");
        }

        _legacyEncryptionKey = DeriveSubkey(_masterKey, "BookLook.Credentials.AesGcm.v1");
        _hashingKey = DeriveSubkey(_masterKey, "BookLook.Credentials.CardHash.v1");
        _tokenHashingKey = DeriveSubkey(_masterKey, "BookLook.Security.TokenHash.v1");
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

        _masterKey = [.. masterKey];
        _legacyEncryptionKey = DeriveSubkey(_masterKey, "BookLook.Credentials.AesGcm.v1");
        _hashingKey = DeriveSubkey(_masterKey, "BookLook.Credentials.CardHash.v1");
        _tokenHashingKey = DeriveSubkey(_masterKey, "BookLook.Security.TokenHash.v1");
    }

    public string Protect(string plaintext, string purposeContext)
    {
        ArgumentException.ThrowIfNullOrEmpty(plaintext);
        ArgumentException.ThrowIfNullOrWhiteSpace(purposeContext);

        var derivedKey = DeriveSubkey(_masterKey, $"BookLook.Credentials.AesGcm.v2:{purposeContext}");
        var associatedData = Encoding.UTF8.GetBytes(purposeContext);
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceLengthBytes);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagLengthBytes];

        try
        {
            using var aesGcm = new AesGcm(derivedKey, TagLengthBytes);
            aesGcm.Encrypt(nonce, plaintextBytes, ciphertext, tag, associatedData);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derivedKey);
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }

        return string.Concat(
            EnvelopeVersionV2,
            ":",
            Convert.ToBase64String(nonce),
            ":",
            Convert.ToBase64String(tag),
            ":",
            Convert.ToBase64String(ciphertext));
    }

    public string Unprotect(string ciphertext, string purposeContext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ciphertext);
        ArgumentException.ThrowIfNullOrWhiteSpace(purposeContext);

        var parts = ciphertext.Split(':');
        if (parts.Length != 4)
        {
            throw new CryptographicException("Invalid or unsupported credential ciphertext envelope.");
        }

        if (string.Equals(parts[0], EnvelopeVersionV1, StringComparison.Ordinal))
        {
            return UnprotectV1(parts);
        }

        if (!string.Equals(parts[0], EnvelopeVersionV2, StringComparison.Ordinal))
        {
            throw new CryptographicException("Invalid or unsupported credential ciphertext envelope.");
        }

        var nonce = Convert.FromBase64String(parts[1]);
        var tag = Convert.FromBase64String(parts[2]);
        var encryptedBytes = Convert.FromBase64String(parts[3]);
        var plaintextBytes = new byte[encryptedBytes.Length];
        var derivedKey = DeriveSubkey(_masterKey, $"BookLook.Credentials.AesGcm.v2:{purposeContext}");
        var associatedData = Encoding.UTF8.GetBytes(purposeContext);

        try
        {
            using var aesGcm = new AesGcm(derivedKey, TagLengthBytes);
            aesGcm.Decrypt(nonce, encryptedBytes, tag, plaintextBytes, associatedData);
            return Encoding.UTF8.GetString(plaintextBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(derivedKey);
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }
    }

    public string Protect(string plaintext)
    {
        ArgumentException.ThrowIfNullOrEmpty(plaintext);

        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceLengthBytes);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagLengthBytes];

        try
        {
            using var aesGcm = new AesGcm(_legacyEncryptionKey, TagLengthBytes);
            aesGcm.Encrypt(nonce, plaintextBytes, ciphertext, tag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }

        return string.Concat(
            EnvelopeVersionV1,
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
        if (parts.Length != 4 || !string.Equals(parts[0], EnvelopeVersionV1, StringComparison.Ordinal))
        {
            throw new CryptographicException("Invalid or unsupported credential ciphertext envelope.");
        }

        return UnprotectV1(parts);
    }

    public string ComputeCardHash(Guid familyId, LibrarySystem librarySystem, string cardNumber)
    {
        var normalized = NormalizeCardNumber(cardNumber);
        var input = $"family:{familyId:N}:{librarySystem.ShortCode()}:{normalized}";
        var mac = HMACSHA256.HashData(_hashingKey, Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(mac);
    }

    public string ComputeCardHash(LibrarySystem librarySystem, string cardNumber)
    {
        var normalized = NormalizeCardNumber(cardNumber);
        var input = $"{librarySystem.ShortCode()}:{normalized}";
        var mac = HMACSHA256.HashData(_hashingKey, Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(mac);
    }

    public string ComputeTokenHash(string rawToken, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rawToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);

        var input = $"{purpose}:{rawToken.Trim()}";
        var mac = HMACSHA256.HashData(_tokenHashingKey, Encoding.UTF8.GetBytes(input));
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

    private string UnprotectV1(string[] parts)
    {
        var nonce = Convert.FromBase64String(parts[1]);
        var tag = Convert.FromBase64String(parts[2]);
        var encryptedBytes = Convert.FromBase64String(parts[3]);
        var plaintextBytes = new byte[encryptedBytes.Length];

        try
        {
            using var aesGcm = new AesGcm(_legacyEncryptionKey, TagLengthBytes);
            aesGcm.Decrypt(nonce, encryptedBytes, tag, plaintextBytes);
            return Encoding.UTF8.GetString(plaintextBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }
    }

    private static byte[] DeriveSubkey(byte[] masterKey, string info) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, 32, info: Encoding.UTF8.GetBytes(info));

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
