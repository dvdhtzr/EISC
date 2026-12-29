using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EI.Agents;
using EI.Data.Authentication;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Prepares what tests/interactive needs before its browser opens: the first
    // administrator, which the browser may not create, and files for HTTPS.
    // Main has already refused a database that is not labelled test.
    private static async Task PrepareM16InteractiveAsync(string password)
    {
        var directory = RequiredEnvironment("EISC_INTERACTIVE_DIRECTORY");
        var adminPassword = RequiredEnvironment("EISC_INTERACTIVE_ADMIN_PASSWORD");
        var adminSecret = Convert.FromBase64String(
            RequiredEnvironment("EISC_INTERACTIVE_ADMIN_SECRET"));

        Check(Directory.Exists(directory), "Interactive work folder required.");

        var key = RandomNumberGenerator.GetBytes(32);
        var keyPath = Path.Combine(directory, "browser.key");
        await File.WriteAllBytesAsync(keyPath, key);

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(keyPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var certificatePassword =
            RequiredEnvironment("EISC_INTERACTIVE_CERTIFICATE_PASSWORD");

        using var server = CreateApiCertificate("CN=127.0.0.1", true);
        using var client = CreateApiCertificate("CN=EISC unused operator", false);

        await File.WriteAllBytesAsync(
            Path.Combine(directory, "server.pfx"),
            server.Export(X509ContentType.Pfx, certificatePassword));

        await File.WriteAllTextAsync(
            Path.Combine(directory, "server.pem"),
            server.ExportCertificatePem());

        await WriteBrowserCertificateAsync(directory, certificatePassword);

        await File.WriteAllTextAsync(
            Path.Combine(directory, "client-bindings.json"),
            JsonSerializer.Serialize(new[]
            {
                new ClientCertificateBinding(Pin(client), "LOCAL-OPERATOR-001")
            }, ApiJson));

        await LocalAccountProvisioner.ProvisionAsync(
            Connection("postgres", password), Agency,
            "M16-ADMIN", "m16-admin", "admin",
            adminPassword, adminSecret, key);

        CryptographicOperations.ZeroMemory(key);
        CryptographicOperations.ZeroMemory(adminSecret);
        Console.WriteLine("M16_INTERACTIVE_FIXTURE_READY");
    }

    // The browser meets this certificate, not the one of the API. The harness
    // explains why. It is PEM because Node.js cannot read every PFX of Windows.
    private static async Task WriteBrowserCertificateAsync(
        string directory, string password)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());

        var now = DateTimeOffset.UtcNow;
        using var certificate =
            request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));

        await File.WriteAllTextAsync(
            Path.Combine(directory, "browser.pem"),
            certificate.ExportCertificatePem());
        await File.WriteAllTextAsync(
            Path.Combine(directory, "browser-key.pem"),
            key.ExportEncryptedPkcs8PrivateKeyPem(password,
                new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc,
                    HashAlgorithmName.SHA256, 100_000)));
    }
}
