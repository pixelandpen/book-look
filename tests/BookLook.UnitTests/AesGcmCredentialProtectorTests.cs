using System.Security.Cryptography;
using BookLook.Domain.Enums;
using BookLook.Infrastructure.Security;

namespace BookLook.UnitTests;

public sealed class AesGcmCredentialProtectorTests
{
    private static AesGcmCredentialProtector CreateProtector(byte seed = 42)
    {
        var key = Enumerable.Repeat(seed, 32).ToArray();
        return AesGcmCredentialProtector.FromMasterKey(key);
    }

    [Fact]
    public void ProtectAndUnprotect_RoundTripsSuccessfully_WithUniqueNonces()
    {
        var protector = CreateProtector();
        const string secret = "29123000987654";

        var cipher1 = protector.Protect(secret);
        var cipher2 = protector.Protect(secret);

        Assert.NotEqual(secret, cipher1);
        Assert.NotEqual(cipher1, cipher2); // Random 96-bit nonce per call
        Assert.StartsWith("v1:", cipher1, StringComparison.Ordinal);
        Assert.Equal(secret, protector.Unprotect(cipher1));
        Assert.Equal(secret, protector.Unprotect(cipher2));
    }

    [Fact]
    public void ProtectV2WithTenantContext_RejectsWrongTenantOrWrongFieldPurpose()
    {
        var protector = CreateProtector();
        var familyA = Guid.CreateVersion7();
        var familyB = Guid.CreateVersion7();

        var contextA = $"family:{familyA:N}:member:pin";
        var contextB = $"family:{familyB:N}:member:pin";
        var contextOtherField = $"family:{familyA:N}:member:card";

        var cipher = protector.Protect("super-secret-pin", contextA);
        Assert.StartsWith("v2:", cipher, StringComparison.Ordinal);
        Assert.Equal("super-secret-pin", protector.Unprotect(cipher, contextA));

        // Copying ciphertext to another family or another column fails AEAD tag check
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(cipher, contextB));
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(cipher, contextOtherField));
    }

    [Fact]
    public void Unprotect_ThrowsCryptographicException_WhenCiphertextTampered()
    {
        var protector = CreateProtector();
        var cipher = protector.Protect("super-secret-pin-1234", "family:test:pin");
        var parts = cipher.Split(':');
        var bytes = Convert.FromBase64String(parts[3]);
        bytes[0] ^= 0xFF;
        var tampered = $"{parts[0]}:{parts[1]}:{parts[2]}:{Convert.ToBase64String(bytes)}";

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(tampered, "family:test:pin"));
    }

    [Fact]
    public void Unprotect_ThrowsCryptographicException_WithDifferentMasterKey()
    {
        var protectorA = CreateProtector(1);
        var protectorB = CreateProtector(2);
        var cipher = protectorA.Protect("1234", "family:test:pin");

        Assert.ThrowsAny<CryptographicException>(() => protectorB.Unprotect(cipher, "family:test:pin"));
    }

    [Fact]
    public void ComputeCardHash_IsDeterministicNormalizedAndIsolatedPerFamily()
    {
        var protector = CreateProtector();
        var familyA = Guid.CreateVersion7();
        var familyB = Guid.CreateVersion7();

        var hash1 = protector.ComputeCardHash(familyA, LibrarySystem.Kpl, "29123 0001-2345");
        var hash2 = protector.ComputeCardHash(familyA, LibrarySystem.Kpl, "2912300012345");
        var hashWpl = protector.ComputeCardHash(familyA, LibrarySystem.Wpl, "2912300012345");
        var hashOtherFamily = protector.ComputeCardHash(familyB, LibrarySystem.Kpl, "2912300012345");

        Assert.Equal(hash1, hash2);
        Assert.NotEqual(hash1, hashWpl);
        Assert.NotEqual(hash1, hashOtherFamily);
    }

    [Theory]
    [InlineData("29123000987654", "••••7654")]
    [InlineData("29123-9999", "••••9999")]
    [InlineData("123", "••••")]
    public void MaskCardNumber_HidesAllButLastFourDigits(string raw, string expected)
    {
        var protector = CreateProtector();
        Assert.Equal(expected, protector.MaskCardNumber(raw));
    }
}
