using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EI.Agents;
using EI.Api;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static readonly JsonSerializerOptions ApiJson =
        new(JsonSerializerDefaults.Web);

    private static X509Certificate2 CreateApiCertificate(
        string subject,
        bool server)
    {
        using var key = RSA.Create(2048);

        var request = new CertificateRequest(
            subject,
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(
                false, false, 0, true));

        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature |
                (server
                    ? X509KeyUsageFlags.KeyEncipherment
                    : X509KeyUsageFlags.None),
                true));

        var usages = new OidCollection();

        usages.Add(new Oid(
            server
                ? "1.3.6.1.5.5.7.3.1"
                : "1.3.6.1.5.5.7.3.2"));

        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                usages, true));

        if (server)
        {
            var san = new SubjectAlternativeNameBuilder();
            san.AddIpAddress(IPAddress.Loopback);

            request.CertificateExtensions.Add(
                san.Build());
        }

        var now = DateTimeOffset.UtcNow;

        using var generated = request.CreateSelfSigned(
            now.AddMinutes(-5),
            now.AddHours(1));

        if (server)
            return new X509Certificate2(generated);

        // SChannel requires a persisted private-key handle when a client
        // certificate is presented by HttpClientHandler on Windows.
        const string importPassword = "eisc-test-key";
        return X509CertificateLoader.LoadPkcs12(
            generated.Export(X509ContentType.Pfx, importPassword),
            importPassword,
            X509KeyStorageFlags.UserKeySet |
            X509KeyStorageFlags.PersistKeySet);
    }

    private static string Pin(X509Certificate2 certificate) =>
        certificate.GetCertHashString(
            HashAlgorithmName.SHA256);

    private static HttpClient CreateApiClient(
        Uri address,
        X509Certificate2 server,
        X509Certificate2? client)
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            CheckCertificateRevocationList = false,
            ClientCertificateOptions =
                ClientCertificateOption.Manual
        };

        if (client is not null)
            handler.ClientCertificates.Add(client);

        var serverPin = Pin(server);

        handler.ServerCertificateCustomValidationCallback =
            (_, certificate, _, errors) =>
                certificate is not null &&
                Pin(certificate) == serverPin &&
                (errors &
                    SslPolicyErrors.RemoteCertificateNameMismatch)
                    == 0;

        return new HttpClient(handler)
        {
            BaseAddress = address,
            Timeout = TimeSpan.FromSeconds(30)
        };
    }

    private static async Task<T> WithM4ApiAsync<T>(
        string password,
        Func<HttpClient, HttpClient, HttpClient, Task<T>>
            exercise,
        Func<HttpClient,HttpClient,HttpClient,HttpClient,HttpClient,Task>?
            privilegedExercise = null)
    {
        using var server = CreateApiCertificate(
            "CN=127.0.0.1", true);

        using var coordinator = CreateApiCertificate(
            "CN=EISC synthetic OSC", false);

        using var biller = CreateApiCertificate(
            "CN=EISC synthetic biller", false);

        using var supervisor = CreateApiCertificate(
            "CN=EISC synthetic supervisor", false);

        using var administrator = CreateApiCertificate(
            "CN=EISC synthetic administrator", false);

        var directory = Path.Combine(
            Path.GetTempPath(),
            "eisc-api-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        try
        {
            var pfx = Path.Combine(
                directory, "server.pfx");

            var bindings = Path.Combine(
                directory, "client-bindings.json");

            var certificatePassword =
                Guid.NewGuid().ToString("N");

            await File.WriteAllBytesAsync(
                pfx,
                server.Export(
                    X509ContentType.Pfx,
                    certificatePassword));

            await File.WriteAllTextAsync(
                bindings,
                JsonSerializer.Serialize(
                    new[]
                    {
                        new ClientCertificateBinding(
                            Pin(coordinator), "OSC-001"),

                        new ClientCertificateBinding(
                            Pin(biller), RevenueActor),

                        new ClientCertificateBinding(
                            Pin(supervisor), "M3-REVIEWER"),

                        new ClientCertificateBinding(
                            Pin(administrator), "M4-BOUNDARY-ADMIN")
                    },
                    ApiJson));

            await using var app = ApiHost.Build(
            [
                "--environment=Production",
                "--Features:AiEnabled=false",
                "--Agency:Id=" + Agency,
                "--ConnectionStrings:RuntimeDb=" +
                    Connection("eisc_m2_probe", password),
                "--Api:ServerCertificatePath=" + pfx,
                "--Api:ServerCertificatePassword=" +
                    certificatePassword,
                "--Api:ClientBindingsPath=" + bindings,
                "--Api:BindAddress=127.0.0.1",
                "--Api:Port=0"
            ]);

            using var timeout =
                new CancellationTokenSource(
                    TimeSpan.FromSeconds(30));

            await app.StartAsync(timeout.Token);

            try
            {
                var address = new Uri(app.Urls.Single());

                Check(address.Scheme == "https",
                    "Acceptance API is not using HTTPS.");

                using var coordClient =
                    CreateApiClient(
                        address, server, coordinator);

                using var billerClient =
                    CreateApiClient(
                        address, server, biller);

                using var anonymousClient =
                    CreateApiClient(
                        address, server, null);

                var result = await exercise(
                    coordClient,
                    billerClient,
                    anonymousClient);

                if (privilegedExercise is not null)
                {
                    using var supervisorClient =
                        CreateApiClient(
                            address, server, supervisor);

                    using var adminClient =
                        CreateApiClient(
                            address, server, administrator);

                    await privilegedExercise(
                        supervisorClient,
                        adminClient,
                        coordClient,
                        billerClient,
                        anonymousClient);
                }

                return result;
            }
            finally
            {
                using var stop =
                    new CancellationTokenSource(
                        TimeSpan.FromSeconds(10));

                await app.StopAsync(stop.Token);
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static async Task<(
        HttpStatusCode Status,
        string Body)> ApiPostAsync(
            HttpClient client,
            string path,
            object body,
            string? key,
            string? version)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, path);

        request.Content = JsonContent.Create(
            body, options: ApiJson);

        if (key is not null)
            request.Headers.TryAddWithoutValidation(
                "Idempotency-Key", key);

        if (version is not null)
            request.Headers.TryAddWithoutValidation(
                "If-Match", "\"" + version + "\"");

        using var response =
            await client.SendAsync(request);

        return (
            response.StatusCode,
            await response.Content.ReadAsStringAsync());
    }
}
