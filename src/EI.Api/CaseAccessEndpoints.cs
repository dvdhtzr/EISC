using System.Text.Json.Serialization;
using EI.Agents;
using EI.Data;

namespace EI.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CaseAccessGrantBody(string? Id, string? Scope, string? AccountId);

internal static class CaseAccessEndpoints
{
    private const string Base = "/api/admin/cases/{caseId}/assignments";

    internal static async Task<IResult> RunAsync(
        HttpContext http,
        BrowserCallContextAuthenticator authenticator,
        bool mutation,
        Func<RepositoryIdentity, CancellationToken, Task<string>> action,
        string subject = "assignment")
    {
        try
        {
            var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
            var csrf = mutation ? BrowserRequestBoundary.ReadCsrfHeader(http) : null;

            var context = await authenticator.TryAuthenticateAsync(
                token, csrf, mutation, ToolPurpose.Administration, http.RequestAborted);

            if (context is null)
            {
                var current = mutation
                    ? await authenticator.TryAuthenticateAsync(
                        token, null, false, ToolPurpose.Administration, http.RequestAborted)
                    : null;

                return current is null
                    ? Results.Unauthorized() : Results.StatusCode(403);
            }

            return Results.Content(
                await action(new RepositoryIdentity(
                    context.AgencyId, context.ActorId, "administration"),
                    http.RequestAborted),
                "application/json");
        }
        catch (UnauthorizedAccessException)
        {
            return Results.StatusCode(403);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { code = $"invalid_{subject}_request" });
        }
        catch (InvalidOperationException)
        {
            return Results.Conflict(new { code = $"{subject}_request_conflict" });
        }
    }

    internal static void Install(
        WebApplication app,
        BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository)
    {
        app.MapGet(Base, (HttpContext http, string caseId) =>
            RunAsync(http, authenticator, false, (identity, ct) =>
                repository.ReadCaseAccessAsync(identity, caseId, ct)));

        app.MapPost(Base, (HttpContext http, string caseId, CaseAccessGrantBody body) =>
            RunAsync(http, authenticator, true, (identity, ct) =>
                repository.GrantCaseAccessAsync(identity, caseId,
                    body.Id ?? "", body.Scope ?? "", body.AccountId ?? "", ct)));

        app.MapPost(Base + "/{assignmentId}/end",
            (HttpContext http, string caseId, string assignmentId) =>
                RunAsync(http, authenticator, true, (identity, ct) =>
                    repository.EndCaseAccessAsync(identity, caseId, assignmentId, ct)));
    }
}
