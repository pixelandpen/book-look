namespace BookLook.Application.Abstractions;

/// <summary>
/// RFC 6238 TOTP (Time-Based One-Time Password) service for Multi-Factor Authentication,
/// including offline SVG QR code generation so secrets never leave the server to third-party QR APIs.
/// </summary>
public interface ITotpService
{
    string GenerateBase32Secret(int byteCount = 20);

    string BuildOtpAuthUri(string issuer, string accountEmail, string base32Secret);

    string GenerateQrCodeSvg(string otpAuthUri);

    bool TryValidateCode(string base32Secret, string code, DateTimeOffset now, out long matchedTimeStep);

    string ComputeCode(string base32Secret, DateTimeOffset now);
}
