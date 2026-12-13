using System.Security.Cryptography;
using System.Text;
using EI.Data.Authentication;
using Xunit;

namespace EI.Tests.Integration;

public sealed class M5AuthenticationCoreTests
{
    [Fact]
    public void Argon2id_uses_random_salts_and_verifies_password()
    {
        const string password =
            "Synthetic test password - not an account";

        var first =
            LocalCredentialCrypto.HashPassword(password);

        var second =
            LocalCredentialCrypto.HashPassword(password);

        Assert.StartsWith(
            "$argon2id$v=19$m=65536,t=3,p=1$",
            first);

        Assert.NotEqual(first, second);

        Assert.True(
            LocalCredentialCrypto.VerifyPassword(
                password, first));

        Assert.True(
            LocalCredentialCrypto.VerifyPassword(
                password, second));

        Assert.False(
            LocalCredentialCrypto.VerifyPassword(
                "Wrong synthetic password", first));

        Assert.DoesNotContain(password, first);
    }

    [Fact]
    public void Invalid_or_unbounded_password_formats_fail_closed()
    {
        Assert.False(
            LocalCredentialCrypto.VerifyPassword(
                "test", null));

        Assert.False(
            LocalCredentialCrypto.VerifyPassword(
                "test", "placeholder"));

        Assert.False(
            LocalCredentialCrypto.VerifyPassword(
                "test",
                "$argon2id$v=19$m=999999999,t=3,p=1$bad$bad"));

        Assert.False(
            LocalCredentialCrypto.VerifyPassword(
                "test",
                "$argon2id$v=19$m=65536,t=3,p=1$bad$bad"));

        Assert.Throws<ArgumentException>(
            () => LocalCredentialCrypto.HashPassword(""));

        Assert.Throws<ArgumentException>(
            () => LocalCredentialCrypto.HashPassword(
                new string('a', 1025)));
    }

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    public void Totp_matches_rfc6238_sha1_reference_vectors(
        long unixSeconds,
        string code)
    {
        // Public RFC test vector, never an account secret.
        var secret = Encoding.ASCII.GetBytes(
            "12345678901234567890");

        var now = DateTimeOffset.FromUnixTimeSeconds(
            unixSeconds);

        Assert.Equal<long?>(
            unixSeconds / 30,
            LocalCredentialCrypto.MatchTotp(
                secret, code, now));
    }

    [Fact]
    public void Totp_has_bounded_window_and_strict_input()
    {
        var secret = Encoding.ASCII.GetBytes(
            "12345678901234567890");

        Assert.Equal<long?>(
            1L,
            LocalCredentialCrypto.MatchTotp(
                secret,
                "287082",
                DateTimeOffset.FromUnixTimeSeconds(29)));

        Assert.Equal<long?>(
            1L,
            LocalCredentialCrypto.MatchTotp(
                secret,
                "287082",
                DateTimeOffset.FromUnixTimeSeconds(60)));

        Assert.Null(
            LocalCredentialCrypto.MatchTotp(
                secret,
                "287082",
                DateTimeOffset.FromUnixTimeSeconds(90)));

        Assert.Null(
            LocalCredentialCrypto.MatchTotp(
                secret,
                "28708x",
                DateTimeOffset.FromUnixTimeSeconds(59)));

        Assert.Null(
            LocalCredentialCrypto.MatchTotp(
                secret,
                "287082 ",
                DateTimeOffset.FromUnixTimeSeconds(59)));
    }

    [Fact]
    public void Totp_secret_encryption_binds_agency_and_actor()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var secret = LocalCredentialCrypto.NewTotpSecret();

        try
        {
            var first = LocalCredentialCrypto.ProtectTotp(
                key, secret, "agency-a", "actor-a");

            var second = LocalCredentialCrypto.ProtectTotp(
                key, secret, "agency-a", "actor-a");

            Assert.NotEqual(first, second);

            var restored =
                LocalCredentialCrypto.UnprotectTotp(
                    key, first, "agency-a", "actor-a");

            Assert.Equal(secret, restored);

            CryptographicOperations.ZeroMemory(restored);

            Assert.ThrowsAny<CryptographicException>(
                () => LocalCredentialCrypto.UnprotectTotp(
                    key, first, "agency-b", "actor-a"));

            Assert.ThrowsAny<CryptographicException>(
                () => LocalCredentialCrypto.UnprotectTotp(
                    key, first, "agency-a", "actor-b"));

            var altered = Convert.FromBase64String(
                first["totp-v1:".Length..]);

            altered[^1] ^= 1;

            var tampered = "totp-v1:" +
                Convert.ToBase64String(altered);

            Assert.ThrowsAny<CryptographicException>(
                () => LocalCredentialCrypto.UnprotectTotp(
                    key, tampered, "agency-a", "actor-a"));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    [Fact]
    public void Browser_tokens_are_random_and_purpose_separated()
    {
        var token = LocalCredentialCrypto.NewToken();
        var another = LocalCredentialCrypto.NewToken();

        Assert.Equal(64, token.Length);
        Assert.NotEqual(token, another);

        var session =
            LocalCredentialCrypto.HashToken(token, "session");

        var challenge =
            LocalCredentialCrypto.HashToken(token, "challenge");

        var csrf =
            LocalCredentialCrypto.HashToken(token, "csrf");

        Assert.NotNull(session);
        Assert.Equal(64, session!.Length);

        Assert.NotEqual(token, session);
        Assert.NotEqual(session, challenge);
        Assert.NotEqual(session, csrf);
        Assert.NotEqual(challenge, csrf);

        Assert.Equal(
            session,
            LocalCredentialCrypto.HashToken(
                token, "session"));

        Assert.Null(
            LocalCredentialCrypto.HashToken(
                "invalid", "session"));

        Assert.Null(
            LocalCredentialCrypto.HashToken(
                new string('G', 64), "session"));

        Assert.Throws<ArgumentException>(
            () => LocalCredentialCrypto.HashToken(
                token, "unknown"));
    }
}
