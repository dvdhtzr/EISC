using EI.Agents;
using EI.Data;
using Npgsql;

namespace EI.Api;

/// <summary>
/// Demo Mode only. When a workspace read is denied because the local database
/// is not prepared, replaces the bare status with a code the browser can
/// explain. Access is still denied.
/// </summary>
internal static class DemoSeedExplanation
{
    internal static void Install(WebApplication app, string connectionString)
    {
        var probe = new DemoSeedProbe(connectionString);

        app.Use(async (HttpContext http, RequestDelegate next) =>
        {
            if (!HttpMethods.IsGet(http.Request.Method) ||
                !http.Request.Path.StartsWithSegments("/api/workspace"))
            {
                await next(http);
                return;
            }

            try
            {
                await next(http);
            }
            catch (PostgresException) when (!http.Response.HasStarted)
            {
                http.Response.StatusCode = 500;
            }

            if (http.Response.HasStarted ||
                http.Response.StatusCode is not (403 or 500))
                return;

            var problem = await probe.FindProblemAsync(
                DemoIdentity.AgencyId,
                DemoIdentity.ActorId,
                http.RequestAborted);

            if (problem is null)
                return;

            http.Response.StatusCode = 409;
            await http.Response.WriteAsJsonAsync(
                new { code = problem }, http.RequestAborted);
        });
    }
}
