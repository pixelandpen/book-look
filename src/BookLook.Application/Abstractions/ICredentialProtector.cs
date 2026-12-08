using BookLook.Domain.Enums;

namespace BookLook.Application.Abstractions;

/// <summary>
/// Authenticated encryption (AES-256-GCM with per-tenant/purpose HKDF subkeys and AEAD associated data)
/// and keyed HMAC-SHA256 hashing for library credentials, TOTP secrets, and one-time security tokens.
/// </summary>
public interface ICredentialProtector
{
    /// <summary>Encrypts a secret bound to a specific tenant/purpose context (AEAD v2 envelope).</summary>
    string Protect(string plaintext, string purposeContext);

    /// <summary>Decrypts a secret verifying its tenant/purpose context (supports v2 AEAD and legacy v1 envelopes).</summary>
    string Unprotect(string ciphertext, string purposeContext);

    /// <summary>Encrypts using the default global context (retained for backward compatibility).</summary>
    string Protect(string plaintext);

    /// <summary>Decrypts using the default global context.</summary>
    string Unprotect(string ciphertext);

    /// <summary>Computes a tenant-scoped keyed HMAC-SHA256 hash of a library card number for duplicate detection without cross-family correlation.</summary>
    string ComputeCardHash(Guid familyId, LibrarySystem librarySystem, string cardNumber);

    /// <summary>Computes a non-tenant-scoped card hash (retained for backward compatibility).</summary>
    string ComputeCardHash(LibrarySystem librarySystem, string cardNumber);

    /// <summary>Computes a purpose-separated keyed HMAC-SHA256 hash for recovery codes, verification tokens, and invite tokens.</summary>
    string ComputeTokenHash(string rawToken, string purpose);

    string MaskCardNumber(string cardNumber);
}
