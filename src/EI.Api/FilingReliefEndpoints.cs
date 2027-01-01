using System.Text.Json;
using EI.Agents;
using EI.Data;

namespace EI.Api;

// What the biller of the case records for one line: relief from the filing limit, and the payer's decisions.
internal static class FilingReliefEndpoints
{
    internal static void Install(WebApplication app, BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository)
    {
        Map(app, authenticator, "/api/workspace/billing/filing-relief", "invalid_filing_relief",
            repository.RecordFilingReliefAsync);
        Map(app, authenticator, "/api/workspace/billing/payer-outcomes", "invalid_payer_outcome",
            repository.RecordPayerOutcomeAsync);
    }

    private static void Map(WebApplication app, BrowserCallContextAuthenticator authenticator, string path,
        string invalid, Func<RepositoryIdentity, JsonElement, CancellationToken, Task<string>> record) =>
        app.MapPost(path, async (HttpContext http, JsonElement body) =>
        {
            var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
            try
            {
                var context = await authenticator.TryAuthenticateAsync(token, BrowserRequestBoundary.ReadCsrfHeader(http),
                    true, ToolPurpose.Billing, http.RequestAborted);
                if (context is null)
                    return await authenticator.TryAuthenticateAsync(token, null, false, ToolPurpose.Billing,
                        http.RequestAborted) is null ? Results.Unauthorized() : Results.StatusCode(403);
                return Results.Content(await record(
                    new(context.AgencyId, context.ActorId, "billing"), body, http.RequestAborted), "application/json");
            }
            catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
            catch (ArgumentException) { return Results.BadRequest(new { code = invalid }); }
            catch (OperationConflictException e) { return Results.Conflict(new { code = e.Code }); }
        });
}
