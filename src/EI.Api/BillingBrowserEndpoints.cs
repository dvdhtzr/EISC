using System.Globalization;
using EI.Agents;
using EI.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Api;

public sealed record BillingActionBody(
    string? EvidenceId,string? NewLineId,string? Reason,
    string? ApprovalId=null,string? TransferAction=null,
    string? AttemptId=null,string? Destination=null);

internal static class BillingBrowserEndpoints
{
    private static async Task<IResult> AuthorizeAsync(
        HttpContext http,BrowserCallContextAuthenticator auth,bool write,
        Func<CallContext,CancellationToken,Task<IResult>> operation,
        ToolPurpose purpose=ToolPurpose.Billing)
    {
        try
        {
            var token = http.Request.Cookies[BrowserRequestBoundary.SessionCookie];
            var csrf = write ? BrowserRequestBoundary.ReadCsrfHeader(http) : null;
            var ct = http.RequestAborted;

            var context = await auth.TryAuthenticateAsync(
                token,csrf,write,purpose,ct);

            if (context is null)
            {
                if (!write) return Results.Unauthorized();

                var current = await auth.TryAuthenticateAsync(
                    token,null,false,purpose,ct);

                return current is null
                    ? Results.Unauthorized() : Results.StatusCode(403);
            }

            return await operation(context,ct);
        }
        catch (ApiHost.RequestRejected e)
        {
            return Results.Json(new { code=e.Code },statusCode:e.StatusCode);
        }
        catch (UnauthorizedAccessException)
        {
            return Results.StatusCode(403);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { code="invalid_request" });
        }
        catch (OperationConflictException e)
        {
            return Results.Conflict(new { code=e.Code });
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

    private static IResult Conflict() =>
        Results.Conflict(new { code="operation_conflict" });

    internal static void Install(WebApplication app,
        BrowserCallContextAuthenticator auth,BillingWorkspace workspace,
        ScopedEventRepository recovery)
    {
        app.MapGet("/api/workspace/billing/lines",
            (Func<HttpContext,Task<IResult>>)(http =>
                AuthorizeAsync(http,auth,false,
                    async (context,ct) =>
                        Results.Ok(await workspace.ReadQueueAsync(context,ct)))));

        app.MapGet("/api/workspace/billing/lines/{lineId}",
            (HttpContext http,string lineId) => AuthorizeAsync(http,auth,false,
                async (context,ct) =>
                    Results.Ok(await workspace.ReadLineAsync(context,lineId,ct))));

        // Review decisions and new days are saved through the recoverable path.
        app.MapGet("/api/workspace/billing/reviews",
            (Func<HttpContext,Task<IResult>>)(http =>
                AuthorizeAsync(http,auth,false,async (context,ct) =>
                    Results.Ok(await workspace.ReadReviewQueueAsync(context,ct)),
                    ToolPurpose.Audit)));

        app.MapGet("/api/workspace/cases/{caseId}/billing-review",
            (HttpContext http,string caseId) =>
                AuthorizeAsync(http,auth,false,async (context,ct) =>
                    Results.Ok(await workspace.ReadReviewAsync(context,caseId,ct)),
                    ToolPurpose.Audit));

        app.MapPost("/api/workspace/billing/lines/{lineId}/{operation}",
            (HttpContext http,string lineId,string operation,BillingActionBody body) =>
                AuthorizeAsync(http,auth,true,async (context,ct) =>
                {
                    var write = ApiHost.ReadWriteIdentity(http);
                    await MutationRecoveryEndpoints.RequireNoPendingAsync(
                        recovery,context,ct);
                    return await ExecuteAsync(
                        workspace,context,write,lineId,operation,body,ct);
                }));
    }

    internal static async Task<IResult> ExecuteAsync(
        BillingWorkspace workspace,CallContext context,
        WriteIdentity write,string lineId,string operation,
        BillingActionBody body,CancellationToken ct)
    {


                    if (!int.TryParse(write.ExpectedVersion,NumberStyles.None,
                        CultureInfo.InvariantCulture,out var revision) || revision<1)
                        throw new ArgumentException("Invalid revenue revision.");

                    var result = await workspace.ExecuteAsync(
                        context,lineId,operation,revision,write.IdempotencyKey,
                        new BillingActionInput(body.EvidenceId,body.NewLineId,
                            body.Reason,body.ApprovalId,body.TransferAction,
                            body.AttemptId,body.Destination),ct);

                    if (result.Reason=="conflicting_request_retransmission")
                        return Results.Conflict(new { code="idempotency_conflict" });

                    return Results.Ok(new { result.Line,result.Outcome,result.Reason });
    }
}
