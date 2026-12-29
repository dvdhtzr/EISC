using EI.Data;

namespace EI.Api;

/// <summary>
/// Refuses configurations that would mix demo, test and live installations or
/// weaken the HTTPS and origin checks. Demo Mode has further rules of its own
/// in <see cref="DemoModeBoundary"/>.
/// </summary>
public static class InstallationBoundary
{
    internal static string RequireSafe(
        IConfiguration configuration,
        IHostEnvironment environment,
        bool demoMode)
    {
        var dataMode = configuration["BrowserAuth:DataMode"]
            ?? "unclassified";

        if (dataMode is not ("synthetic" or "live" or "unclassified"))
            throw new InvalidOperationException(
                "BrowserAuth:DataMode must be synthetic, live or " +
                "unclassified.");

        // Kestrel adds endpoints from this section to the one that ApiHost
        // configures, without its certificate rules.
        if (configuration.GetSection("Kestrel:Endpoints")
            .GetChildren().Any())
            throw new InvalidOperationException(
                (demoMode ? "Demo Mode" : "EISC") +
                " does not allow Kestrel:Endpoints.");

        // ASP.NET Core would then believe any client's X-Forwarded-Proto and
        // X-Forwarded-Host, which the HTTPS and origin checks rely on.
        if (string.Equals(
                configuration["FORWARDEDHEADERS_ENABLED"], "true",
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "EISC does not allow ASPNETCORE_FORWARDEDHEADERS_ENABLED.");

        // Other environments show exception details to the browser.
        if (dataMode == "live" && !environment.IsProduction())
            throw new InvalidOperationException(
                "Live data requires the Production environment.");

        return dataMode;
    }

    /// <returns>Why this database may not be used, or null.</returns>
    public static string? FindProfileProblem(
        bool demoMode, string dataMode, string profile)
    {
        if (demoMode)
            return profile is DatabaseProfileProbe.Demo
                or DatabaseProfileProbe.Test
                ? null
                : "Demo Mode requires a demo database, but this one is " +
                  profile + ".";

        if (profile == DatabaseProfileProbe.Demo)
            return "A demo database can only be used in Demo Mode.";

        return (dataMode == "live") == (profile == DatabaseProfileProbe.Live)
            ? null
            : $"BrowserAuth:DataMode={dataMode} does not match this " +
              $"{profile} database.";
    }
}

/// <summary>
/// Stops the API when its database has the wrong profile. While PostgreSQL
/// cannot be reached, only the status routes and the page itself are served.
/// </summary>
internal sealed class DatabaseProfileGate(
    DatabaseProfileProbe probe,
    bool demoMode,
    string dataMode,
    IHostApplicationLifetime lifetime,
    ILogger<DatabaseProfileGate> logger) : IHostedService
{
    private volatile bool verified;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!await TryVerifyAsync(cancellationToken))
            logger.LogWarning(
                "PostgreSQL cannot be reached. Requests are refused " +
                "until the database profile is verified.");
    }

    public Task StopAsync(CancellationToken cancellationToken) =>
        Task.CompletedTask;

    private async Task<bool> TryVerifyAsync(CancellationToken ct)
    {
        if (verified)
            return true;

        string profile;

        try
        {
            profile = await probe.ReadAsync(ct);
        }
        catch (Npgsql.NpgsqlException failure) when (
            failure is not Npgsql.PostgresException || failure.IsTransient)
        {
            return false;
        }

        if (InstallationBoundary.FindProfileProblem(
                demoMode, dataMode, profile) is { } problem)
            throw new InvalidOperationException(problem);

        logger.LogInformation(
            "Database profile {Profile} verified.", profile);

        return verified = true;
    }

    internal void Install(WebApplication app) =>
        app.Use(async (http, next) =>
        {
            // No endpoint means a page asset or an unknown path.
            if (verified ||
                http.GetEndpoint() is not { } endpoint ||
                endpoint.Metadata.GetMetadata<NoDatabase>() is not null ||
                await VerifyOrStopAsync(http.RequestAborted))
            {
                try
                {
                    await next(http);
                    return;
                }
                catch (Npgsql.NpgsqlException failure) when (
                    !http.Response.HasStarted && IsUnreachable(failure))
                {
                    logger.LogWarning(
                        "PostgreSQL cannot be reached: {Reason}",
                        failure.Message);
                    http.Response.Clear();
                    http.Response.Headers["Cache-Control"] = "no-store";
                }
            }

            http.Response.StatusCode = 503;
            await http.Response.WriteAsJsonAsync(
                new { code = "database_unavailable" },
                http.RequestAborted);
        });

    // PostgreSQL stopped, is starting, or closed the connection. Every other
    // database error keeps its own handling.
    private static bool IsUnreachable(Npgsql.NpgsqlException failure) =>
        failure is not Npgsql.PostgresException error ||
        error.SqlState is "57P01" or "57P02" or "57P03" ||
        error.SqlState.StartsWith("08", StringComparison.Ordinal);

    private async Task<bool> VerifyOrStopAsync(CancellationToken ct)
    {
        try
        {
            return await TryVerifyAsync(ct);
        }
        catch (Exception failure) when (
            failure is InvalidOperationException
                or Npgsql.PostgresException)
        {
            logger.LogCritical(
                failure, "The database was refused. Stopping.");
            lifetime.StopApplication();
            return false;
        }
    }
}

/// <summary>Marks an endpoint that answers without the database.</summary>
internal sealed class NoDatabase;
