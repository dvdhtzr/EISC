using System.Security.Cryptography;
using System.Text;
using EI.Data.Authentication;

namespace EI.Agents;

/// <summary>
/// The single in-memory session of loopback Demo Mode. It starts signed in,
/// ends on sign-out, and restarts with demo/demo or an API restart. Changes
/// require the token issued to the page, as they do outside Demo Mode.
/// </summary>
public sealed class DemoSession
{
    private volatile string? _csrfToken = NewToken();

    /// <summary>Null while signed out.</summary>
    public string? CsrfToken => _csrfToken;

    public void SignIn() => _csrfToken ??= NewToken();

    public bool SignOut(string? csrfToken)
    {
        if (Validate(csrfToken, mutation: true) is null)
            return false;

        _csrfToken = null;
        return true;
    }

    public BrowserAccount? Validate(string? csrfToken, bool mutation)
    {
        var expected = _csrfToken;

        if (expected is null ||
            (mutation && (csrfToken is null ||
                !CryptographicOperations.FixedTimeEquals(
                    Encoding.UTF8.GetBytes(expected),
                    Encoding.UTF8.GetBytes(csrfToken)))))
            return null;

        return new BrowserAccount(
            DemoIdentity.ActorId,
            DemoIdentity.AgencyId,
            DemoIdentity.Roles);
    }

    private static string NewToken() =>
        Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
}
