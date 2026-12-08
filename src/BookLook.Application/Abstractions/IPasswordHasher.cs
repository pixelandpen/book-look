namespace BookLook.Application.Abstractions;

/// <summary>
/// Password hashing and verification (PBKDF2-HMAC-SHA512 with per-password random salt and constant-time comparison).
/// </summary>
public interface IPasswordHasher
{
    string HashPassword(string password);

    bool VerifyPassword(string password, string passwordHash);
}
