using EI.Agents;

namespace EI.Api;

internal static class SupervisionBrowserEndpoints
{
    internal static void Install(WebApplication app,BrowserCallContextAuthenticator authenticator,
        SupervisionWorkspace workspace)
    {
        app.MapGet("/api/workspace/supervision/queue",async (HttpContext http)=>
        {
            try
            {
                var context=await authenticator.TryAuthenticateAsync(
                    http.Request.Cookies[BrowserRequestBoundary.SessionCookie],null,false,
                    ToolPurpose.Audit,http.RequestAborted);
                if (context is null) return Results.Unauthorized();
                return Results.Ok(await workspace.ReadAsync(context,http.RequestAborted));
            }
            catch(UnauthorizedAccessException) { return Results.StatusCode(403); }
        });
    }
}
