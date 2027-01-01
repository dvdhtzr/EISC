using System.Text.Json;
using EI.Agents;
using EI.Data;

namespace EI.Api;

// Relief from the filing limit: the biller of the case records it for one line.
internal static class FilingReliefEndpoints
{
    internal static void Install(WebApplication app, BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository)
    {
        app.MapPost("/api/workspace/billing/filing-relief", async (HttpContext http, JsonElement body) =>
        {
            var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
            try
            {
                var context = await authenticator.TryAuthenticateAsync(token, BrowserRequestBoundary.ReadCsrfHeader(http),
                    true, ToolPurpose.Billing, http.RequestAborted);
                if (context is null)
                    return await authenticator.TryAuthenticateAsync(token, null, false, ToolPurpose.Billing,
                        http.RequestAborted) is null ? Results.Unauthorized() : Results.StatusCode(403);
                return Results.Content(await repository.RecordFilingReliefAsync(
                    new(context.AgencyId, context.ActorId, "billing"), body, http.RequestAborted), "application/json");
            }
            catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
            catch (ArgumentException) { return Results.BadRequest(new { code = "invalid_filing_relief" }); }
            catch (OperationConflictException e) { return Results.Conflict(new { code = e.Code }); }
        });
    }
}
