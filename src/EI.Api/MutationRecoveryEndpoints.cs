using System.Text.Json;
using EI.Agents;
using EI.Data;
using EI.Data.Authentication;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Api;

public sealed record RecoveryPrepareBody(
    string Path,JsonElement Payload);

internal static class MutationRecoveryEndpoints
{
    private const string Base = "/api/workspace/recovery";

    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web);

    private static RepositoryIdentity Identity(CallContext context) =>
        new(context.AgencyId,context.ActorId,"mutation_recovery");

    internal static async Task RequireNoPendingAsync(
        ScopedEventRepository repository,
        CallContext context,CancellationToken ct)
    {
        if (await repository.ReadRecoveryAsync(Identity(context),ct)
            is not null)
            throw new InvalidOperationException(
                "An outstanding browser submission requires recovery.");
    }

    private static object? View(PendingBrowserMutation? entry) =>
        entry is null ? null : new {
            entry.RequestKey,entry.Path,entry.ExpectedVersion,
            entry.State,entry.Attempts,entry.StatusCode,entry.CreatedAt
        };

    private static IResult Conflict() =>
        Results.Conflict(new { code="recovery_conflict" });

    private static T Body<T>(PendingBrowserMutation entry)
        where T : class =>
        JsonSerializer.Deserialize<T>(entry.Payload,Json)
        ?? throw new ArgumentException("Invalid stored request.");

    private static async Task<IResult> ExecuteBusiness(
        PendingBrowserMutation entry,CallContext context,
        CoordinatorWorkspace coordinator,BillingWorkspace billing,
        CancellationToken ct)
    {
        var segments = entry.Path.Split('/');
        var write = new WriteIdentity(
            entry.RequestKey,entry.ExpectedVersion);

        try
        {
            if (segments[3]=="billing")
                return await BillingBrowserEndpoints.ExecuteAsync(
                    billing,context,write,
                    Uri.UnescapeDataString(segments[5]),segments[6],
                    Body<BillingActionBody>(entry),ct);

            var caseId = Uri.UnescapeDataString(segments[4]);

            if (segments[5]=="contacts")
                return await CoordinatorBrowserEndpoints.ContactAsync(
                    coordinator,context,write,caseId,
                    Body<CoordinatorContactBody>(entry),ct);

            var taskId = Uri.UnescapeDataString(segments[6]);

            return segments[7]=="completion-evidence"
                ? await CoordinatorBrowserEndpoints.CompletionAsync(
                    coordinator,context,write,caseId,taskId,
                    Body<CoordinatorCompletionBody>(entry),ct)
                : await CoordinatorBrowserEndpoints.CloseAsync(
                    coordinator,context,write,caseId,taskId,
                    Body<TaskCloseBody>(entry),ct);
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { code="invalid_request" });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { code="invalid_request" });
        }
        catch (UnauthorizedAccessException)
        {
            return Results.StatusCode(403);
        }
        catch (InvalidOperationException)
        {
            return Conflict();
        }
        catch (PostgresException e) when (e.SqlState=="23505")
        {
            return Conflict();
        }
        catch (DbUpdateException e)
            when (e.InnerException is PostgresException { SqlState:"23505" })
        {
            return Conflict();
        }
    }

    internal static void Install(
        WebApplication app,
        BrowserAuthenticationRepository authentication,
        BrowserCallContextAuthenticator contexts,
        ScopedEventRepository repository,
        CoordinatorWorkspace coordinator,BillingWorkspace billing)
    {
        // Serialize browser mutations within the existing single
        // API host. This closes the check-then-execute race between
        // direct writes and recovery preparation in that host.
        var mutationGate = new SemaphoreSlim(1,1);

        app.Use(async (HttpContext http,RequestDelegate next) =>
        {
            if (!HttpMethods.IsPost(http.Request.Method) ||
                !http.Request.Path.StartsWithSegments("/api/workspace"))
            {
                await next(http);
                return;
            }

            await mutationGate.WaitAsync(http.RequestAborted);
            try
            {
                await next(http);
            }
            finally
            {
                mutationGate.Release();
            }
        });

        async Task<IResult> Authorized(
            HttpContext http,bool mutation,
            Func<RepositoryIdentity,CancellationToken,Task<IResult>> action)
        {
            try
            {
                var token = http.Request.Cookies[
                    BrowserRequestBoundary.SessionCookie];

                var csrf = mutation
                    ? BrowserRequestBoundary.ReadCsrfHeader(http) : null;

                var ct = http.RequestAborted;

                var account = await authentication.ValidateAsync(
                    token,csrf,mutation,ct);

                if (account is null)
                {
                    var current = mutation
                        ? await authentication.ValidateAsync(
                            token,null,false,ct)
                        : null;

                    return current is null
                        ? Results.Unauthorized() : Results.StatusCode(403);
                }

                if (!account.Roles.Contains("coordinator") &&
                    !account.Roles.Contains("biller"))
                    return Results.StatusCode(403);

                return await action(new RepositoryIdentity(
                    account.AgencyId,account.ActorId,"mutation_recovery"),ct);
            }
            catch (ApiHost.RequestRejected e)
            {
                return Results.Json(
                    new { code=e.Code },statusCode:e.StatusCode);
            }
            catch (UnauthorizedAccessException)
            {
                return Results.StatusCode(403);
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { code="invalid_request" });
            }
            catch (InvalidOperationException)
            {
                return Conflict();
            }
        }

        app.MapGet(Base,
            (Func<HttpContext,Task<IResult>>)(http =>
                Authorized(http,false,async (identity,ct) =>
                    Results.Ok(new {
                        pending=View(
                            await repository.ReadRecoveryAsync(identity,ct))
                    }))));

        app.MapPost(Base+"/prepare",
            (HttpContext http,RecoveryPrepareBody body) =>
                Authorized(http,true,async (identity,ct) =>
                {
                    var write = ApiHost.ReadWriteIdentity(http);

                    if (body.Payload.ValueKind!=JsonValueKind.Object)
                        return Results.BadRequest(new {
                            code="invalid_payload"
                        });

                    var entry = await repository.PrepareRecoveryAsync(
                        identity,write.IdempotencyKey,body.Path,
                        write.ExpectedVersion,body.Payload.GetRawText(),ct);

                    return Results.Ok(new { pending=View(entry) });
                }));

        app.MapPost(Base+"/execute",
            (Func<HttpContext,Task<IResult>>)(http =>
                Authorized(http,true,async (identity,ct) =>
                {
                    var write = ApiHost.ReadWriteIdentity(http);

                    var current = await repository.ReadRecoveryAsync(
                        identity,ct);

                    if (current is null ||
                        current.RequestKey!=write.IdempotencyKey ||
                        current.ExpectedVersion!=write.ExpectedVersion)
                        return Conflict();

                    var purpose = current.Path.StartsWith(
                        "/api/workspace/billing/",StringComparison.Ordinal)
                        ? ToolPurpose.Billing : ToolPurpose.Coordination;

                    var context = await contexts.AuthenticateAsync(
                        http.Request.Cookies[BrowserRequestBoundary.SessionCookie],
                        BrowserRequestBoundary.ReadCsrfHeader(http),
                        true,purpose,ct);

                    var entry = await repository.BeginRecoveryAsync(
                        identity,write.IdempotencyKey,ct);

                    var result = await ExecuteBusiness(
                        entry,context,coordinator,billing,ct);

                    if (result is IStatusCodeHttpResult {
                        StatusCode: int status })
                    {
                        await repository.FinishRecoveryAsync(
                            identity,entry.RequestKey,entry.Attempts,
                            status,CancellationToken.None);
                    }

                    return result;
                })));

        app.MapPost(Base+"/acknowledge",
            (Func<HttpContext,Task<IResult>>)(http =>
                Authorized(http,true,async (identity,ct) =>
                {
                    var write = ApiHost.ReadWriteIdentity(http);
                    var current = await repository.ReadRecoveryAsync(
                        identity,ct);

                    if (current is not null &&
                        (current.RequestKey!=write.IdempotencyKey ||
                         current.ExpectedVersion!=write.ExpectedVersion))
                        return Conflict();

                    await repository.AcknowledgeRecoveryAsync(
                        identity,write.IdempotencyKey,ct);

                    return Results.NoContent();
                })));
    }
}
