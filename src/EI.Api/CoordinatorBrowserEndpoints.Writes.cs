using EI.Agents;
using EI.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Api;

internal static partial class CoordinatorBrowserEndpoints
{
    private static async Task<IResult> WriteAsync(
        HttpContext http,
        BrowserCallContextAuthenticator authenticator,
        ScopedEventRepository recovery,
        Func<CallContext,WriteIdentity,
            CancellationToken,Task<IResult>> operation)
    {
        try
        {
            var token = http.Request.Cookies[
                BrowserRequestBoundary.SessionCookie];

            var csrf =
                BrowserRequestBoundary.ReadCsrfHeader(http);

            var context =
                await authenticator.TryAuthenticateAsync(
                    token, csrf, true,
                    ToolPurpose.Coordination,
                    http.RequestAborted);

            if (context is null)
            {
                var current =
                    await authenticator.TryAuthenticateAsync(
                        token, null, false,
                        ToolPurpose.Coordination,
                        http.RequestAborted);

                return current is null
                    ? Results.Unauthorized()
                    : Results.StatusCode(403);
            }

            var write = ApiHost.ReadWriteIdentity(http);

            await MutationRecoveryEndpoints.RequireNoPendingAsync(
                recovery,context,http.RequestAborted);

            return await operation(
                context,write,http.RequestAborted);
        }
        catch (ApiHost.RequestRejected rejected)
        {
            return Results.Json(
                new { code = rejected.Code },
                statusCode: rejected.StatusCode);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.StatusCode(403);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new
            {
                code = "invalid_request"
            });
        }
        catch (OperationConflictException error)
        {
            return Results.Conflict(new { code = error.Code });
        }
        catch (InvalidOperationException)
        {
            return Conflict();
        }
        catch (PostgresException error)
            when (error.SqlState == "23505")
        {
            return Conflict();
        }
        catch (DbUpdateException error)
            when (error.InnerException is PostgresException
                  { SqlState: "23505" })
        {
            return Conflict();
        }
    }

    private static IResult Conflict() =>
        Results.Conflict(new
        {
            code = "operation_conflict"
        });

    private static void RequireRecordedTime(
        DateTimeOffset effectiveAt)
    {
        if (effectiveAt == default ||
            effectiveAt > DateTimeOffset.UtcNow)
            throw new ArgumentException(
                "A valid recorded activity time is required.");
    }
}
