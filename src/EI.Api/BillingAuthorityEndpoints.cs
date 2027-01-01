using System.Text.Json;
using EI.Agents;
using EI.Data;

namespace EI.Api;

// Who may bill: administrators record it, and supervisors may read it.
internal static class BillingAuthorityEndpoints
{
    private const string Base = "/api/workspace/billing-authority";

    internal static void Install(WebApplication app, BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository)
    {
        async Task<CallContext?> Authenticate(HttpContext http, string? csrf, bool mutation)
        {
            var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
            try
            {
                return await authenticator.TryAuthenticateAsync(
                    token, csrf, mutation, ToolPurpose.Administration, http.RequestAborted);
            }
            catch (UnauthorizedAccessException) when (!mutation)
            {
                return await authenticator.TryAuthenticateAsync(
                    token, csrf, mutation, ToolPurpose.Audit, http.RequestAborted);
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
            catch (ArgumentException) { return Results.BadRequest(new { code = "invalid_billing_authority" }); }
            catch (OperationConflictException e) { return Results.Conflict(new { code = e.Code }); }
        }

        app.MapGet(Base, (Delegate)((HttpContext http) => Run(http, false, repository.ReadBillingAuthorityAsync)));

        app.MapPost(Base, (HttpContext http, JsonElement body) =>
            Run(http, true, (identity, ct) => repository.RecordBillingAuthorityAsync(identity, body, ct)));
    }
}
