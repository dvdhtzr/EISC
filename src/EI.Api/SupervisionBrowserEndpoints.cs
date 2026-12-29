using EI.Agents;

namespace EI.Api;

internal static class SupervisionBrowserEndpoints
{
    // Reads only. Decisions are saved through the recoverable submission path.
    internal static void Install(WebApplication app,BrowserCallContextAuthenticator authenticator,
        SupervisionWorkspace workspace)
    {
        async Task<IResult> Read(HttpContext http,Func<CallContext,CancellationToken,Task<IResult>> read)
        {
            try
            {
                var context=await authenticator.TryAuthenticateAsync(
                    http.Request.Cookies[BrowserRequestBoundary.SessionCookie],null,false,
                    ToolPurpose.Audit,http.RequestAborted);
                return context is null ? Results.Unauthorized() : await read(context,http.RequestAborted);
            }
            catch(UnauthorizedAccessException) { return Results.StatusCode(403); }
        }

        app.MapGet("/api/workspace/supervision/queue",(Func<HttpContext,Task<IResult>>)(http=>
            Read(http,async (context,ct)=>Results.Ok(await workspace.ReadAsync(context,ct)))));

        app.MapGet("/api/workspace/cases/{caseId}/supervision",(HttpContext http,string caseId)=>
            Read(http,async (context,ct)=>Results.Content(
                await workspace.ReadCaseAsync(context,caseId,ct),"application/json")));
    }
}
