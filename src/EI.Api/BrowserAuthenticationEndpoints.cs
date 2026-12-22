using System.Security.Cryptography;
using EI.Agents;
using EI.Data;
using EI.Data.Authentication;

namespace EI.Api;

internal sealed record BrowserPasswordBody(
    string? Username,
    string? Password);

internal sealed record BrowserMfaBody(
    string? ChallengeToken,
    string? Code);

internal static class BrowserAuthenticationEndpoints
{
    private static IResult Denied() =>
        Results.Json(
            new { code = "authentication_failed" },
            statusCode: 401);

    private static string? Session(HttpContext http) =>
        http.Request.Cookies[
            BrowserRequestBoundary.SessionCookie];

    private static string? Csrf(HttpContext http) =>
        http.Request.Cookies[
            BrowserRequestBoundary.CsrfCookie];

    private static void ClearCookies(HttpContext http)
    {
        foreach (var name in new[]
        {
            BrowserRequestBoundary.SessionCookie,
            BrowserRequestBoundary.CsrfCookie
        })
        {
            http.Response.Cookies.Delete(
                name,
                BrowserRequestBoundary.CookieSettings());
        }
    }

    private static byte[] LoadKey(
        IConfiguration configuration)
    {
        var path = configuration["BrowserAuth:KeyPath"];

        if (string.IsNullOrWhiteSpace(path) ||
            !Path.IsPathFullyQualified(path) ||
            new FileInfo(path).Length != 32)
        {
            throw new InvalidOperationException(
                "Protected 32-byte authentication key required.");
        }

        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode shared =
                UnixFileMode.GroupRead |
                UnixFileMode.GroupWrite |
                UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead |
                UnixFileMode.OtherWrite |
                UnixFileMode.OtherExecute;

            if ((File.GetUnixFileMode(path) & shared) != 0)
                throw new UnauthorizedAccessException(
                    "Authentication key permissions too broad.");
        }

        return File.ReadAllBytes(path);
    }

    internal static void EnableIfConfigured(
        WebApplication app,
        IConfiguration configuration,
        string connectionString,
        string agency)
    {
        if (!configuration.GetValue<bool>(
            "BrowserAuth:Enabled"))
            return;

        var origin =
            BrowserRequestBoundary.RequireOrigin(
                configuration);

        var key = LoadKey(configuration);

        BrowserAuthenticationRepository authentication;

        try
        {
            authentication =
                new BrowserAuthenticationRepository(
                    connectionString, agency, key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        var demoSeed = configuration.GetValue<bool>("DemoMode")
            ? new DemoSeedProbe(connectionString)
            : null;

        var coordinator = new CoordinatorWorkspace(
            new ScopedEventRepository(connectionString, agency));

        var browserContexts =
            new BrowserCallContextAuthenticator(
                authentication,
                configuration.GetValue<bool>("DemoMode"));

        var admission = new SemaphoreSlim(2, 2);

        app.Lifetime.ApplicationStopped.Register(() =>
        {
            authentication.Dispose();
            admission.Dispose();
        });

        BrowserRequestBoundary.Install(app, origin);

        CoordinatorBrowserEndpoints.Install(
            app, browserContexts, coordinator);

        var recovery = new ScopedEventRepository(connectionString,agency);

        CoordinatorBrowserEndpoints.InstallWrites(
            app, browserContexts, coordinator,recovery);

        EvaluationBrowserEndpoints.Install(
            app,browserContexts,
            new EvaluationWorkspace(
                new ScopedEventRepository(connectionString,agency)));

        var billingWorkspace = new BillingWorkspace(
            new ScopedRevenueRepository(connectionString,agency));

        BillingBrowserEndpoints.Install(
            app,browserContexts,billingWorkspace,recovery);

        MutationRecoveryEndpoints.Install(
            app,authentication,browserContexts,
            recovery,coordinator,billingWorkspace);

        DraftingBrowserEndpoints.Install(
            app,browserContexts,
            new DraftingAvailabilityWorkspace(
                new ScopedEventRepository(connectionString,agency)));

        SupervisionBrowserEndpoints.Install(app,browserContexts,new SupervisionWorkspace(recovery));

        EmergencyAccessEndpoints.Install(
            app,browserContexts,recovery);

        BrowserApplicationHost.Install(
            app, configuration, origin);

        var dataMode =
            configuration["BrowserAuth:DataMode"]
            ?? "unclassified";

        if (dataMode is not (
            "synthetic" or "live" or "unclassified"))
        {
            throw new InvalidOperationException(
                "Unsupported installation data mode.");
        }

        app.MapPost(
            "/api/auth/password",
            async (HttpContext http,
                   BrowserPasswordBody body) =>
            {
                if (configuration.GetValue<bool>("DemoMode") &&
                    string.Equals(body.Username, "demo", StringComparison.Ordinal) &&
                    body.Password == "demo")
                {
                    return Results.Ok(new { challengeToken = "demo-complete" });
                }

                if (!admission.Wait(0))
                    return Results.StatusCode(429);

                try
                {
                    var challenge =
                        await authentication.BeginAsync(
                            body.Username,
                            body.Password,
                            http.RequestAborted);

                    return challenge is null
                        ? Denied()
                        : Results.Ok(new
                        {
                            challengeToken = challenge
                        });
                }
                finally
                {
                    admission.Release();
                }
            });

        app.MapPost(
            "/api/auth/mfa",
            async (HttpContext http,
                   BrowserMfaBody body) =>
            {
                if (configuration.GetValue<bool>("DemoMode") &&
                    body.ChallengeToken == "demo-challenge")
                {
                    return Results.Ok(new { csrfToken = "demo-csrf" });
                }

                if (!admission.Wait(0))
                    return Results.StatusCode(429);

                try
                {
                    if (await authentication.ValidateAsync(
                        Session(http), null, false,
                        http.RequestAborted) is not null)
                    {
                        return Results.Conflict(new
                        {
                            code = "sign_out_first"
                        });
                    }

                    var tokens =
                        await authentication.CompleteAsync(
                            body.ChallengeToken,
                            body.Code,
                            http.RequestAborted);

                    if (tokens is null)
                        return Denied();

                    http.Response.Cookies.Append(
                        BrowserRequestBoundary.SessionCookie,
                        tokens.SessionToken,
                        BrowserRequestBoundary.CookieSettings());

                    http.Response.Cookies.Append(
                        BrowserRequestBoundary.CsrfCookie,
                        tokens.CsrfToken,
                        BrowserRequestBoundary.CookieSettings());

                    return Results.Ok(new
                    {
                        csrfToken = tokens.CsrfToken
                    });
                }
                finally
                {
                    admission.Release();
                }
            });

        app.MapGet(
            "/api/auth/session",
            async (HttpContext http) =>
            {
                if (configuration.GetValue<bool>("DemoMode"))
                {
                    return Results.Ok(new
                    {
                        actorId = DemoIdentity.ActorId,
                        agencyId = DemoIdentity.AgencyId,
                        roles = DemoIdentity.Roles,
                        csrfToken = "demo-csrf",
                        aiEnabled = false,
                        dataMode
                    });
                }

                var csrf = Csrf(http);

                var account =
                    await authentication.ValidateAsync(
                        Session(http), csrf, true,
                        http.RequestAborted);

                if (account is null)
                {
                    ClearCookies(http);
                    return Denied();
                }

                return Results.Ok(new
                {
                    account.ActorId,
                    account.AgencyId,
                    account.Roles,
                    csrfToken = csrf,
                    aiEnabled = false,
                    dataMode
                });
            });

        app.MapGet(
            "/api/workspace/queue",
            async (HttpContext http) =>
            {
                try
                {
                    var context =
                        await browserContexts.TryAuthenticateAsync(
                            Session(http),
                            null,
                            false,
                            ToolPurpose.Coordination,
                            http.RequestAborted);

                    if (context is null)
                        return Results.Unauthorized();

                    var queue = await coordinator.ReadQueueAsync(
                        context,
                        http.RequestAborted);

                    return Results.Ok(queue);
                }
                catch (Exception failure) when (
                    demoSeed is not null &&
                    failure is UnauthorizedAccessException
                        or Npgsql.PostgresException)
                {
                    // Demo Mode only: explain an unprepared local
                    // database. Access is still denied.
                    var problem = await demoSeed.FindProblemAsync(
                        DemoIdentity.AgencyId,
                        DemoIdentity.ActorId,
                        http.RequestAborted);

                    return problem is null
                        ? Results.StatusCode(
                            failure is UnauthorizedAccessException
                                ? 403 : 500)
                        : Results.Conflict(new { code = problem });
                }
                catch (UnauthorizedAccessException)
                {
                    return Results.StatusCode(403);
                }
            });

        app.MapPost(
            "/api/auth/logout",
            async (HttpContext http) =>
            {
                if (!await authentication.LogoutAsync(
                    Session(http),
                    BrowserRequestBoundary.ReadCsrfHeader(http),
                    http.RequestAborted))
                {
                    return Results.StatusCode(403);
                }

                ClearCookies(http);

                return Results.NoContent();
            });
    }
}
