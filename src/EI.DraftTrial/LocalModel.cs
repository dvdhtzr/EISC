using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EI.DraftTrial;

public sealed record InstalledModel(string Name, string Digest);

public sealed record ModelReply(string Text, double Seconds);

public interface ILocalModel
{
    Task<InstalledModel> FindAsync(string name, CancellationToken ct);
    Task<ModelReply> DraftAsync(string model, string system, string user, JsonObject schema, CancellationToken ct);
}

/// <summary>A model problem the trial records and moves past.</summary>
public sealed class ModelFailedException(string message) : Exception(message);

/// <summary>
/// Talks to Ollama on this computer only: loopback address, no proxy, no
/// redirects, no downloads, and no "cloud" models, which a local Ollama would
/// otherwise forward to ollama.com.
/// </summary>
public sealed class LocalOllama : ILocalModel, IDisposable
{
    private const int MaximumReply = 1024 * 1024;
    private readonly HttpClient _http;

    public LocalOllama(int port, TimeSpan timeout) : this(port, timeout, new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false
    })
    { }

    internal LocalOllama(int port, TimeSpan timeout, HttpMessageHandler handler)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        _http = new HttpClient(handler)
        {
            BaseAddress = new UriBuilder(Uri.UriSchemeHttp, IPAddress.Loopback.ToString(), port).Uri,
            Timeout = timeout,
            MaxResponseContentBufferSize = MaximumReply
        };
    }

    public async Task<InstalledModel> FindAsync(string name, CancellationToken ct)
    {
        using var reply = await SendAsync(HttpMethod.Get, "api/tags", null, ct);

        foreach (var model in reply.RootElement.GetProperty("models").EnumerateArray())
        {
            string? Read(string property) =>
                model.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString() : null;

            var found = Read("name") ?? "";
            if (found != name && found != name + ":latest") continue;

            if (!string.IsNullOrEmpty(Read("remote_host")) || !string.IsNullOrEmpty(Read("remote_model")) ||
                found.EndsWith("cloud", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"{found} runs on ollama.com, not on this computer. The trial only uses local models.");

            return new InstalledModel(found, Read("digest") ?? throw new InvalidOperationException(
                "Ollama did not report a digest for " + found));
        }

        throw new InvalidOperationException(
            $"{name} is not installed in Ollama. The trial never downloads models.");
    }

    public async Task<ModelReply> DraftAsync(
        string model, string system, string user, JsonObject schema, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray(
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = user }),
            ["stream"] = false,
            ["think"] = false,
            ["format"] = schema.DeepClone(),
            ["options"] = new JsonObject
            {
                ["temperature"] = 0, ["seed"] = 7, ["num_ctx"] = 8192, ["num_predict"] = 3000
            }
        };

        var watch = Stopwatch.StartNew();
        using var reply = await SendAsync(HttpMethod.Post, "api/chat", body, ct);
        var root = reply.RootElement;

        if (root.TryGetProperty("done_reason", out var reason) && reason.GetString() == "length")
            throw new ModelFailedException("The reply was cut off.");
        if (!root.TryGetProperty("message", out var message) ||
            !message.TryGetProperty("content", out var content) ||
            string.IsNullOrWhiteSpace(content.GetString()))
            throw new ModelFailedException("The model returned nothing.");

        return new ModelReply(content.GetString()!, Math.Round(watch.Elapsed.TotalSeconds, 1));
    }

    private async Task<JsonDocument> SendAsync(
        HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        try
        {
            using var response = await _http.SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new ModelFailedException(
                    $"Ollama answered {(int)response.StatusCode}: {text[..Math.Min(text.Length, 200)]}");
            return JsonDocument.Parse(text);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ModelFailedException("The model took too long.");
        }
        catch (HttpRequestException error)
        {
            throw new ModelFailedException("Ollama could not be reached on this computer: " + error.Message);
        }
        catch (JsonException)
        {
            throw new ModelFailedException("Ollama did not return JSON.");
        }
    }

    public void Dispose() => _http.Dispose();
}
