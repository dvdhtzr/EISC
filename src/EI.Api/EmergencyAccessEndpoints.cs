using System.Text.Json.Serialization;
using EI.Agents;
using EI.Data;

namespace EI.Api;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EmergencyGrantBody(
    string? Id,string? CaseId,string? RecipientId,
    string? Justification,int DurationMinutes);

internal static class EmergencyAccessEndpoints
{
    private const string Base="/api/workspace/emergency";

    private static async Task<IResult> RunAsync(
        HttpContext http,
        BrowserCallContextAuthenticator authenticator,
        bool administration,bool mutation,
        Func<RepositoryIdentity,CancellationToken,Task<IResult>> action)
    {
        try
        {
            var purpose=administration
                ? ToolPurpose.Administration
                : ToolPurpose.Coordination;

            var token=http.Request.Cookies[
                BrowserRequestBoundary.SessionCookie];

            var csrf=mutation
                ? BrowserRequestBoundary.ReadCsrfHeader(http)
                : null;

            var context=await authenticator.TryAuthenticateAsync(
                token,csrf,mutation,purpose,http.RequestAborted);

            if (context is null)
            {
                if (!mutation)
                    return Results.Unauthorized();

                var current=await authenticator.TryAuthenticateAsync(
                    token,null,false,purpose,http.RequestAborted);

                return current is null
                    ? Results.Unauthorized()
                    : Results.StatusCode(403);
            }

            var identity=new RepositoryIdentity(
                context.AgencyId,context.ActorId,
                administration
                    ? "administration"
                    : "emergency_coordination");

            return await action(identity,http.RequestAborted);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.StatusCode(403);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new {
                code="invalid_emergency_request"
            });
        }
        catch (InvalidOperationException)
        {
            return Results.Conflict(new {
                code="emergency_request_conflict"
            });
        }
    }

    internal static void Install(
        WebApplication app,
        BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository repository)
    {
        app.MapGet(Base+"/admin/grants",
            (Func<HttpContext,Task<IResult>>)((HttpContext http) =>
                RunAsync(http,authenticator,true,false,
                    async (identity,ct) => Results.Ok(
                        await repository.ListEmergencyGrantsAsync(
                            identity,true,ct)))));

        app.MapPost(Base+"/admin/grants",
            (HttpContext http,EmergencyGrantBody body) =>
                RunAsync(http,authenticator,true,true,
                    async (identity,ct) => Results.Ok(
                        await repository.CreateEmergencyGrantAsync(
                            identity,body.Id??"",body.CaseId??"",
                            body.RecipientId??"",
                            body.Justification??"",
                            body.DurationMinutes,ct))));

        app.MapPost(Base+"/admin/grants/{id}/revoke",
            (HttpContext http,string id) =>
                RunAsync(http,authenticator,true,true,
                    async (identity,ct) =>
                    {
                        var grant=await repository
                            .RevokeEmergencyGrantAsync(identity,id,ct);

                        return grant is null
                            ? Results.StatusCode(403)
                            : Results.Ok(grant);
                    }));

        app.MapGet(Base+"/grants",
            (Func<HttpContext,Task<IResult>>)((HttpContext http) =>
                RunAsync(http,authenticator,false,false,
                    async (identity,ct) => Results.Ok(
                        await repository.ListEmergencyGrantsAsync(
                            identity,false,ct)))));

        app.MapGet(Base+"/grants/{id}",
            (HttpContext http,string id) =>
                RunAsync(http,authenticator,false,false,
                    async (identity,ct) =>
                    {
                        var summary=await repository
                            .ReadEmergencySummaryAsync(identity,id,ct);

                        return summary is null
                            ? Results.StatusCode(403)
                            : Results.Ok(summary);
                    }));
    }
}
