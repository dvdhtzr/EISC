using System.Net;

namespace EI.Api;

internal static class BrowserRequestBoundary
{
    internal const string SessionCookie =
        "__Host-eisc-session";

    internal const string CsrfCookie =
        "__Host-eisc-csrf";

    internal const string CsrfHeader =
        "X-EISC-CSRF";

    internal static CookieOptions CookieSettings() =>
        new()
        {
            Secure = true,
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            IsEssential = true
        };

    internal static bool HasCredentials(HttpContext http) =>
        http.Request.Cookies.ContainsKey(SessionCookie)
        || http.Request.Cookies.ContainsKey(CsrfCookie);

    internal static string? ReadCsrfHeader(HttpContext http)
    {
        var values = http.Request.Headers[CsrfHeader];

        return values.Count == 1 ? values[0] : null;
    }

    internal static Uri RequireOrigin(
        IConfiguration configuration)
    {
        if (!Uri.TryCreate(
                configuration["BrowserAuth:Origin"],
                UriKind.Absolute,
                out var origin)
            || (origin.Scheme != "https" &&
                !(configuration.GetValue<bool>("DemoMode") &&
                  origin.Scheme == "http"))
            || origin.AbsolutePath != "/"
            || origin.Query.Length != 0
            || origin.Fragment.Length != 0
            || origin.UserInfo.Length != 0)
        {
            throw new InvalidOperationException(
                "An exact HTTPS browser origin is required.");
        }

        return origin;
    }

    internal static bool IsAllowed(
        HttpContext http, Uri expectedOrigin)
    {
        var request = http.Request;

        if (expectedOrigin.Scheme == "http" &&
            IPAddress.IsLoopback(request.HttpContext.Connection.LocalIpAddress ?? IPAddress.None))
            return true;

        if ((expectedOrigin.Scheme == "https" && !request.IsHttps) ||
            (expectedOrigin.Scheme == "http" && request.IsHttps) ||
            !string.Equals(
                request.Host.Value,
                expectedOrigin.Authority,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var browser =
            request.Headers["X-EISC-Request"];

        if (browser.Count != 1 ||
            browser[0] != "browser")
        {
            return false;
        }

        var origin = request.Headers["Origin"];

        if (!HttpMethods.IsGet(request.Method)
            || origin.Count > 0)
        {
            if (origin.Count != 1 ||
                !string.Equals(
                    origin[0],
                    expectedOrigin.GetLeftPart(
                        UriPartial.Authority),
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        var fetchSite =
            request.Headers["Sec-Fetch-Site"];

        return fetchSite.Count == 0 ||
            (fetchSite.Count == 1 &&
             fetchSite[0] == "same-origin");
    }

    internal static void Install(
        WebApplication app, Uri origin)
    {
        app.Use(async (http, next) =>
        {
            if (!http.Request.Path.StartsWithSegments("/api"))
            {
                await next(http);
                return;
            }

            http.Response.Headers["Cache-Control"] =
                "no-store";

            http.Response.Headers["Pragma"] =
                "no-cache";

            http.Response.Headers["X-Content-Type-Options"] =
                "nosniff";

            if (!IsAllowed(http, origin) ||
                await http.Connection.GetClientCertificateAsync(
                    http.RequestAborted) is not null)
            {
                http.Response.StatusCode = 403;
                return;
            }

            if (HttpMethods.IsPost(http.Request.Method) &&
                !http.Request.HasJsonContentType())
            {
                http.Response.StatusCode = 415;
                return;
            }

            await next(http);
        });
    }
}
