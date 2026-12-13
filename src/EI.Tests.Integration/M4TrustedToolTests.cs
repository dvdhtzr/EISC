using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using EI.Agents;
using Xunit;

namespace EI.Tests.Integration;

public sealed class M4TrustedToolTests
{
    private static X509Certificate2 CreateCertificate(
        bool clientUsage = true,
        bool expired = false)
    {
        using var key = RSA.Create(2048);

        var request = new CertificateRequest(
            "CN=EISC synthetic client",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature, true));

        if (clientUsage)
        {
            var usages = new OidCollection();

            usages.Add(new Oid("1.3.6.1.5.5.7.3.2"));

            request.CertificateExtensions.Add(
                new X509EnhancedKeyUsageExtension(
                    usages, true));
        }

        var now = DateTimeOffset.UtcNow;

        return request.CreateSelfSigned(
            now.AddDays(-3),
            expired ? now.AddDays(-1) : now.AddDays(1));
    }

    private static CertificateIdentityMap Map(
        X509Certificate2 certificate) =>
        new([
            new ClientCertificateBinding(
                certificate.GetCertHashString(
                    HashAlgorithmName.SHA256),
                "OSC-001")
        ]);

    [Fact]
    public void Pinned_certificate_resolves_server_mapped_actor()
    {
        using var certificate = CreateCertificate();

        Assert.Equal(
            "OSC-001",
            Map(certificate).Resolve(certificate));
    }

    [Fact]
    public void Identical_subject_does_not_establish_identity()
    {
        using var trusted = CreateCertificate();
        using var impostor = CreateCertificate();

        Assert.Equal(trusted.Subject, impostor.Subject);

        Assert.Throws<UnauthorizedAccessException>(
            () => Map(trusted).Resolve(impostor));
    }

    [Fact]
    public void Expired_pinned_certificate_is_rejected()
    {
        using var certificate =
            CreateCertificate(expired: true);

        Assert.Throws<UnauthorizedAccessException>(
            () => Map(certificate).Resolve(certificate));
    }

    [Fact]
    public void Client_authentication_usage_is_required()
    {
        using var certificate =
            CreateCertificate(clientUsage: false);

        Assert.Throws<UnauthorizedAccessException>(
            () => Map(certificate).Resolve(certificate));
    }

    [Fact]
    public void Duplicate_identity_binding_is_rejected()
    {
        using var certificate = CreateCertificate();

        var pin = certificate.GetCertHashString(
            HashAlgorithmName.SHA256);

        Assert.Throws<ArgumentException>(() =>
            new CertificateIdentityMap([
                new ClientCertificateBinding(pin, "OSC-001"),
                new ClientCertificateBinding(pin, "OSC-002")
            ]));
    }
}