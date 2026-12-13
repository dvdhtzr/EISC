using System.Security.Cryptography;
using System.Text.Json;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5BrowserJourneyAsync(
        string phase,
        string origin,
        string username,
        string loginPassword,
        byte[] secret,
        Func<string,Task>? checkpoint = null)
    {
        var exchange = Environment.GetEnvironmentVariable(
            "EISC_M5_BROWSER_EXCHANGE");

        // Preserve the original HTTP-only acceptance behavior.
        if (exchange is null)
            return;

        if (OperatingSystem.IsWindows())
            throw new InvalidOperationException(
                "Browser qualification requires isolated Linux.");

        Check(
            exchange == "/exchange" &&
            Directory.Exists(exchange),
            "Protected exchange directory required.");

        Check(
            phase is "evaluation-restricted"
                or "evaluation-scoped"
                or "billing"
                or "billing-correction"
                or "coordinator"
                or "recovery-uncertain"
                or "security",
            "Unknown browser journey phase.");

        Check(
            Uri.TryCreate(origin,UriKind.Absolute,out var uri) &&
            uri.Scheme == "https" &&
            uri.Host == "127.0.0.1",
            "Loopback HTTPS required.");

        const UnixFileMode shared =
            UnixFileMode.GroupRead |
            UnixFileMode.GroupWrite |
            UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead |
            UnixFileMode.OtherWrite |
            UnixFileMode.OtherExecute;

        Check(
            (File.GetUnixFileMode(exchange) & shared) == 0,
            "Exchange permissions too broad.");

        var request = Path.Combine(exchange,phase+".json");
        var result = Path.Combine(exchange,phase+".done");
        var temporary = request+".tmp";
        var step = Path.Combine(exchange,phase+".step");
        var ready = Path.Combine(exchange,phase+".ready");
        var readyTemporary = ready+".tmp";

        Check(
            !File.Exists(step) &&
            !File.Exists(ready) &&
            !File.Exists(readyTemporary),
            "Stale browser checkpoint exchange.");

        Check(
            checkpoint is null || phase=="security",
            "Unexpected privileged fixture callback.");

        Check(
            !File.Exists(request) &&
            !File.Exists(result) &&
            !File.Exists(temporary),
            "Stale browser exchange.");

        byte[]? payload = null;

        try
        {
            payload = JsonSerializer.SerializeToUtf8Bytes(new
            {
                origin,
                username,
                password = loginPassword,
                secret = Convert.ToBase64String(secret)
            });

            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous,
                UnixCreateMode =
                    UnixFileMode.UserRead |
                    UnixFileMode.UserWrite
            };

            await using (var stream =
                new FileStream(temporary,options))
            {
                await stream.WriteAsync(payload);
                await stream.FlushAsync();
            }

            CryptographicOperations.ZeroMemory(payload);

            Check(
                File.GetUnixFileMode(temporary) ==
                    (UnixFileMode.UserRead |
                     UnixFileMode.UserWrite),
                "Credential permissions invalid.");

            File.Move(temporary,request);

            using var timeout =
                new CancellationTokenSource(
                    TimeSpan.FromMinutes(8));

            while (!File.Exists(result))
            {
                if (File.Exists(step))
                {
                    Check(
                        checkpoint is not null &&
                        !File.Exists(ready) &&
                        !File.Exists(readyTemporary),
                        "Unexpected browser checkpoint.");

                    var action = (
                        await File.ReadAllTextAsync(
                            step,timeout.Token)
                    ).Trim();

                    Check(
                        action is "revoke-assignment"
                            or "expire-session",
                        "Unknown browser checkpoint.");

                    await checkpoint!(action);

                    File.Delete(step);

                    await File.WriteAllTextAsync(
                        readyTemporary,
                        action,
                        timeout.Token);

                    File.Move(readyTemporary,ready);
                }

                await Task.Delay(250,timeout.Token);
            }

            Check(
                !File.Exists(step) &&
                !File.Exists(ready) &&
                !File.Exists(readyTemporary),
                "Browser checkpoint was not consumed.");

            var status = (
                await File.ReadAllTextAsync(
                    result,timeout.Token)
            ).Trim();

            Check(
                status == "PASS",
                "Browser journey failed: "+phase);

            Console.WriteLine(
                "M5_BROWSER_JOURNEY_PASS: "+phase);
        }
        finally
        {
            if (payload is not null)
                CryptographicOperations.ZeroMemory(payload);

            foreach (var file in new[]
            {
                temporary,request,result,
                step,ready,readyTemporary
            })
            {
                if (File.Exists(file))
                    File.Delete(file);
            }
        }
    }
}
