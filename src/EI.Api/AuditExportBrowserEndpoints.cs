using System.Text.Json.Serialization;
using EI.Agents;
using EI.Data;

namespace EI.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AuditExportBody(string? Id, string? Purpose, string? Recipient);

internal static class AuditExportBrowserEndpoints
{
    private const string Base = "/api/workspace/cases/{caseId}/exports";

    // The requests hold no child data, and the database checks the case
    // assignment again for every one of them.
    internal static void Install(
        WebApplication app,
        BrowserCallContextAuthenticator authenticator,
        AuditExportService? exports)
    {
        async Task<IResult> Run(HttpContext http, bool mutation,
            Func<AuditExportService, CallContext, CancellationToken, Task<IResult>> action)
        {
            try
            {
                var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
                var context = await authenticator.TryAuthenticateAsync(
                    token, mutation ? BrowserRequestBoundary.ReadCsrfHeader(http) : null,
                    mutation, ToolPurpose.Audit, http.RequestAborted);

                if (context is null)
                    return mutation && await authenticator.TryAuthenticateAsync(
                        token, null, false, ToolPurpose.Audit, http.RequestAborted) is not null
                        ? Results.StatusCode(403) : Results.Unauthorized();

                return exports is null
                    ? Results.Conflict(new { code = "export_storage_unavailable" })
                    : await action(exports, context, http.RequestAborted);
            }
            catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { code = "invalid_export_request" });
            }
            catch (InvalidDataException)
            {
                return Results.Conflict(new { code = "export_integrity_blocked" });
            }
            catch (OperationConflictException e)
            {
                return Results.Conflict(new { code = e.Code });
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict(new { code = "export_request_conflict" });
            }
        }

        app.MapGet("/api/workspace/exports/cases", (Func<HttpContext, Task<IResult>>)(http =>
            Run(http, false, async (service, context, ct) => Results.Ok(new
            {
                cases = await service.ReadCasesAsync(context.AgencyId, context.ActorId, ct)
            }))));

        app.MapGet(Base, (HttpContext http, string caseId) =>
            Run(http, false, async (service, context, ct) => Results.Ok(
                await service.ListAsync(context.AgencyId, context.ActorId, caseId, ct))));

        app.MapPost(Base, (HttpContext http, string caseId, AuditExportBody body) =>
            Run(http, true, async (service, context, ct) =>
            {
                if (body.Id is not { Length: 32 } || !body.Id.All(char.IsAsciiHexDigitLower))
                    throw new ArgumentException("Invalid export request ID.");

                return Results.Ok(await service.WriteAsync(new(
                    context.AgencyId, context.ActorId, caseId, "browser-" + body.Id,
                    body.Purpose ?? "", body.Recipient ?? ""), ct));
            }));

        app.MapGet(Base + "/{exportId}", (HttpContext http, string caseId, string exportId) =>
            Run(http, false, async (service, context, ct) => Results.Ok(
                await service.OpenAsync(context.AgencyId, context.ActorId, caseId, exportId, ct))));

        app.MapGet(Base + "/{exportId}/files/{file}",
            (HttpContext http, string caseId, string exportId, string file) =>
                Run(http, false, async (service, context, ct) =>
                {
                    if (!AuditExportService.DownloadFiles.Contains(file)) return Results.NotFound();
                    var download = await service.DownloadAsync(
                        context.AgencyId, context.ActorId, caseId, exportId, file, ct);
                    return Results.File(download.Bytes, download.ContentType, download.Name);
                }));
    }
}
