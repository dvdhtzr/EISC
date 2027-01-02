using System.Text.Json;
using EI.Agents;
using EI.Data;

namespace EI.Api;

// Claims of one case: the biller of the case opens one claim for each evaluation and each delivered visit, and withdraws one opened by mistake.
// A supervisor with the billing review of the case approves a claim; the biller releases it and records its submission.
// After it, the biller records the payer's decisions and remittances, and the supervisor confirms each remittance.
internal static class ClaimEndpoints
{
    private const string Base = "/api/workspace/cases/{caseId}/claims";

    internal static void Install(WebApplication app, BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository)
    {
        Task<IResult> Run(HttpContext http, bool mutation, Func<RepositoryIdentity, CancellationToken, Task<string>> action) =>
            RunAs(http, mutation, [ToolPurpose.Billing], action);

        // The first purpose whose role the signed-in person holds is used: a biller, else a supervisor.
        async Task<IResult> RunAs(HttpContext http, bool mutation, ToolPurpose[] purposes,
            Func<RepositoryIdentity, CancellationToken, Task<string>> action)
        {
            var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
            try
            {
                CallContext? context = null;
                var purpose = purposes[0];
                foreach (var candidate in purposes)
                {
                    try
                    {
                        context = await authenticator.TryAuthenticateAsync(token,
                            mutation ? BrowserRequestBoundary.ReadCsrfHeader(http) : null, mutation, candidate, http.RequestAborted);
                        purpose = candidate;
                        break;
                    }
                    catch (UnauthorizedAccessException) when (candidate != purposes[^1]) { }
                }
                if (context is null)
                    return mutation && await authenticator.TryAuthenticateAsync(token, null, false, purpose,
                        http.RequestAborted) is not null ? Results.StatusCode(403) : Results.Unauthorized();
                return Results.Content(await action(
                    new(context.AgencyId, context.ActorId, purpose == ToolPurpose.Audit ? "audit" : "billing"), http.RequestAborted),
                    "application/json");
            }
            catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
            catch (ArgumentException) { return Results.BadRequest(new { code = "invalid_claim" }); }
            catch (OperationConflictException e) { return Results.Conflict(new { code = e.Code }); }
        }

        app.MapGet(Base, (HttpContext http, string caseId) =>
            RunAs(http, false, [ToolPurpose.Billing, ToolPurpose.Audit], (identity, ct) => repository.ReadClaimsAsync(identity, caseId, ct)));

        app.MapPost(Base + "/steps", (HttpContext http, string caseId, ClaimStep body) =>
            RunAs(http, true, [body.Step == "approval" ? ToolPurpose.Audit : ToolPurpose.Billing],
                (identity, ct) => repository.RecordClaimStepAsync(identity, caseId, body, ct)));

        app.MapPost(Base + "/payments", (HttpContext http, string caseId, JsonElement body) =>
            RunAs(http, true, [IsConfirmation(body) ? ToolPurpose.Audit : ToolPurpose.Billing],
                (identity, ct) => repository.RecordClaimPaymentAsync(identity, caseId, body, ct)));

        app.MapGet("/api/workspace/claims", (Func<HttpContext, Task<IResult>>)(http =>
            Run(http, false, (identity, ct) => repository.ReadClaimsQueueAsync(identity, "biller", ct))));

        app.MapGet("/api/workspace/claims/review", (Func<HttpContext, Task<IResult>>)(http =>
            RunAs(http, false, [ToolPurpose.Audit], (identity, ct) => repository.ReadClaimsQueueAsync(identity, "supervisor", ct))));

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

    private static bool IsConfirmation(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("kind", out var kind)
        && kind.ValueKind == JsonValueKind.String && kind.GetString() == "confirmation";
}
