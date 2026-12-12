using System.Security.Cryptography.X509Certificates;
using EI.Data;

namespace EI.Agents;

/// <summary>
/// Converts a transport-authenticated certificate into a
/// current, server-derived account and tool context.
///
/// Only trusted hosting code may supply the certificate.
/// The route or workflow selects the purpose.
/// </summary>
public sealed class CallContextAuthenticator(
    CertificateIdentityMap certificates,
    ScopedAccountRepository accounts)
{
    public async Task<CallContext> AuthenticateAsync(
        X509Certificate2 transportCertificate,
        ToolPurpose purpose,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(purpose))
            throw new UnauthorizedAccessException(
                "Unsupported execution purpose.");

        var actor = certificates.Resolve(transportCertificate);

        var roles = await accounts.ReadActiveRolesAsync(
            actor,
            cancellationToken);

        var context = new CallContext(
            accounts.AgencyId,
            actor,
            roles,
            purpose);

        // Reject a mismatched role before workflow admission.
        _ = context.Require(purpose);

        return context;
    }
}