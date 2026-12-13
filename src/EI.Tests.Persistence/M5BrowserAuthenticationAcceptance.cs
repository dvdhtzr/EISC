using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using EI.Data.Authentication;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static string M5Otp(
        byte[] secret,
        long step)
    {
        Span<byte> counter = stackalloc byte[8];

        BinaryPrimitives.WriteInt64BigEndian(counter,step);

        var mac = HMACSHA1.HashData(secret,counter);

        return (
            (BinaryPrimitives.ReadUInt32BigEndian(
                mac.AsSpan(mac[^1]&15,4))
                &0x7fffffffu)%1000000)
            .ToString("D6",CultureInfo.InvariantCulture);
    }

    private static async Task VerifyM5BrowserAuthenticationAsync(
        NpgsqlConnection admin,
        string password)
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var secret = LocalCredentialCrypto.NewTotpSecret();
        var loginPassword = LocalCredentialCrypto.NewToken();

        const string actor = "M5-AUTH-SYNTHETIC";
        const string username = "m5-auth-synthetic";

        try
        {
            await Execute(admin,"""
                INSERT INTO person(
                    agency_id,id,kind,verified_identity,
                    display_name,created_by,created_at)
                VALUES (
                    'AGY-A','M5-AUTH-PERSON','staff',true,
                    'Synthetic Authentication Tester',
                    'SYNTHETIC-SEED',clock_timestamp());
                """);

            await using (var command = new NpgsqlCommand("""
                INSERT INTO user_account(
                    agency_id,id,person_id,username,
                    argon2_hash,totp_secret,roles,
                    created_by,created_at)
                VALUES (
                    'AGY-A',@actor,'M5-AUTH-PERSON',
                    @username,@hash,@secret,
                    ARRAY['coordinator'],
                    'SYNTHETIC-SEED',clock_timestamp());
                """,admin))
            {
                command.Parameters.AddWithValue("actor",actor);
                command.Parameters.AddWithValue("username",username);

                command.Parameters.AddWithValue(
                    "hash",
                    LocalCredentialCrypto.HashPassword(
                        loginPassword));

                command.Parameters.AddWithValue(
                    "secret",
                    LocalCredentialCrypto.ProtectTotp(
                        key,secret,Agency,actor));

                await command.ExecuteNonQueryAsync();
            }

            using var auth =
                new BrowserAuthenticationRepository(
                    Connection("eisc_m2_probe",password),
                    Agency,key);

            using var second =
                new BrowserAuthenticationRepository(
                    Connection("eisc_m2_probe",password),
                    Agency,key);

            Check(
                await auth.BeginAsync("unknown",loginPassword)
                    is null,
                "Unknown login admitted.");

            Check(
                await auth.BeginAsync(username,"wrong")
                    is null,
                "Wrong password admitted.");

            var bad = await auth.BeginAsync(
                username,loginPassword);

            Check(bad is not null,"Valid password failed.");

            Check(
                await auth.CompleteAsync(bad,"invalid")
                    is null,
                "Invalid OTP admitted.");

            Check(
                await auth.CompleteAsync(bad,"invalid")
                    is null,
                "Consumed challenge reused.");

            var challenge = await auth.BeginAsync(
                username,loginPassword);

            var replayChallenge = await auth.BeginAsync(
                username,loginPassword);

            Check(
                challenge is not null &&
                replayChallenge is not null,
                "Challenges unavailable.");

            var step =
                DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30;

            var code = M5Otp(secret,step);

            var results = await Task.WhenAll(
                auth.CompleteAsync(challenge,code),
                second.CompleteAsync(replayChallenge,code));

            Check(
                results.Count(x=>x is not null)==1,
                "Concurrent OTP replay was not rejected exactly once.");

            var tokens = results.Single(
                x=>x is not null)!;

            Check(
                await auth.CompleteAsync(challenge,code)
                    is null
                && await auth.CompleteAsync(replayChallenge,code)
                    is null,
                "Consumed MFA challenges reused.");

            var account = await second.ValidateAsync(
                tokens.SessionToken,null,false);

            Check(
                account is not null
                && account.ActorId==actor
                && account.AgencyId==Agency
                && account.Roles.SequenceEqual(
                    new[]{"coordinator"}),
                "Current account identity incorrect.");

            Check(
                await auth.ValidateAsync(
                    tokens.SessionToken,null,true)
                    is null,
                "Missing CSRF admitted.");

            Check(
                await auth.ValidateAsync(
                    tokens.SessionToken,
                    LocalCredentialCrypto.NewToken(),
                    true) is null,
                "Invalid CSRF admitted.");

            Check(
                await auth.ValidateAsync(
                    tokens.SessionToken,
                    tokens.CsrfToken,
                    true) is not null,
                "Valid CSRF rejected.");

            Check(
                await Scalar(admin,"""
                    SELECT count(*)=1
                    FROM browser_session
                    WHERE actor_id=@actor
                      AND token_hash=@hash
                      AND csrf_hash=@csrf
                    """,
                    ("actor",actor),
                    ("hash",LocalCredentialCrypto.HashToken(
                        tokens.SessionToken,"session")!),
                    ("csrf",LocalCredentialCrypto.HashToken(
                        tokens.CsrfToken,"csrf")!)) is true,
                "Persisted token digest mismatch.");

            Check(
                await Scalar(admin,"""
                    SELECT count(*)=0
                    FROM browser_session
                    WHERE token_hash=@token OR csrf_hash=@csrf
                    """,
                    ("token",tokens.SessionToken),
                    ("csrf",tokens.CsrfToken)) is true,
                "Raw token persisted.");

            using var wrongAgency =
                new BrowserAuthenticationRepository(
                    Connection("eisc_m2_probe",password),
                    "AGY-OTHER",key);

            // Check tenant isolation using a still-active session.
            Check(
                await wrongAgency.ValidateAsync(
                    tokens.SessionToken,null,false) is null,
                "Cross-agency session accepted.");

            Check(
                !await auth.LogoutAsync(
                    tokens.SessionToken,null),
                "Logout without CSRF accepted.");

            Check(
                await second.LogoutAsync(
                    tokens.SessionToken,tokens.CsrfToken),
                "Valid logout failed.");

            Check(
                await auth.ValidateAsync(
                    tokens.SessionToken,null,false) is null,
                "Revoked session accepted.");

            Console.WriteLine(
                "M5_AUTH_MFA_REPLAY_SESSION_CSRF_PASS");

            // Exercise a later permissible counter without
            // sleeping for an entire TOTP period.
            var nextChallenge = await auth.BeginAsync(
                username,loginPassword);

            Check(
                nextChallenge is not null,
                "Second login challenge unavailable.");

            var nextStep = Math.Max(
                step+1,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds()/30);

            var nextTokens = await auth.CompleteAsync(
                nextChallenge,M5Otp(secret,nextStep));

            Check(
                nextTokens is not null,
                "Later TOTP counter rejected.");

            await Execute(admin,"""
                UPDATE user_account
                SET disabled_at=clock_timestamp()
                WHERE id='M5-AUTH-SYNTHETIC'
                """);

            Check(
                await auth.ValidateAsync(
                    nextTokens!.SessionToken,null,false)
                    is null,
                "Disabled account retained session access.");

            Check(
                await auth.BeginAsync(username,loginPassword)
                    is null,
                "Disabled account admitted.");

            await Execute(admin,"""
                UPDATE user_account SET disabled_at=NULL
                WHERE id='M5-AUTH-SYNTHETIC'
                """);

            // Expire the disposable session using privileged
            // test setup, not application privileges.
            await Execute(admin,"""
                UPDATE browser_session
                SET created_at=clock_timestamp()-interval '2 hours',
                    last_seen_at=clock_timestamp()-interval '1 hour'
                WHERE actor_id='M5-AUTH-SYNTHETIC'
                  AND revoked_at IS NULL;
                """);

            Check(
                await auth.ValidateAsync(
                    nextTokens.SessionToken,null,false)
                    is null,
                "Idle-expired session accepted.");

            var expired = await auth.BeginAsync(
                username,loginPassword);

            Check(
                expired is not null,
                "Expiration challenge unavailable.");

            await Execute(admin,"""
                UPDATE browser_auth_challenge
                SET created_at=clock_timestamp()-interval '4 minutes',
                    expires_at=clock_timestamp()-interval '1 minute'
                WHERE actor_id='M5-AUTH-SYNTHETIC'
                  AND consumed_at IS NULL;
                """);

            Check(
                await auth.CompleteAsync(
                    expired,M5Otp(secret,nextStep)) is null,
                "Expired challenge accepted.");

            // Attempt limits persist across repository instances.
            for (var i=0;i<12;i++)
                await auth.BeginAsync(username,"incorrect");

            Check(
                await second.BeginAsync(
                    username,loginPassword) is null,
                "Persistent account throttle not enforced.");

            Check(
                await True(admin,"SELECT eisc_verify_audit_chain()"),
                "Authentication audit chain invalid.");

            Console.WriteLine(
                "M5_AUTH_EXPIRATION_THROTTLE_ISOLATION_PASS");

            Console.WriteLine(
                "M5_BROWSER_AUTH_PERSISTENCE_PASS");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(secret);
        }
    }
}
