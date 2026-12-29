using EI.Agents;

namespace EI.Api;

internal static partial class CoordinatorBrowserEndpoints
{
    private static async Task<IResult> ReadAsync(
        HttpContext http,
        BrowserCallContextAuthenticator authenticator,
        Func<CallContext,CancellationToken,Task<IResult>> operation)
    {
        try
        {
            var context =
                await authenticator.TryAuthenticateAsync(
                    http.Request.Cookies[
                        BrowserRequestBoundary.SessionCookie],
                    null,
                    false,
                    ToolPurpose.Coordination,
                    http.RequestAborted);

            if (context is null)
                return Results.Unauthorized();

            return await operation(
                context,http.RequestAborted);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.StatusCode(403);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new
            {
                code = "invalid_request"
            });
        }
        catch (InvalidOperationException)
        {
            return Results.Conflict(new
            {
                code = "workspace_conflict"
            });
        }
    }

    internal static void Install(
        WebApplication app,
        BrowserCallContextAuthenticator authenticator,
        CoordinatorWorkspace workspace)
    {
        app.MapGet(
            "/api/workspace/cases/{caseId}/coordinator",
            (HttpContext http,string caseId) =>
                ReadAsync(
                    http,authenticator,
                    async (context,ct) =>
                        Results.Ok(
                            await workspace.ReadCaseAsync(
                                context,caseId,ct))));

        app.MapGet("/api/workspace/cases/{caseId}/closing",
            (HttpContext http,string caseId)=>ReadAsync(http,authenticator,async (context,ct)=>
                Results.Ok(await workspace.ReadClosingAsync(context,caseId,ct))));

        app.MapGet("/api/workspace/cases/{caseId}/referral-exception",
            (HttpContext http,string caseId)=>ReadAsync(http,authenticator,async (context,ct)=>
                Results.Ok(await workspace.ReadReferralExceptionAsync(context,caseId,ct))));

        app.MapGet("/api/workspace/temporary-coverage",
            (Func<HttpContext,Task<IResult>>)(http=>ReadAsync(http,authenticator,async (context,ct)=>
                Results.Content(await workspace.ReadMyTemporaryCoverageAsync(context,ct),
                    "application/json"))));

        // Temporary coverage is not ordinary case or event access.
        app.MapGet("/api/workspace/cases/{caseId}/temporary-coverage",
            (HttpContext http,string caseId)=>ReadAsync(http,authenticator,async (context,ct)=>
                Results.Content(await workspace.ReadTemporaryCoverageAsync(context,caseId,ct),
                    "application/json")));

        app.MapGet("/api/workspace/cases/{caseId}/delegated-reports",
            (HttpContext http,string caseId,string? after)=>ReadAsync(http,authenticator,async (context,ct)=>
                Results.Content(await workspace.ReadDelegatedPrimaryInboxAsync(context,caseId,after,ct),
                    "application/json")));

        // Historical delegated reports require the exact original/current primary.
        app.MapGet("/api/workspace/cases/{caseId}/delegated-reports/{reportId}/handoff",
            (HttpContext http,string caseId,string reportId)=>ReadAsync(http,authenticator,async (context,ct)=>
                Results.Content(await workspace.ReadDelegatedWorkHandoffAsync(context,caseId,reportId,ct),
                    "application/json")));

        app.MapGet("/api/workspace/cases/{caseId}/delegated-reports/{reportId}/followup",
            (HttpContext http,string caseId,string reportId)=>ReadAsync(http,authenticator,async (context,ct)=>
                Results.Content(await workspace.ReadDelegatedPrimaryFollowupAsync(context,caseId,reportId,ct),
                    "application/json")));

        // Staffing has its own explicit assignment scope.
        // A permitted case overview does not imply permission
        // to read specialized operational staffing decisions.
        app.MapGet(
            "/api/workspace/cases/{caseId}/staffing",
            (HttpContext http,string caseId) =>
                ReadAsync(
                    http,authenticator,
                    async (context,ct) =>
                        Results.Ok(
                            await workspace.ReadStaffingAsync(
                                context,caseId,ct))));
    }
}
