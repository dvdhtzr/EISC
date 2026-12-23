using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Konscious.Security.Cryptography;

namespace EI.Data.Authentication;

/// <summary>
/// Cryptographic primitives for local browser authentication.
///
/// These primitives do not authorize accounts, establish sessions,
/// enforce attempt limits, or consume MFA challenges. Those operations
/// require the persistent authentication boundary.
///
/// Existing certificate authentication does not depend on this class.
/// </summary>
public static class LocalCredentialCrypto
{
    private const int MemoryKiB = 65536;
    private const int Iterations = 3;
    private const int Parallelism = 1;
    private const int SaltLength = 16;
    private const int PasswordHashLength = 32;
    private const int MaxPasswordBytes = 1024;

    private const string PasswordPrefix =
        "$argon2id$v=19$m=65536,t=3,p=1$";

    private const int TotpSecretLength = 20;
    private const int TotpPeriodSeconds = 30;
    private const int TotpModulus = 1000000;

    private const int EncryptionKeyLength = 32;
    private const int NonceLength = 12;
    private const int TagLength = 16;
    private const string SecretPrefix = "totp-v1:";

    private static readonly UTF8Encoding StrictUtf8 =
        new(false, true);

    private static byte[] EncodePassword(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        if (password.Length == 0 ||
            password.Length > MaxPasswordBytes)
        {
            throw new ArgumentException(
                "Password length is invalid.");
        }

        var size = StrictUtf8.GetByteCount(password);

        if (size == 0 || size > MaxPasswordBytes)
        {
            throw new ArgumentException(
                "Password length is invalid.");
        }

        return StrictUtf8.GetBytes(password);
    }

    private static byte[] DerivePasswordHash(
        byte[] password,
        byte[] salt)
    {
        using var argon = new Argon2id(password)
        {
            Salt = salt,
            MemorySize = MemoryKiB,
            Iterations = Iterations,
            DegreeOfParallelism = Parallelism
        };

        return argon.GetBytes(PasswordHashLength);
    }

    private static string EncodePhcBase64(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=');

    private static byte[] DecodePhcBase64(
        string value,
        int requiredLength)
    {
        if (value.Length == 0 ||
            value.Any(c =>
                !(char.IsAsciiLetterOrDigit(c) ||
                  c is '+' or '/')))
        {
            throw new FormatException(
                "Invalid credential encoding.");
        }

        var padding = (4 - value.Length % 4) % 4;

        var bytes = Convert.FromBase64String(
            value + new string('=', padding));

        if (bytes.Length != requiredLength ||
            !string.Equals(
                EncodePhcBase64(bytes),
                value,
                StringComparison.Ordinal))
        {
            throw new FormatException(
                "Invalid credential encoding.");
        }

        return bytes;
    }

    public static string HashPassword(string password)
    {
        var input = EncodePassword(password);

        try
        {
            var salt = RandomNumberGenerator.GetBytes(
                SaltLength);

            var hash = DerivePasswordHash(input, salt);

            try
            {
                return PasswordPrefix +
                    EncodePhcBase64(salt) + "$" +
                    EncodePhcBase64(hash);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(hash);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
        }
    }

    /// <summary>
    /// Accepts only the explicitly supported bounded Argon2id
    /// format. Stored data cannot select arbitrary resource costs.
    /// </summary>
    public static bool VerifyPassword(
        string password,
        string? storedHash)
    {
        if (storedHash is null ||
            storedHash.Length > 160 ||
            !storedHash.StartsWith(
                PasswordPrefix,
                StringComparison.Ordinal))
        {
            return false;
        }

        byte[]? input = null;
        byte[]? expected = null;
        byte[]? actual = null;

        try
        {
            var fields = storedHash[
                PasswordPrefix.Length..].Split('$');

            if (fields.Length != 2)
                return false;

            var salt = DecodePhcBase64(
                fields[0], SaltLength);

            expected = DecodePhcBase64(
                fields[1], PasswordHashLength);

            input = EncodePassword(password);

            actual = DerivePasswordHash(input, salt);

            return CryptographicOperations.FixedTimeEquals(
                actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
        finally
        {
            if (input is not null)
                CryptographicOperations.ZeroMemory(input);

            if (expected is not null)
                CryptographicOperations.ZeroMemory(expected);

            if (actual is not null)
                CryptographicOperations.ZeroMemory(actual);
        }
    }

    public static byte[] NewTotpSecret() =>
        RandomNumberGenerator.GetBytes(TotpSecretLength);

    /// <summary>
    /// Base32 form that authenticator applications accept. Only ever
    /// shown once, to the person who is enrolling.
    /// </summary>
    public static string EncodeTotpSecret(
        ReadOnlySpan<byte> input)
    {
        const string alphabet =
            "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        var result = new StringBuilder();

        uint buffer=0;
        var bits=0;

        foreach (var value in input)
        {
            buffer=(buffer<<8)|value;
            bits+=8;

            while (bits>=5)
            {
                bits-=5;

                result.Append(
                    alphabet[(int)((buffer>>bits)&31)]);
            }
        }

        if (bits>0)
            result.Append(
                alphabet[(int)((buffer<<(5-bits))&31)]);

        return result.ToString();
    }

    private static void RequireTotpSecret(
        ReadOnlySpan<byte> secret)
    {
        if (secret.Length != TotpSecretLength)
            throw new ArgumentException(
                "Invalid TOTP secret length.");
    }

    private static string TotpAtStep(
        ReadOnlySpan<byte> secret,
        long step)
    {
        RequireTotpSecret(secret);

        if (step < 0)
            throw new ArgumentOutOfRangeException(
                nameof(step));

        Span<byte> counter = stackalloc byte[8];

        BinaryPrimitives.WriteInt64BigEndian(
            counter, step);

        var mac = HMACSHA1.HashData(secret, counter);

        try
        {
            var offset = mac[^1] & 0x0f;

            var binary =
                BinaryPrimitives.ReadUInt32BigEndian(
                    mac.AsSpan(offset, 4))
                & 0x7fffffffu;

            return (binary % TotpModulus).ToString(
                "D6",
                CultureInfo.InvariantCulture);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(mac);
        }
    }

    /// <summary>
    /// Checks the current 30-second interval and one interval
    /// on either side. Returns the matched counter.
    ///
    /// The caller must atomically consume the challenge and
    /// reject a counter already accepted for the account.
    /// </summary>
    public static long? MatchTotp(
        ReadOnlySpan<byte> secret,
        string? code,
        DateTimeOffset now)
    {
        RequireTotpSecret(secret);

        if (code is null ||
            code.Length != 6 ||
            code.Any(c => c is < '0' or > '9'))
        {
            return null;
        }

        var seconds = now.ToUnixTimeSeconds();

        if (seconds < 0)
            return null;

        var step = seconds / TotpPeriodSeconds;

        Span<byte> submitted = stackalloc byte[6];

        Encoding.ASCII.GetBytes(
            code.AsSpan(), submitted);

        long? matched = null;

        Span<byte> candidate = stackalloc byte[6];

        for (var offset = -1; offset <= 1; offset++)
        {
            var candidateStep = step + offset;

            if (candidateStep < 0)
                continue;

            Encoding.ASCII.GetBytes(
                TotpAtStep(secret, candidateStep).AsSpan(),
                candidate);

            if (CryptographicOperations.FixedTimeEquals(
                submitted, candidate))
            {
                // Prefer the latest matching counter.
                matched = candidateStep;
            }
        }

        CryptographicOperations.ZeroMemory(submitted);
        CryptographicOperations.ZeroMemory(candidate);

        return matched;
    }

    private static byte[] AssociatedData(
        string agencyId,
        string actorId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agencyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);

        return JsonSerializer.SerializeToUtf8Bytes(
            new[] { "eisc-totp-v1", agencyId, actorId });
    }

    /// <summary>
    /// AES-256-GCM protection bound to agency and account.
    /// The encryption key must be provisioned outside the
    /// database and outside source control.
    /// </summary>
    public static string ProtectTotp(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> secret,
        string agencyId,
        string actorId)
    {
        if (key.Length != EncryptionKeyLength)
            throw new ArgumentException(
                "Invalid encryption key length.");

        RequireTotpSecret(secret);

        var aad = AssociatedData(agencyId, actorId);

        var payload = new byte[
            NonceLength + TagLength + TotpSecretLength];

        var nonce = payload.AsSpan(0, NonceLength);
        var tag = payload.AsSpan(NonceLength, TagLength);

        var ciphertext = payload.AsSpan(
            NonceLength + TagLength);

        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(key, TagLength);

        aes.Encrypt(
            nonce, secret, ciphertext, tag, aad);

        return SecretPrefix +
            Convert.ToBase64String(payload);
    }

    public static byte[] UnprotectTotp(
        ReadOnlySpan<byte> key,
        string protectedSecret,
        string agencyId,
        string actorId)
    {
        if (key.Length != EncryptionKeyLength)
            throw new ArgumentException(
                "Invalid encryption key length.");

        ArgumentNullException.ThrowIfNull(
            protectedSecret);

        if (protectedSecret.Length > 100 ||
            !protectedSecret.StartsWith(
                SecretPrefix,
                StringComparison.Ordinal))
        {
            throw new CryptographicException(
                "Invalid protected secret.");
        }

        var payload = Convert.FromBase64String(
            protectedSecret[SecretPrefix.Length..]);

        if (payload.Length !=
            NonceLength + TagLength + TotpSecretLength)
        {
            throw new CryptographicException(
                "Invalid protected secret.");
        }

        var aad = AssociatedData(agencyId, actorId);

        var plaintext = new byte[TotpSecretLength];

        try
        {
            using var aes = new AesGcm(key, TagLength);

            aes.Decrypt(
                payload.AsSpan(0, NonceLength),
                payload.AsSpan(NonceLength + TagLength),
                payload.AsSpan(NonceLength, TagLength),
                plaintext,
                aad);

            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    /// <summary>
    /// Generates a 256-bit opaque browser token.
    /// Persist only its purpose-separated digest.
    /// </summary>
    public static string NewToken() =>
        Convert.ToHexStringLower(
            RandomNumberGenerator.GetBytes(32));

    public static string? HashToken(
        string? token,
        string purpose)
    {
        if (purpose is not (
            "session" or "challenge" or "csrf" or "setup"))
        {
            throw new ArgumentException(
                "Unsupported token purpose.");
        }

        if (token is null ||
            token.Length != 64 ||
            token.Any(c =>
                !(c is >= '0' and <= '9' or
                     >= 'a' and <= 'f')))
        {
            return null;
        }

        var input = Encoding.ASCII.GetBytes(
            "eisc-browser-v1:" + purpose + ":" + token);

        try
        {
            return Convert.ToHexStringLower(
                SHA256.HashData(input));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(input);
        }
    }
}
