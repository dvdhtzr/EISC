using System.Globalization;
using System.Text.Json;
using EI.Agents;
using EI.Data;
using EI.Rules;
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
        EvaluationWorkspace evaluation,SupervisionWorkspace supervision,CancellationToken ct)
    {
        var segments = entry.Path.Split('/');
        var write = new WriteIdentity(
            entry.RequestKey,entry.ExpectedVersion);

        try
        {
            if (segments[3]=="billing" && segments[4]=="cases")
            {
                var calculated = await billing.CalculateDayAsync(context,
                    Uri.UnescapeDataString(segments[5]),
                    Uri.UnescapeDataString(segments[7]),
                    DateOnly.ParseExact(segments[9],"yyyy-MM-dd",CultureInfo.InvariantCulture),
                    write.IdempotencyKey,ct);
                return Results.Ok(new { calculated.Line,calculated.Outcome,calculated.Reason });
            }

            if (segments[3]=="billing")
                return await BillingBrowserEndpoints.ExecuteAsync(
                    billing,context,write,
                    Uri.UnescapeDataString(segments[5]),segments[6],
                    Body<BillingActionBody>(entry),ct);

            var caseId = Uri.UnescapeDataString(segments[4]);

            if (segments[5]=="billing-review")
                return Results.Ok(await billing.DecideAsync(context,new BillingReviewCommand(
                    caseId,write.IdempotencyKey,
                    int.Parse(write.ExpectedVersion,NumberStyles.None,CultureInfo.InvariantCulture),
                    Body<BillingReviewBody>(entry)),ct));

            if (segments[5]=="supervision")
                return Results.Content(segments.Length==9
                    ? await supervision.EndCoverageAsync(context,caseId,
                        Uri.UnescapeDataString(segments[7]),ct)
                    : await supervision.AssignAsync(context,new SupervisionAssignCommand(
                        caseId,write.IdempotencyKey,
                        int.Parse(write.ExpectedVersion,NumberStyles.None,CultureInfo.InvariantCulture),
                        segments[6]=="reassignment",Body<SupervisionAssignBody>(entry)),ct),
                    "application/json",statusCode:200);

            if (segments.Length==8 && segments[7]=="first-visit-task")
                return Results.Ok(await coordinator.OpenFirstVisitTaskAsync(context,
                    new FirstVisitTaskCommand(caseId,Uri.UnescapeDataString(segments[6]),
                        write.IdempotencyKey,write.ExpectedVersion),ct));

            if (segments.Length==8 && segments[3]=="cases" &&
                segments[5]=="delegated-reports" && segments[7]=="handoff")
            {
                var body=DelegatedBrowserHandoff.Parse(entry.Payload);
                var receipt=await coordinator.RecordDelegatedWorkHandoffAsync(context,
                    new DelegatedHandoffCommand(caseId,Uri.UnescapeDataString(segments[6]),
                        body.Decision,body.Finding),ct);
                using var json=JsonDocument.Parse(receipt);
                return Results.Ok(json.RootElement.Clone());
            }

            if (segments.Length==9 && segments[3]=="cases" &&
                segments[5]=="delegated-reports" && segments[7]=="followup" &&
                segments[8] is "link" or "reconcile")
            {
                var body=DelegatedBrowserFollowup.Parse(entry.Payload,segments[8]=="reconcile");
                var reportId=Uri.UnescapeDataString(segments[6]);
                var receipt=body.ReviewId is null
                    ? await coordinator.LinkDelegatedPrimaryFollowupAsync(context,caseId,reportId,body.EventId,ct)
                    : await coordinator.ReconcileDelegatedPrimaryFollowupAsync(context,caseId,reportId,body.EventId,body.ReviewId,ct);
                using var json=JsonDocument.Parse(receipt);
                return Results.Ok(json.RootElement.Clone());
            }

            if (segments.Length==10 && segments[3]=="cases" &&
                segments[5]=="temporary-coverage" && segments[7]=="tasks" && segments[9]=="report")
            {
                var body=DelegatedBrowserReport.Parse(entry.Payload);
                var receipt=await coordinator.RecordDelegatedWorkAsync(context,
                    new DelegatedWorkCommand(caseId,Uri.UnescapeDataString(segments[6]),
                        Uri.UnescapeDataString(segments[8]),write.IdempotencyKey,body.Activity,
                        body.OccurredAt,body.Summary,body.NextAction,body.RetryAt,null),ct);
                using var json=JsonDocument.Parse(receipt);
                return Results.Ok(json.RootElement.Clone());
            }

            if (segments.Length==7 &&
                segments[3]=="cases" &&
                segments[5]=="evaluation" &&
                segments[6] is "claim" or "complete")
            {
                using var payload = JsonDocument.Parse(entry.Payload);

                if (payload.RootElement.ValueKind!=JsonValueKind.Object ||
                    !int.TryParse(write.ExpectedVersion,
                        NumberStyles.None,CultureInfo.InvariantCulture,
                        out var version) || version<0)
                    throw new ArgumentException(
                        "Invalid evaluation responsibility request.");

                if (segments[6]=="claim")
                {
                    if (payload.RootElement.EnumerateObject().Any())
                        throw new ArgumentException(
                            "Claim payload must be empty.");

                    var assignment = await evaluation.ClaimFollowupAsync(
                        context,new EvaluationAssignmentCommand(
                            caseId,write.IdempotencyKey,version),ct);

                    return Results.Ok(assignment);
                }

                if (version<1 ||
                    payload.RootElement.EnumerateObject().Count()!=1 ||
                    !payload.RootElement.TryGetProperty(
                        "sourceBlobId",out var source) ||
                    source.ValueKind!=JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(source.GetString()))
                    throw new ArgumentException(
                        "Exact completion source required.");

                var completion = await evaluation.CompleteFollowupAsync(
                    context,new EvaluationCompletionCommand(
                        caseId,write.IdempotencyKey,version,
                        source.GetString()!),ct);

                return Results.Ok(completion);
            }

            if (segments.Length==7 &&
                segments[5]=="staffing" &&
                segments[6]=="monitoring")
            {
                if (!int.TryParse(write.ExpectedVersion,
                    NumberStyles.None,CultureInfo.InvariantCulture,
                    out var monitoringVersion) || monitoringVersion<0)
                    throw new ArgumentException(
                        "Invalid monthly monitoring version.");

                return Results.Ok(
                    await coordinator.RecordMonthlyMonitoringAsync(
                        context,new MonthlyMonitoringCommand(
                            caseId,write.IdempotencyKey,
                            monitoringVersion,
                            Body<MonthlyMonitoringBody>(entry)),ct));
            }

            if (segments.Length==9 && segments[5]=="services" && segments[7]=="staffing")
            {
                var serviceId=Uri.UnescapeDataString(segments[6]);
                if (!int.TryParse(write.ExpectedVersion,NumberStyles.None,
                        CultureInfo.InvariantCulture,out var staffingVersion) || staffingVersion<0)
                    throw new ArgumentException("Invalid staffing version.");
                if (segments[8]=="preferences")
                    return Results.Ok(await coordinator.RecordStaffingPreferenceAsync(context,
                        new StaffingPreferenceCommand(caseId,serviceId,write.IdempotencyKey,
                            staffingVersion,Body<StaffingPreferenceBody>(entry)),ct));
                if (segments[8]=="report")
                    return Results.Ok(await coordinator.RecordStaffingReportAsync(context,
                        new StaffingReportCommand(caseId,serviceId,write.IdempotencyKey,
                            staffingVersion,Body<StaffingReportBody>(entry)),ct));
                if (segments[8]=="delivery")
                    return Results.Ok(await coordinator.RecordStaffingDeliveryAsync(
                        context,new StaffingDeliveryCommand(
                            caseId,serviceId,write.IdempotencyKey,
                            staffingVersion,Body<StaffingDeliveryBody>(entry)),ct));

                if (segments[8]=="timing")
                    return Results.Ok(await coordinator.RecordStaffingTimingAsync(
                        context,new StaffingTimingCommand(
                            caseId,serviceId,write.IdempotencyKey,
                            staffingVersion,Body<StaffingTimingBody>(entry)),ct));

                if (segments[8]=="outreach")
                    return Results.Ok(
                        await coordinator.RecordStaffingOutreachAsync(
                            context,new StaffingOutreachCommand(
                                caseId,serviceId,write.IdempotencyKey,
                                staffingVersion,
                                Body<StaffingOutreachBody>(entry)),ct));

                throw new ArgumentException("Unsupported staffing operation.");
            }

            if (segments.Length==6 && segments[5]=="referral-exception")
                return await CoordinatorBrowserEndpoints.ReferralExceptionAsync(coordinator,context,write,caseId,
                    Body<ReferralExceptionBrowserBody>(entry),ct);
            if (segments.Length==6 && segments[5]=="referral-exception-source")
                return await CoordinatorBrowserEndpoints.ReferralExceptionSourceAsync(coordinator,context,write,caseId,
                    Body<ReferralExceptionSourceBody>(entry),ct);

            if (segments.Length==7 && segments[5]=="closing")
                return await CoordinatorBrowserEndpoints.ClosingAsync(
                    coordinator,context,write,caseId,segments[6],
                    Body<CaseClosingBody>(entry),ct);

            if (segments.Length==6 && segments[5]=="health-followup")
                return Results.Ok(await coordinator.AssignHealthFollowupAsync(context,
                    new StageTaskCommand(caseId,write.IdempotencyKey,write.ExpectedVersion),ct));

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

    internal static void Install(
        WebApplication app,
        BrowserCallContextAuthenticator contexts,
        ScopedEventRepository repository,
        CoordinatorWorkspace coordinator,BillingWorkspace billing,
        SupervisionWorkspace supervision)
    {
        // Serialize browser mutations within the existing single
        // API host. This closes the check-then-execute race between
        // direct writes and recovery preparation in that host.
        var mutationGate = new SemaphoreSlim(1,1);
        var evaluation = new EvaluationWorkspace(repository);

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

                var account = await contexts.ValidateAccountAsync(
                    token,csrf,mutation,ct);

                if (account is null)
                {
                    var current = mutation
                        ? await contexts.ValidateAccountAsync(
                            token,null,false,ct)
                        : null;

                    return current is null
                        ? Results.Unauthorized() : Results.StatusCode(403);
                }

                if (!account.Roles.Contains("coordinator") &&
                    !account.Roles.Contains("biller") &&
                    !account.Roles.Contains("supervisor") &&
                    !account.Roles.Contains("evaluator"))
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
                        ? ToolPurpose.Billing
                        : (current.Path.EndsWith(
                            "/evaluation/claim",StringComparison.Ordinal)
                           || current.Path.EndsWith(
                            "/evaluation/complete",StringComparison.Ordinal))
                            ? ToolPurpose.Evaluation
                            : current.Path.Split('/')[5] is "supervision" or "billing-review"
                                ? ToolPurpose.Audit
                                : ToolPurpose.Coordination;

                    var context = await contexts.AuthenticateAsync(
                        http.Request.Cookies[BrowserRequestBoundary.SessionCookie],
                        BrowserRequestBoundary.ReadCsrfHeader(http),
                        true,purpose,ct);

                    var entry = await repository.BeginRecoveryAsync(
                        identity,write.IdempotencyKey,ct);

                    var result = await ExecuteBusiness(
                        entry,context,coordinator,billing,evaluation,supervision,ct);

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
