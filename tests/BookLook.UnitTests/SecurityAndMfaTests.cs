using BookLook.Infrastructure.Security;

namespace BookLook.UnitTests;

public sealed class SecurityAndMfaTests
{
    [Fact]
    public void Pbkdf2PasswordHasher_HashesVerifiesAndUsesUniqueSalts()
    {
        var hasher = new Pbkdf2PasswordHasher();

        var hash1 = hasher.HashPassword("Correct-Horse-Battery-99!");
        var hash2 = hasher.HashPassword("Correct-Horse-Battery-99!");

        Assert.NotEqual(hash1, hash2);
        Assert.StartsWith("pbkdf2-sha512$", hash1, StringComparison.Ordinal);
        Assert.True(hasher.VerifyPassword("Correct-Horse-Battery-99!", hash1));
        Assert.True(hasher.VerifyPassword("Correct-Horse-Battery-99!", hash2));
        Assert.False(hasher.VerifyPassword("Wrong-Password-99!", hash1));
        Assert.False(hasher.VerifyPassword("Correct-Horse-Battery-99!", "tampered$hash"));
    }

    [Theory]
    // RFC 6238 Appendix B SHA-1 test vectors (secret = ASCII "12345678901234567890" -> Base32 GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ)
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    public void TotpService_MatchesOfficialRfc6238TestVectors(long unixSeconds, string expected6DigitCode)
    {
        const string rfcSecretBase32 = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
        var totp = new TotpService();
        var timestamp = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);

        var actual = totp.ComputeCode(rfcSecretBase32, timestamp);

        Assert.Equal(expected6DigitCode, actual);
        Assert.True(totp.TryValidateCode(rfcSecretBase32, expected6DigitCode, timestamp, out var matchedStep));
        Assert.Equal(unixSeconds / 30, matchedStep);
    }

    [Fact]
    public void TotpService_AllowsPlusMinusOneStepDriftAndRejectsExpiredCodes()
    {
        var totp = new TotpService();
        var secret = totp.GenerateBase32Secret();
        var now = new DateTimeOffset(2026, 12, 8, 12, 0, 15, TimeSpan.Zero);

        var codeAtNow = totp.ComputeCode(secret, now);

        Assert.True(totp.TryValidateCode(secret, codeAtNow, now.AddSeconds(30), out _));
        Assert.True(totp.TryValidateCode(secret, codeAtNow, now.AddSeconds(-30), out _));
        Assert.False(totp.TryValidateCode(secret, codeAtNow, now.AddSeconds(90), out _));
        Assert.False(totp.TryValidateCode(secret, "00000", now, out _));
    }

    [Fact]
    public void QrCodeSvgGenerator_ProducesValidIso18004MatrixAndSvgForOtpAuthUri()
    {
        var totp = new TotpService();
        var secret = totp.GenerateBase32Secret();
        var uri = totp.BuildOtpAuthUri("Book Look", "family@example.com", secret);

        var matrix = QrCodeSvgGenerator.EncodeMatrix(uri);
        var size = matrix.GetLength(0);

        Assert.Equal(size, matrix.GetLength(1));
        Assert.True(size >= 21 && (size - 17) % 4 == 0);

        // Top-left 7x7 finder pattern outer ring is dark, inner ring is light, 3x3 center is dark
        Assert.True(matrix[0, 0]);
        Assert.True(matrix[0, 6]);
        Assert.False(matrix[1, 1]);
        Assert.True(matrix[3, 3]);

        // Top-right and bottom-left finder centers are dark
        Assert.True(matrix[3, size - 4]);
        Assert.True(matrix[size - 4, 3]);

        // Fixed dark module at (8, size - 8)
        Assert.True(matrix[size - 8, 8]);

        var svg = totp.GenerateQrCodeSvg(uri);
        Assert.StartsWith("<svg ", svg, StringComparison.Ordinal);
        Assert.EndsWith("</svg>", svg, StringComparison.Ordinal);
        Assert.Contains("<path fill=\"#111827\" d=\"M", svg, StringComparison.Ordinal);
    }
}
