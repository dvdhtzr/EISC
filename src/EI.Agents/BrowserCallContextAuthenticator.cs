using EI.Data.Authentication;

namespace EI.Agents;

public sealed class BrowserCallContextAuthenticator(
    BrowserAuthenticationRepository authentication,
    DemoSession? demoSession = null)
{
    public Task<BrowserAccount?> ValidateAccountAsync(
        string? sessionToken,
        string? csrfToken,
        bool mutation,
        CancellationToken cancellationToken = default) =>
        demoSession is not null
            ? Task.FromResult(
                demoSession.Validate(csrfToken, mutation))
            : authentication.ValidateAsync(
                sessionToken, csrfToken, mutation,
                cancellationToken);

    public async Task<CallContext> AuthenticateAsync(
        string? sessionToken,
        string? csrfToken,
        bool mutation,
        ToolPurpose purpose,
        CancellationToken cancellationToken = default)
    {
        return await TryAuthenticateAsync(
            sessionToken, csrfToken, mutation,
            purpose, cancellationToken)
            ?? throw new UnauthorizedAccessException(
                "Browser authentication required.");
    }

    public async Task<CallContext?> TryAuthenticateAsync(
        string? sessionToken,
        string? csrfToken,
        bool mutation,
        ToolPurpose purpose,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(purpose))
            throw new UnauthorizedAccessException(
                "Unsupported execution purpose.");

        var account = await ValidateAccountAsync(
            sessionToken, csrfToken, mutation,
            cancellationToken);

        if (account is null)
            return null;

        var context = new CallContext(
            account.AgencyId,
            account.ActorId,
            account.Roles,
            purpose);

        _ = context.Require(purpose);

        return context;
    }
}
