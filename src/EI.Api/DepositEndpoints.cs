using System.Text.Json;
using EI.Agents;
using EI.Data;

namespace EI.Api;

// Bank deposits and the remittances they hold: billers read and record them.
internal static class DepositEndpoints
{
    private const string Base = "/api/workspace/billing/deposits";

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
            catch (ArgumentException) { return Results.BadRequest(new { code = "invalid_deposit" }); }
            catch (OperationConflictException e) { return Results.Conflict(new { code = e.Code }); }
        }

        app.MapGet(Base, (Delegate)((HttpContext http) => Run(http, false, repository.ReadDepositsAsync)));

        app.MapPost(Base, (HttpContext http, JsonElement body) =>
            Run(http, true, (identity, ct) => repository.RecordDepositAsync(identity, body, ct)));
    }
}
