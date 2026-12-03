using BookLook.Domain.Enums;

namespace BookLook.Application.Abstractions;

/// <summary>
/// Authenticated encryption (AES-256-GCM) and keyed hashing for library credentials at rest.
/// </summary>
public interface ICredentialProtector
{
    string Protect(string plaintext);

    string Unprotect(string ciphertext);

    string ComputeCardHash(LibrarySystem librarySystem, string cardNumber);

    string MaskCardNumber(string cardNumber);
}
