using System.Text.Json;
using EI.Agents;
using EI.Blobs;
using EI.Data;

namespace EI.Api;

/// The administrator's list of closed cases and the approval of their disposal.
internal static class DisposalEndpoints
{
    private const string Base = "/api/admin/disposals";

    internal static void Install(WebApplication app, BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository, WindowsFileBlobStore? blobs)
    {
        async Task<IResult> Run(HttpContext http, bool mutation,
            Func<RepositoryIdentity, CancellationToken, Task<string>> action)
        {
            try
            {
                var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
                var csrf = mutation ? BrowserRequestBoundary.ReadCsrfHeader(http) : null;
                var context = await authenticator.TryAuthenticateAsync(token, csrf, mutation, ToolPurpose.Administration, http.RequestAborted);
                if (context is null)
                    return mutation && await authenticator.TryAuthenticateAsync(token, null, false, ToolPurpose.Administration,
                        http.RequestAborted) is not null ? Results.StatusCode(403) : Results.Unauthorized();
                return Results.Content(await action(new(context.AgencyId, context.ActorId, "administration"), http.RequestAborted),
                    "application/json");
            }
            catch (UnauthorizedAccessException) { return Results.StatusCode(403); }
            catch (ArgumentException) { return Results.BadRequest(new { code = "invalid_disposal_request" }); }
            catch (OperationConflictException e) { return Results.Conflict(new { code = e.Code }); }
        }

        // The register names disposals that a restored older backup does not hold.
        app.MapGet(Base, (Delegate)((HttpContext http) => Run(http, false, async (identity, ct) =>
            await repository.ReadDisposalsAsync(identity, blobs is null ? "[]" : await new DisposalRegister(blobs.Root).ReadAsync(ct), ct))));
        app.MapPost(Base, (HttpContext http, JsonElement body) =>
            Run(http, true, (identity, ct) => repository.ApproveDisposalAsync(identity, body, ct)));
    }
}
