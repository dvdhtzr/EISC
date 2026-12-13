using EI.Data.Authentication;

namespace EI.Agents;

public sealed class BrowserCallContextAuthenticator(
    BrowserAuthenticationRepository authentication)
{
    public async Task<CallContext> AuthenticateAsync(
        string? sessionToken,
        string? csrfToken,
        bool mutation,
        ToolPurpose purpose,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(purpose))
            throw new UnauthorizedAccessException(
                "Unsupported execution purpose.");

        var account = await authentication.ValidateAsync(
            sessionToken, csrfToken, mutation,
            cancellationToken);

        if (account is null)
            throw new UnauthorizedAccessException(
                "Browser authentication required.");

        var context = new CallContext(
            account.AgencyId,
            account.ActorId,
            account.Roles,
            purpose);

        _ = context.Require(purpose);

        return context;
    }
}
