using System.Text.Json.Serialization;
using EI.Agents;
using EI.Data;
using EI.Data.Authentication;

namespace EI.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountCreateBody(
    string? AccountId, string? Username, string? Role, string? TemporaryPassword);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountResetBody(string? TemporaryPassword);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountStatusBody(bool? Disabled);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountRoleBody(string? Role);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AccountIdentityBody(bool? Verified, string? Basis);

internal static class AccountAdministrationEndpoints
{
    private const string Base = "/api/admin/accounts";

    internal static void Install(
        WebApplication app,
        BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository)
    {
        Task<IResult> Run(HttpContext http, bool mutation,
            Func<RepositoryIdentity, CancellationToken, Task<string>> action) =>
            CaseAccessEndpoints.RunAsync(
                http, authenticator, mutation, action, "account");

        // Authorize first, so that only administrators can cause hashing work.
        Task<IResult> RunWithPassword(HttpContext http, string? password,
            Func<RepositoryIdentity, string, CancellationToken, Task<string>> action) =>
            Run(http, true, async (identity, ct) =>
            {
                await repository.ReadAccountsAsync(identity, ct);
                return await action(identity,
                    BrowserAuthenticationRepository.HashNewPassword(password), ct);
            });

        app.MapGet(Base, (Delegate)((HttpContext http) =>
            Run(http, false, repository.ReadAccountsAsync)));

        app.MapGet("/api/admin/history", (HttpContext http, long? before) =>
            Run(http, false, (identity, ct) =>
                repository.ReadAdministrationHistoryAsync(identity, before, ct)));

        app.MapPost(Base, (HttpContext http, AccountCreateBody body) =>
            RunWithPassword(http, body.TemporaryPassword, (identity, hash, ct) =>
                repository.CreateAccountAsync(identity, body.AccountId ?? "",
                    body.Username ?? "", body.Role ?? "", hash, ct)));

        app.MapPost(Base + "/{accountId}/reset",
            (HttpContext http, string accountId, AccountResetBody body) =>
                RunWithPassword(http, body.TemporaryPassword, (identity, hash, ct) =>
                    repository.ResetAccountAsync(identity, accountId, hash, ct)));

        app.MapPost(Base + "/{accountId}/status",
            (HttpContext http, string accountId, AccountStatusBody body) =>
                Run(http, true, (identity, ct) =>
                    repository.SetAccountDisabledAsync(identity, accountId,
                        body.Disabled ?? throw new ArgumentException("Status required."), ct)));

        app.MapPost(Base + "/{accountId}/role",
            (HttpContext http, string accountId, AccountRoleBody body) =>
                Run(http, true, (identity, ct) =>
                    repository.SetAccountRoleAsync(
                        identity, accountId, body.Role ?? "", ct)));

        app.MapPost(Base + "/{accountId}/identity",
            (HttpContext http, string accountId, AccountIdentityBody body) =>
                Run(http, true, (identity, ct) =>
                    repository.VerifyAccountIdentityAsync(identity, accountId,
                        body.Verified ?? throw new ArgumentException("Decision required."),
                        body.Basis ?? "", ct)));

        app.MapPost(Base + "/{accountId}/end-sessions",
            (HttpContext http, string accountId) =>
                Run(http, true, (identity, ct) =>
                    repository.EndAccountSessionsAsync(identity, accountId, ct)));
    }
}
