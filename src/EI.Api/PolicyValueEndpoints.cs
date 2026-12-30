using System.Text.Json.Serialization;
using EI.Agents;
using EI.Data;

namespace EI.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PolicyDecisionBody(string? Decision, string? Reason);

internal static class PolicyValueEndpoints
{
    private const string Base = "/api/workspace/policy-values";

    internal static void Install(WebApplication app, BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository)
    {
        async Task<CallContext?> Authenticate(HttpContext http, string? csrf, bool mutation)
        {
            var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
            try
            {
                return await authenticator.TryAuthenticateAsync(
                    token, csrf, mutation, ToolPurpose.Audit, http.RequestAborted);
            }
            catch (UnauthorizedAccessException)
            {
                // Not a supervisor. Administrators may read and propose as well.
                return await authenticator.TryAuthenticateAsync(
                    token, csrf, mutation, ToolPurpose.Administration, http.RequestAborted);
            }
        }

        async Task<IResult> Run(HttpContext http, bool mutation,
            Func<RepositoryIdentity, CancellationToken, Task<string>> action)
        {
            try
            {
                var context = await Authenticate(http, mutation ? BrowserRequestBoundary.ReadCsrfHeader(http) : null, mutation);
                if (context is null)
                    return mutation && await Authenticate(http, null, false) is not null
                        ? Results.StatusCode(403) : Results.Unauthorized();
                var purpose = context.Purpose == ToolPurpose.Audit ? "audit" : "administration";
                return Results.Content(await action(
                    new(context.AgencyId, context.ActorId, purpose), http.RequestAborted), "application/json");
            }
            catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
            catch (ArgumentException) { return Results.BadRequest(new { code = "invalid_policy_request" }); }
            catch (OperationConflictException e) { return Results.Conflict(new { code = e.Code }); }
        }

        app.MapGet(Base, (Delegate)((HttpContext http) => Run(http, false, repository.ReadPolicyValuesAsync)));

        app.MapPost(Base + "/proposals", (HttpContext http, PolicyValueProposal body) =>
            Run(http, true, (identity, ct) => repository.ProposePolicyValueAsync(identity, body, ct)));

        app.MapPost(Base + "/proposals/{proposalId}/decision",
            (HttpContext http, string proposalId, PolicyDecisionBody body) =>
                Run(http, true, (identity, ct) => repository.DecidePolicyValueAsync(
                    identity, proposalId, body.Decision ?? "", body.Reason ?? "", ct)));
    }
}
