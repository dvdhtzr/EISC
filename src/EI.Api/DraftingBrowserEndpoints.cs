using EI.Agents;

namespace EI.Api;

internal static class DraftingBrowserEndpoints
{
    internal static void Install(
        WebApplication app,
        BrowserCallContextAuthenticator authenticator,
        DraftingAvailabilityWorkspace workspace)
    {
        async Task<IResult> ReadAsync(HttpContext http,string caseId)
        {
            try
            {
                var context = await authenticator.TryAuthenticateAsync(
                    http.Request.Cookies[BrowserRequestBoundary.SessionCookie],
                    null,false,ToolPurpose.Coordination,http.RequestAborted);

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
                return Results.Conflict(new { code="workspace_unavailable" });
            }
        }

        app.MapGet("/api/workspace/cases/{caseId}/ai/status",
            (HttpContext http,string caseId) => ReadAsync(http,caseId));

        app.MapGet("/api/workspace/cases/{caseId}/ai/drafts/{draftId}",
            (HttpContext http,string caseId) => ReadAsync(http,caseId));
    }
}
