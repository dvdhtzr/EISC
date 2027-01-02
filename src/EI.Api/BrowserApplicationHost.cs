using Microsoft.Extensions.FileProviders;

namespace EI.Api;

internal static class BrowserApplicationHost
{
    private const string ContentPolicy =
        "default-src 'none'; " +
        "script-src 'self'; " +
        "style-src 'self'; " +
        "img-src 'self' data:; " +
        "font-src 'self'; " +
        "connect-src 'self'; " +
        "object-src 'none'; " +
        "base-uri 'none'; " +
        "form-action 'self'; " +
        "frame-ancestors 'none'";

    private static void SecurityHeaders(
        HttpContext http)
    {
        http.Response.Headers["Content-Security-Policy"] =
            ContentPolicy;

        http.Response.Headers["X-Content-Type-Options"] =
            "nosniff";

        http.Response.Headers["X-Frame-Options"] =
            "DENY";

        http.Response.Headers["Referrer-Policy"] =
            "no-referrer";

        http.Response.Headers["Cache-Control"] =
            "no-store";

        http.Response.Headers["Permissions-Policy"] =
            "camera=(), microphone=(), geolocation=()";
    }

    internal static void Install(
        WebApplication app,
        IConfiguration configuration,
        Uri origin)
    {
        var configuredRoot =
            configuration["BrowserAuth:WebRoot"];

        var root = configuredRoot ??
            Path.Combine(
                AppContext.BaseDirectory,"wwwroot");

        if (!Path.IsPathFullyQualified(root))
            throw new InvalidOperationException(
                "Absolute application asset path required.");

        var index = Path.Combine(root,"index.html");
        var assets = Path.Combine(root,"assets");

        if (!File.Exists(index) ||
            !Directory.Exists(assets))
        {
            if (configuredRoot is not null)
                throw new InvalidOperationException(
                    "Configured browser assets are missing.");

            // API-only acceptance hosts may run without
            // a published React application.
            return;
        }

        bool HostMatches(HttpContext http) =>
            (configuration.GetValue<bool>("DemoMode")
                ? !http.Request.IsHttps
                : http.Request.IsHttps) &&
            string.Equals(
                http.Request.Host.Value,
                origin.Authority,
                StringComparison.OrdinalIgnoreCase);

        var provider = new PhysicalFileProvider(assets);

        app.Lifetime.ApplicationStopped.Register(
            provider.Dispose);

        app.Use(async (http,next) =>
        {
            if (http.Request.Path.StartsWithSegments("/assets")
                && !HostMatches(http))
            {
                http.Response.StatusCode=403;
                return;
            }

            await next(http);
        });

        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider=provider,
            RequestPath="/assets",
            ServeUnknownFileTypes=false,
            OnPrepareResponse=context =>
                SecurityHeaders(context.Context)
        });

        IResult ServeShell(HttpContext http)
        {
            if (!HostMatches(http))
                return Results.StatusCode(403);

            SecurityHeaders(http);

            return Results.File(
                index,"text/html; charset=utf-8");
        }

        // Deliberately no catch-all SPA fallback.
        // Unknown API and business paths cannot return HTML.
        string[] routes =
        [
            "/",
            "/queue",
            "/coverage",
            "/delegated-reports",
            "/cases/{caseId}/delegated-reports",
            "/emergency",
            "/admin/emergency",
            "/admin/assignments",
            "/policy-values",
            "/billing-authority",
            "/billing/deposits",
            "/inspections",
            "/referrals",
            "/admin/accounts",
            "/admin/disposals",
            "/exposures",
            "/exposures/{exposureId}",
            "/cases/{caseId}/coordinator",
            "/cases/{caseId}/documents",
            "/cases/{caseId}/packet",
            "/cases/{caseId}/findings",
            "/cases/{caseId}/visits",
            "/cases/{caseId}/submission",
            "/cases/{caseId}/changes",
            "/cases/{caseId}/follow-up",
            "/cases/{caseId}/service-visits",
            "/cases/{caseId}/transition",
            "/cases/{caseId}/evidence",
            "/cases/{caseId}/family",
            "/cases/{caseId}/plan",
            "/cases/{caseId}/consents",
            "/cases/{caseId}/closing",
            "/cases/{caseId}/supervision",
            "/cases/{caseId}/billing-review",
            "/cases/{caseId}/claims",
            "/cases/{caseId}/inspections",
            "/cases/{caseId}/records",
            "/cases/{caseId}/evaluation",
            "/cases/{caseId}/exports",
            "/billing/lines/{lineId}",
            "/cases/{caseId}/ai",
            "/cases/{caseId}/ai/drafts/{draftId}"
        ];

        foreach (var route in routes)
            app.MapGet(
                route,
                (HttpContext http) => ServeShell(http))
                .WithMetadata(new NoDatabase());
    }
}
