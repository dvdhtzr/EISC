using System.Security.Cryptography;

namespace EI.Data.Authentication;

public sealed record AccountSetupChallenge(
    string ChallengeToken,
    string SetupKey);

public sealed partial class BrowserAuthenticationRepository
{
    private const int MinimumPasswordLength = 15;

    /// <summary>Hashes a password chosen for an account.</summary>
    public static string HashNewPassword(string? password)
    {
        RequireNewPassword(password);
        return LocalCredentialCrypto.HashPassword(password!);
    }

    private static void RequireNewPassword(string? password)
    {
        if (password is not { Length: >= MinimumPasswordLength })
            throw new ArgumentException(
                "Password must contain at least 15 characters.");
    }

    private sealed record OpenSetup(
        string ActorId,
        string TemporaryHash,
        string? PendingSecret);

    // The same agency and account limits as ordinary sign-in apply, so a
    // temporary password cannot be guessed faster than a permanent one.
    public Task<AccountSetupChallenge?> BeginSetupAsync(
        string? username,
        string? temporaryPassword,
        CancellationToken ct = default) =>
        Transaction<AccountSetupChallenge?>(async tx =>
    {
        if (!await Admit(tx, "password:agency", 60, 60))
            return null;

        var valid =
            username is { Length: > 0 and <= 128 }
            && temporaryPassword is { Length: > 0 and <= 1024 };

        var setup = valid
            ? await tx.Read("""
                SELECT s.actor_id,s.temporary_hash
                FROM account_setup s
                JOIN user_account u
                  ON u.agency_id=s.agency_id AND u.id=s.actor_id
                WHERE s.agency_id=@agency
                  AND u.username=@username
                  AND s.expires_at>clock_timestamp()
                """,
                r => new OpenSetup(r.GetString(0), r.GetString(1), null),
                ("agency", _agency), ("username", username!))
            : null;

        if (setup is not null && !await Admit(
            tx, "password:" + Digest(setup.ActorId), 8, 300))
        {
            return null;
        }

        var verified = LocalCredentialCrypto.VerifyPassword(
            valid ? temporaryPassword! : "invalid",
            setup?.TemporaryHash ?? _dummyHash);

        if (setup is null)
            return null;

        if (!verified)
        {
            await Audit(tx, setup.ActorId, "account_setup_rejected");
            return null;
        }

        var token = LocalCredentialCrypto.NewToken();
        var secret = LocalCredentialCrypto.NewTotpSecret();

        try
        {
            // Beginning again replaces the previous key and challenge.
            await tx.Execute("""
                UPDATE account_setup
                SET challenge_hash=@hash,
                    challenge_expires_at=clock_timestamp()+interval '10 minutes',
                    pending_secret=@secret
                WHERE agency_id=@agency AND actor_id=@actor
                """,
                ("hash", LocalCredentialCrypto.HashToken(token, "setup")!),
                ("secret", LocalCredentialCrypto.ProtectTotp(
                    _key, secret, _agency, setup.ActorId)),
                ("agency", _agency), ("actor", setup.ActorId));

            return new AccountSetupChallenge(
                token, LocalCredentialCrypto.EncodeTotpSecret(secret));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
        }
    }, ct);

    // A mistyped code can be corrected until the challenge expires or the
    // account limit is reached. Throws when the new password is unacceptable.
    public async Task<bool> CompleteSetupAsync(
        string? challengeToken,
        string? code,
        string? newPassword,
        CancellationToken ct = default)
    {
        var hash = LocalCredentialCrypto.HashToken(challengeToken, "setup");

        if (hash is null)
            return false;

        RequireNewPassword(newPassword);

        return await Transaction(async tx =>
        {
            if (!await Admit(tx, "mfa:agency", 60, 60))
                return false;

            var setup = await tx.Read("""
                SELECT actor_id,temporary_hash,pending_secret
                FROM account_setup
                WHERE agency_id=@agency
                  AND challenge_hash=@hash
                  AND challenge_expires_at>clock_timestamp()
                  AND expires_at>clock_timestamp()
                """,
                r => new OpenSetup(
                    r.GetString(0), r.GetString(1), r.GetString(2)),
                ("agency", _agency), ("hash", hash));

            if (setup is null || !await Admit(
                tx, "mfa:" + Digest(setup.ActorId), 8, 300))
            {
                return false;
            }

            if (LocalCredentialCrypto.VerifyPassword(
                newPassword!, setup.TemporaryHash))
            {
                throw new ArgumentException(
                    "The temporary password cannot be kept.");
            }

            var secret = LocalCredentialCrypto.UnprotectTotp(
                _key, setup.PendingSecret!, _agency, setup.ActorId);

            try
            {
                if (LocalCredentialCrypto.MatchTotp(
                    secret, code, DateTimeOffset.UtcNow) is null)
                {
                    await Audit(tx, setup.ActorId, "account_setup_rejected");
                    return false;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secret);
            }

            return await tx.Scalar(
                "SELECT eisc_account_complete_setup(@hash,@password)",
                ("hash", hash),
                ("password", HashNewPassword(newPassword))) is true;
        }, ct);
    }
}
