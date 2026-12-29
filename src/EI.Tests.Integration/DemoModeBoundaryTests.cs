using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using EI.Api;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace EI.Tests.Integration;

public sealed class DemoModeBoundaryTests : IDisposable
{
    private readonly string keyPath = Path.Combine(
        Path.GetTempPath(),
        "eisc-demo-" + Guid.NewGuid().ToString("N") + ".key");

    public DemoModeBoundaryTests()
    {
        File.WriteAllBytes(
            keyPath, RandomNumberGenerator.GetBytes(32));

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(
                keyPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public void Dispose() => File.Delete(keyPath);

    // Mirrors deploy/windows-native/Start-EiscDemo.ps1.
    // No test here opens a database connection.
    private Dictionary<string, string?> LauncherSettings() =>
        new()
        {
            ["DemoMode"] = "true",
            ["ConnectionStrings:RuntimeDb"] =
                "Host=127.0.0.1;Port=1;Database=unused;" +
                "Username=unused;Password=unused",
            ["Agency:Id"] = "AGY-A",
            ["Features:AiEnabled"] = "false",
            ["Api:BindAddress"] = "127.0.0.1",
            ["Api:Port"] = "0",
            ["BrowserAuth:Enabled"] = "true",
            ["BrowserAuth:Origin"] = "http://127.0.0.1:5080",
            ["BrowserAuth:KeyPath"] = keyPath,
            ["BrowserAuth:DataMode"] = "synthetic"
        };

    private static WebApplication Build(
        Dictionary<string, string?> settings) =>
        ApiHost.Build(
            settings
                .Where(setting => setting.Value is not null)
                .Select(setting =>
                    $"--{setting.Key}={setting.Value}")
                .ToArray());

    [Theory]
    [InlineData("Api:BindAddress", null)]
    [InlineData("Api:BindAddress", "")]
    [InlineData("Api:BindAddress", "0.0.0.0")]
    [InlineData("Api:BindAddress", "192.168.1.20")]
    [InlineData("Api:BindAddress", "::")]
    [InlineData("Api:BindAddress", "localhost")]
    [InlineData("BrowserAuth:Origin", null)]
    [InlineData("BrowserAuth:Origin", "not-an-origin")]
    [InlineData("BrowserAuth:Origin", "http://192.168.1.20:5080")]
    [InlineData("BrowserAuth:Origin", "http://0.0.0.0:5080")]
    [InlineData("BrowserAuth:Origin", "http://eisc.example:5080")]
    [InlineData("BrowserAuth:Origin", "http://localhost.example:5080")]
    [InlineData("BrowserAuth:Origin", "https://127.0.0.1:5080")]
    [InlineData("BrowserAuth:DataMode", null)]
    [InlineData("BrowserAuth:DataMode", "live")]
    [InlineData("BrowserAuth:DataMode", "unclassified")]
    [InlineData("BrowserAuth:DataMode", "Synthetic")]
    [InlineData(
        "Kestrel:Endpoints:Extra:Url", "http://0.0.0.0:5081")]
    public void Unsafe_demo_configuration_is_rejected(
        string key, string? value)
    {
        var settings = LauncherSettings();
        settings[key] = value;

        var rejected = Assert.Throws<InvalidOperationException>(
            () => Build(settings));

        Assert.StartsWith("Demo Mode ", rejected.Message);
        Assert.Contains(
            key.StartsWith("Kestrel", StringComparison.Ordinal)
                ? "Kestrel:Endpoints" : key,
            rejected.Message);
    }

    [Theory]
    [InlineData("Api:BindAddress", "0.0.0.0")]
    [InlineData("BrowserAuth:Origin", "http://192.168.1.20:5080")]
    [InlineData("BrowserAuth:DataMode", "live")]
    public void Disabling_browser_auth_does_not_bypass_the_boundary(
        string key, string value)
    {
        var settings = LauncherSettings();
        settings["BrowserAuth:Enabled"] = "false";
        settings[key] = value;

        var rejected = Assert.Throws<InvalidOperationException>(
            () => Build(settings));

        Assert.StartsWith("Demo Mode ", rejected.Message);
    }

    [Theory]
    [InlineData("http://127.0.0.1:5080")]
    [InlineData("http://localhost:5080")]
    public async Task Loopback_synthetic_demo_starts_on_loopback_only(
        string origin)
    {
        var settings = LauncherSettings();
        settings["BrowserAuth:Origin"] = origin;

        await using var app = Build(settings);
        await app.StartAsync();

        try
        {
            var address = new Uri(Assert.Single(app.Urls));

            Assert.Equal("http", address.Scheme);
            Assert.Equal(
                IPAddress.Loopback, IPAddress.Parse(address.Host));

            using var client = new HttpClient
            {
                BaseAddress = address
            };

            // Port 0 differs from the configured origin, so send
            // the headers a browser at that origin would send.
            client.DefaultRequestHeaders.Host =
                new Uri(origin).Authority;
            client.DefaultRequestHeaders.Add(
                "X-EISC-Request", "browser");

            using var session = JsonDocument.Parse(
                await client.GetStringAsync("/api/installation"));

            Assert.True(session.RootElement
                .GetProperty("demoMode").GetBoolean());
            Assert.Equal(
                "synthetic",
                session.RootElement
                    .GetProperty("dataMode").GetString());

            // No database can be reached here, so its profile is unknown.
            using var refused =
                await client.GetAsync("/api/auth/session");
            Assert.Equal(
                HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public void Non_demo_startup_is_not_subject_to_the_demo_boundary(
        string? demoMode)
    {
        var settings = LauncherSettings();
        settings["DemoMode"] = demoMode;
        settings["Api:BindAddress"] = null;
        settings["BrowserAuth:Origin"] = "https://eisc.example";
        settings["BrowserAuth:DataMode"] = "live";

        // Startup proceeds to the normal certificate requirement.
        var rejected = Assert.Throws<InvalidOperationException>(
            () => Build(settings));

        Assert.Equal(
            "Required configuration missing: " +
            "Api:ClientBindingsPath",
            rejected.Message);
    }

    [Theory]
    [InlineData("BrowserAuth:DataMode", "Live",
        "BrowserAuth:DataMode must be")]
    [InlineData("Kestrel:Endpoints:Extra:Url", "http://0.0.0.0:5081",
        "EISC does not allow Kestrel:Endpoints")]
    [InlineData("FORWARDEDHEADERS_ENABLED", "true",
        "EISC does not allow ASPNETCORE_FORWARDEDHEADERS_ENABLED")]
    [InlineData("environment", "Development",
        "Live data requires the Production environment")]
    public void Unsafe_configuration_is_rejected_outside_demo_mode(
        string key, string value, string message)
    {
        var settings = LauncherSettings();
        settings["DemoMode"] = "false";
        settings["BrowserAuth:Enabled"] = "false";
        settings["BrowserAuth:DataMode"] = "live";
        settings["environment"] = "Production";
        settings[key] = value;

        var rejected = Assert.Throws<InvalidOperationException>(
            () => Build(settings));

        Assert.StartsWith(message, rejected.Message);
    }

    [Fact]
    public void Demo_mode_does_not_trust_forwarded_headers()
    {
        var settings = LauncherSettings();
        settings["FORWARDEDHEADERS_ENABLED"] = "true";

        Assert.Throws<InvalidOperationException>(() => Build(settings));
    }

    [Theory]
    [InlineData(true, "synthetic", "demo", true)]
    [InlineData(true, "synthetic", "test", true)]
    [InlineData(true, "synthetic", "live", false)]
    [InlineData(true, "synthetic", "unclassified", false)]
    [InlineData(false, "synthetic", "demo", false)]
    [InlineData(false, "synthetic", "test", true)]
    [InlineData(false, "synthetic", "unclassified", true)]
    [InlineData(false, "synthetic", "live", false)]
    [InlineData(false, "unclassified", "unclassified", true)]
    [InlineData(false, "unclassified", "live", false)]
    [InlineData(false, "live", "live", true)]
    [InlineData(false, "live", "demo", false)]
    [InlineData(false, "live", "test", false)]
    [InlineData(false, "live", "unclassified", false)]
    public void Installation_accepts_only_its_own_kind_of_database(
        bool demoMode, string dataMode, string profile, bool accepted) =>
        Assert.Equal(accepted, InstallationBoundary.FindProfileProblem(
            demoMode, dataMode, profile) is null);
}
