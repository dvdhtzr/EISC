using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace EI.Agents;

public sealed record ClientCertificateBinding(
    string Sha256,
    string ActorId);

/// <summary>
/// Locally provisioned, exact leaf-certificate trust.
///
/// The HTTP host must independently establish TLS proof of
/// private-key possession. A certificate object alone is not
/// proof of authentication.
///
/// Never populate this map from HTTP request data.
/// </summary>
public sealed class CertificateIdentityMap
{
    private readonly Dictionary<string, string> _bindings =
        new(StringComparer.OrdinalIgnoreCase);

    public CertificateIdentityMap(
        IEnumerable<ClientCertificateBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);

        foreach (var binding in bindings)
        {
            ArgumentNullException.ThrowIfNull(binding);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                binding.ActorId);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                binding.Sha256);

            if (binding.Sha256.Length != 64 ||
                !binding.Sha256.All(Uri.IsHexDigit))
                throw new ArgumentException(
                    "Certificate pin must be a SHA-256 digest.");

            if (!_bindings.TryAdd(
                    binding.Sha256, binding.ActorId))
                throw new ArgumentException(
                    "Duplicate certificate binding.");
        }
    }

    public string Resolve(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);

        var now = DateTime.UtcNow;

        if (now < certificate.NotBefore.ToUniversalTime() ||
            now >= certificate.NotAfter.ToUniversalTime())
            throw new UnauthorizedAccessException(
                "Client certificate is outside its validity period.");

        var usages = certificate.Extensions
            .OfType<X509EnhancedKeyUsageExtension>()
            .ToArray();

        if (usages.Length != 1 ||
            !usages[0].EnhancedKeyUsages.Cast<Oid>()
                .Any(x => x.Value == "1.3.6.1.5.5.7.3.2"))
            throw new UnauthorizedAccessException(
                "Client authentication usage is required.");

        var keys = certificate.Extensions
            .OfType<X509KeyUsageExtension>()
            .ToArray();

        if (keys.Length != 1 ||
            !keys[0].KeyUsages.HasFlag(
                X509KeyUsageFlags.DigitalSignature))
            throw new UnauthorizedAccessException(
                "Client signature usage is required.");

        var digest = certificate.GetCertHashString(
            HashAlgorithmName.SHA256);

        if (!_bindings.TryGetValue(digest, out var actorId))
            throw new UnauthorizedAccessException(
                "Client certificate is not registered.");

        return actorId;
    }
}