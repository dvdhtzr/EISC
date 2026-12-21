using EI.Data.Authentication;

namespace EI.Agents;

public sealed class BrowserCallContextAuthenticator(
    BrowserAuthenticationRepository authentication,
    bool demoMode = false)
{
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

        if (demoMode)
        {
            var demo = new CallContext(
                "EISC-LOCAL", "DEMO-OPERATOR",
                ["coordinator", "supervisor", "biller"], purpose);
            _ = demo.Require(purpose);
            return demo;
        }

        var account = await authentication.ValidateAsync(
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
