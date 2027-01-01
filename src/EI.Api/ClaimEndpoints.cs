using EI.Agents;
using EI.Data;

namespace EI.Api;

// Claims of one case: the biller of the case opens one claim for each evaluation and each delivered visit, and withdraws one opened by mistake.
internal static class ClaimEndpoints
{
    private const string Base = "/api/workspace/cases/{caseId}/claims";

    internal static void Install(WebApplication app, BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository)
    {
        async Task<IResult> Run(HttpContext http, bool mutation,
            Func<RepositoryIdentity, CancellationToken, Task<string>> action)
        {
            var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
            try
            {
                var context = await authenticator.TryAuthenticateAsync(token,
                    mutation ? BrowserRequestBoundary.ReadCsrfHeader(http) : null, mutation, ToolPurpose.Billing,
                    http.RequestAborted);
                if (context is null)
                    return mutation && await authenticator.TryAuthenticateAsync(token, null, false, ToolPurpose.Billing,
                        http.RequestAborted) is not null ? Results.StatusCode(403) : Results.Unauthorized();
                return Results.Content(await action(
                    new(context.AgencyId, context.ActorId, "billing"), http.RequestAborted), "application/json");
            }
            catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
            catch (ArgumentException) { return Results.BadRequest(new { code = "invalid_claim" }); }
            catch (OperationConflictException e) { return Results.Conflict(new { code = e.Code }); }
        }

        app.MapGet(Base, (HttpContext http, string caseId) =>
            Run(http, false, (identity, ct) => repository.ReadClaimsAsync(identity, caseId, ct)));

        app.MapPost(Base + "/evaluations", (HttpContext http, string caseId, EvaluationClaim body) =>
            Run(http, true, (identity, ct) => repository.OpenEvaluationClaimAsync(identity, caseId, body, ct)));

        app.MapPost(Base + "/evaluations/{claimId}/withdrawal",
            (HttpContext http, string caseId, string claimId, ClaimWithdrawal body) =>
                Run(http, true, (identity, ct) => repository.WithdrawEvaluationClaimAsync(identity, caseId, claimId, body, ct)));

        app.MapPost(Base + "/visits", (HttpContext http, string caseId, VisitClaim body) =>
            Run(http, true, (identity, ct) => repository.OpenVisitClaimAsync(identity, caseId, body, ct)));

        app.MapPost(Base + "/visits/{claimId}/withdrawal",
            (HttpContext http, string caseId, string claimId, ClaimWithdrawal body) =>
                Run(http, true, (identity, ct) => repository.WithdrawVisitClaimAsync(identity, caseId, claimId, body, ct)));
    }
}
