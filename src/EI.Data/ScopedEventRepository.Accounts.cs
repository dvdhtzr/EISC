namespace EI.Data;

// Callers pass password hashes only. The database functions authorize the
// administrator, protect the administrator's own account and audit each change.
public sealed partial class ScopedEventRepository
{
    public Task<string> ReadAccountsAsync(
        RepositoryIdentity identity, CancellationToken ct = default) =>
        AdministrationAsync(identity,
            $"SELECT eisc_account_list({identity.ActorId})::text AS \"Value\"", ct);

    public Task<string> ReadAdministrationHistoryAsync(
        RepositoryIdentity identity, long? before, CancellationToken ct = default) =>
        AdministrationAsync(identity,
            $"SELECT eisc_account_history({identity.ActorId},{before}::bigint)::text AS \"Value\"", ct);

    public Task<string> CreateAccountAsync(
        RepositoryIdentity identity, string accountId, string username,
        string role, string temporaryHash, CancellationToken ct = default) =>
        AdministrationAsync(identity,
            $"SELECT eisc_account_create({identity.ActorId},{accountId},{username},{role},{temporaryHash})::text AS \"Value\"",
            ct);

    public Task<string> ResetAccountAsync(
        RepositoryIdentity identity, string accountId, string temporaryHash,
        CancellationToken ct = default) =>
        AdministrationAsync(identity,
            $"SELECT eisc_account_reset({identity.ActorId},{accountId},{temporaryHash})::text AS \"Value\"", ct);

    public Task<string> SetAccountDisabledAsync(
        RepositoryIdentity identity, string accountId, bool disabled,
        CancellationToken ct = default) =>
        AdministrationAsync(identity,
            $"SELECT eisc_account_set_disabled({identity.ActorId},{accountId},{disabled})::text AS \"Value\"", ct);

    public Task<string> SetAccountRoleAsync(
        RepositoryIdentity identity, string accountId, string role,
        CancellationToken ct = default) =>
        AdministrationAsync(identity,
            $"SELECT eisc_account_set_role({identity.ActorId},{accountId},{role})::text AS \"Value\"", ct);

    public Task<string> VerifyAccountIdentityAsync(
        RepositoryIdentity identity, string accountId, bool verified, string basis,
        CancellationToken ct = default) =>
        AdministrationAsync(identity,
            $"SELECT eisc_account_verify_identity({identity.ActorId},{accountId},{verified},{basis})::text AS \"Value\"", ct);

    public Task<string> EndAccountSessionsAsync(
        RepositoryIdentity identity, string accountId,
        CancellationToken ct = default) =>
        AdministrationAsync(identity,
            $"SELECT eisc_account_end_sessions({identity.ActorId},{accountId})::text AS \"Value\"", ct);
}
