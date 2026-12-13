using EI.Agents;

namespace EI.Api;

internal static class EvaluationBrowserEndpoints
{
    internal static void Install(
        WebApplication app,
        BrowserCallContextAuthenticator authenticator,
        EvaluationWorkspace workspace)
    {
        app.MapGet("/api/workspace/evaluation/cases",
            async (HttpContext http) =>
            {
                try
                {
                    var context = await authenticator.TryAuthenticateAsync(
                        http.Request.Cookies[BrowserRequestBoundary.SessionCookie],
                        null,false,ToolPurpose.Evaluation,http.RequestAborted);

                    if (context is null) return Results.Unauthorized();

                    return Results.Ok(await workspace.ReadQueueAsync(
                        context,http.RequestAborted));
                }
                catch (UnauthorizedAccessException)
                {
                    return Results.StatusCode(403);
                }
                catch (InvalidOperationException)
                {
                    return Results.Conflict(new { code="evaluation_unavailable" });
                }
            });

        app.MapGet("/api/workspace/cases/{caseId}/evaluation",
            async (HttpContext http,string caseId) =>
            {
                try
                {
                    var context = await authenticator.TryAuthenticateAsync(
                        http.Request.Cookies[BrowserRequestBoundary.SessionCookie],
                        null,false,ToolPurpose.Evaluation,http.RequestAborted);

                    if (context is null) return Results.Unauthorized();

                    return Results.Ok(await workspace.ReadAsync(
                        context,caseId,http.RequestAborted));
                }
                catch (UnauthorizedAccessException)
                {
                    return Results.StatusCode(403);
                }
                catch (ArgumentException)
                {
                    return Results.BadRequest(new { code="invalid_request" });
                }
                catch (InvalidOperationException)
                {
                    return Results.Conflict(new { code="evaluation_unavailable" });
                }
            });
    }
}
