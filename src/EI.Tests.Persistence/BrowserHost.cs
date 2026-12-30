using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using EI.Agents;
using EI.Api;
using EI.Data.Authentication;
using Microsoft.AspNetCore.Builder;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    /// The real web service over HTTPS, with people who are signed in to it.
    private sealed class BrowserHost(WebApplication app, string directory, string origin) : IAsyncDisposable
    {
        private readonly Dictionary<string, (HttpClient Client, string? Csrf)> _clients = [];

        internal static async Task<BrowserHost> StartAsync(string password, (string Id, string Role)[] people,
            Func<Task>? beforeSignIn = null, string? blobRoot = null)
        {
            var key = RandomNumberGenerator.GetBytes(32);
            var directory = Path.Combine(Path.GetTempPath(), "eisc-browser-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var secrets = new Dictionary<string, (string Password, byte[] Secret)>();
            foreach (var (id, role) in people)
            {
                secrets[id] = (LocalCredentialCrypto.NewToken(), LocalCredentialCrypto.NewTotpSecret());
                await LocalAccountProvisioner.ProvisionAsync(Connection("postgres", password), Agency, id,
                    id.ToLowerInvariant(), role, secrets[id].Password, secrets[id].Secret, key);
            }
            if (beforeSignIn is not null) await beforeSignIn();

            using var server = CreateApiCertificate("CN=127.0.0.1", true);
            using var certificate = CreateApiCertificate("CN=EISC browser test", false);
            var pfxPassword = LocalCredentialCrypto.NewToken();
            string At(string name) => Path.Combine(directory, name);
            await File.WriteAllBytesAsync(At("server.pfx"), server.Export(X509ContentType.Pfx, pfxPassword));
            await File.WriteAllTextAsync(At("bindings.json"), JsonSerializer.Serialize(
                new[] { new ClientCertificateBinding(Pin(certificate), people[0].Id) }, ApiJson));
            await File.WriteAllBytesAsync(At("totp.key"), key);
            CryptographicOperations.ZeroMemory(key);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(At("totp.key"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var port = FreeLoopbackPort();
            var origin = $"https://127.0.0.1:{port}";
            var app = ApiHost.Build(
            [
                "--environment=Production", "--Features:AiEnabled=false", "--Agency:Id=" + Agency,
                "--ConnectionStrings:RuntimeDb=" + Connection("eisc_m2_probe", password),
                "--Api:ServerCertificatePath=" + At("server.pfx"), "--Api:ServerCertificatePassword=" + pfxPassword,
                "--Api:ClientBindingsPath=" + At("bindings.json"), "--Api:BindAddress=127.0.0.1", "--Api:Port=" + port,
                "--BrowserAuth:Enabled=true", "--BrowserAuth:Origin=" + origin,
                "--BrowserAuth:KeyPath=" + At("totp.key"), "--BrowserAuth:DataMode=synthetic",
                .. blobRoot is null ? Array.Empty<string>() : ["--Blobs:RootPath=" + blobRoot]
            ]);
            await app.StartAsync();

            var host = new BrowserHost(app, directory, origin);
            host._clients[""] = (CreateApiClient(new Uri(origin), server, null), null);
            foreach (var (id, (secretPassword, secret)) in secrets)
            {
                host._clients[id] = (CreateApiClient(new Uri(origin), server, null), null);
                var challenge = await host.SendAsync(id, "/api/auth/password",
                    new { username = id.ToLowerInvariant(), password = secretPassword });
                var session = await host.SendAsync(id, "/api/auth/mfa", new
                {
                    challengeToken = challenge.Body.GetProperty("challengeToken").GetString(),
                    code = M5Otp(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30)
                });
                host._clients[id] = (host._clients[id].Client, session.Body.GetProperty("csrfToken").GetString());
            }
            return host;
        }

        /// A body of HttpContent is sent as it is, and any other body as JSON.
        internal async Task<HttpResponseMessage> RequestAsync(string actor, string path, object? body = null,
            bool protect = true, (string Name, string Value)? header = null)
        {
            using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path);
            request.Headers.Add("X-EISC-Request", "browser");
            if (header is { } extra) request.Headers.Add(extra.Name, extra.Value);
            if (body is not null)
            {
                request.Headers.Add("Origin", origin);
                request.Content = body as HttpContent ?? JsonContent.Create(body, options: ApiJson);
                if (protect && _clients[actor].Csrf is { } csrf) request.Headers.Add("X-EISC-CSRF", csrf);
            }
            return await _clients[actor].Client.SendAsync(request);
        }

        internal static async Task<(HttpStatusCode Status, JsonElement Body)> ReadAsync(HttpResponseMessage response)
        {
            using (response)
            {
                var text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(text));
            }
        }

        internal async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(string actor, string path,
            object? body = null, bool protect = true) => await ReadAsync(await RequestAsync(actor, path, body, protect));

        internal async Task<JsonElement> ExpectAsync(HttpStatusCode expected, string actor, string path, object? body,
            string message)
        {
            var result = await SendAsync(actor, path, body);
            Check(result.Status == expected, $"{message}: {result.Status} {result.Body}");
            return result.Body;
        }

        internal async Task ConflictAsync(string code, string actor, string path, object? body)
        {
            var result = await ExpectAsync(HttpStatusCode.Conflict, actor, path, body, "Expected " + code);
            Check(result.GetProperty("code").GetString() == code, $"Expected {code}: {result}");
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var (client, _) in _clients.Values) client.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
            Directory.Delete(directory, true);
        }
    }
}
