using EI.Agents;
using EI.Data;
using EI.Domain;

namespace EI.Api;

public sealed record CoordinatorContactBody(
    string Kind,
    string Channel,
    DateTimeOffset? Start,
    DateTimeOffset? End,
    DateTimeOffset BusinessEffectiveAt,
    ConfirmedFact[] Facts,
    FollowupCommitment? Followup,
    PaponeContent? Papone = null,
    string? PreviousEventId = null);

public sealed record CoordinatorCompletionBody(
    string Text,
    DateTimeOffset BusinessEffectiveAt);

public sealed record CaseClosingBody(string? EvidenceId = null);

internal static partial class CoordinatorBrowserEndpoints
{
    internal static void InstallWrites(
        WebApplication app,
        BrowserCallContextAuthenticator authenticator,
        CoordinatorWorkspace workspace,ScopedEventRepository recovery)
    {
        app.MapPost("/api/workspace/cases/{caseId}/referral-exception",
            (HttpContext http,string caseId,ReferralExceptionBrowserBody body)=>
                WriteAsync(http,authenticator,recovery,(context,write,ct)=>
                    ReferralExceptionAsync(workspace,context,write,caseId,body,ct)));

        app.MapPost("/api/workspace/cases/{caseId}/referral-exception-source",
            (HttpContext http,string caseId,ReferralExceptionSourceBody body)=>
                WriteAsync(http,authenticator,recovery,(context,write,ct)=>
                    ReferralExceptionSourceAsync(workspace,context,write,caseId,body,ct)));

        app.MapPost(
            "/api/workspace/cases/{caseId}/contacts",
            (HttpContext http,
             string caseId,
             CoordinatorContactBody body) =>
                WriteAsync(http,authenticator,recovery,
                    (context,write,ct) => ContactAsync(workspace,context,write,caseId,body,ct)));

        app.MapPost(
            "/api/workspace/cases/{caseId}/tasks/{taskId}/completion-evidence",
            (HttpContext http,
             string caseId,
             string taskId,
             CoordinatorCompletionBody body) =>
                WriteAsync(http,authenticator,recovery,
                    (context,write,ct) => CompletionAsync(workspace,context,write,caseId,taskId,body,ct)));

        app.MapPost(
            "/api/workspace/cases/{caseId}/tasks/{taskId}/close",
            (HttpContext http,
             string caseId,
             string taskId,
             TaskCloseBody body) =>
                WriteAsync(http,authenticator,recovery,
                    (context,write,ct) => CloseAsync(workspace,context,write,caseId,taskId,body,ct)));

        app.MapPost(
            "/api/workspace/cases/{caseId}/health-followup",
            (HttpContext http,string caseId) =>
                WriteAsync(http,authenticator,recovery,
                    async (context,write,ct) => Results.Ok(
                        await workspace.AssignHealthFollowupAsync(context,
                            new StageTaskCommand(caseId,write.IdempotencyKey,
                                write.ExpectedVersion),ct))));

        app.MapPost(
            "/api/workspace/cases/{caseId}/closing/{step}",
            (HttpContext http,
             string caseId,
             string step,
             CaseClosingBody body) =>
                WriteAsync(http,authenticator,recovery,
                    (context,write,ct) => ClosingAsync(workspace,context,write,caseId,step,body,ct)));
    }

    // The case-level closing sequence: plan, then notification, then closure.
    // Packet transfers and visit links are not accepted here.
    internal static async Task<IResult> ClosingAsync(
        CoordinatorWorkspace workspace,CallContext context,
        WriteIdentity write,string caseId,string step,
        CaseClosingBody body,CancellationToken ct)
    {
        if (step=="plan" && body.EvidenceId is null)
            return Results.Ok(await workspace.PlanTransitionAsync(
                context,new ReviewTransitionCommand(
                    caseId,"plan_transition",null,null,
                    write.IdempotencyKey,write.ExpectedVersion),ct));

        var operation = step switch
        {
            "notification" => "record_cpse_notification",
            "closure" => "close_ei",
            _ => throw new ArgumentException("Unsupported closing step.")
        };

        return Results.Ok(await workspace.CompleteCaseActionAsync(
            context,new CompletionCommand(
                caseId,operation,body.EvidenceId ?? "",
                write.IdempotencyKey,write.ExpectedVersion),ct));
    }

    internal static async Task<IResult> ContactAsync(
        CoordinatorWorkspace workspace,CallContext context,
        WriteIdentity write,string caseId,CoordinatorContactBody body,
        CancellationToken ct)
    {

                        if (write.ExpectedVersion != (body.PreviousEventId ?? "new") ||
                            (body.PreviousEventId is not null &&
                             (body.Papone is null || body.Followup is not null)))
                            return Conflict();

                        RequireRecordedTime(
                            body.BusinessEffectiveAt);

                        var allowed = body.Kind switch
                        {
                            "service_coordination" =>
                                body.Channel is
                                    "live_phone" or "in_person",
                            "staffing_call" =>
                                body.Channel == "live_phone",
                            "voicemail" =>
                                body.Channel == "voicemail",
                            "contact_attempt" =>
                                body.Channel == "phone_attempt",
                            "written_update" =>
                                body.Channel == "written_update",
                            "filing" =>
                                body.Channel == "filing",
                            _ => false
                        };

                        if (!allowed ||
                            body.Facts is null ||
                            body.Facts.Length is < 1 or > 30 ||
                            body.Facts.Any(fact =>
                                fact is null ||
                                fact.Id.Length > 100 ||
                                fact.Text.Length > 4000 ||
                                (fact.AttributedTo !=
                                    context.ActorId &&
                                 fact.AttributedTo is not
                                    ("parent" or "staffer" or "osc"))))
                            throw new ArgumentException(
                                "Invalid confirmed contact facts.");

                        if (body.Start > DateTimeOffset.UtcNow ||
                            body.End > DateTimeOffset.UtcNow)
                            throw new ArgumentException(
                                "Future activity interval.");

                        if (body.Kind == "contact_attempt" &&
                            ((body.Followup is null && body.PreviousEventId is null) ||
                             body.Facts.Any(fact =>
                                fact.AttributedTo != "osc" &&
                                fact.AttributedTo != context.ActorId)))
                            throw new ArgumentException(
                                "An unanswered attempt requires " +
                                "coordinator-reported facts and a retry.");

                        var request = new AppendEventRequest(
                            caseId,body.Kind,body.Papone?.ParticipantId,body.Channel,
                            body.Start,body.End,body.Facts,null,
                            body.BusinessEffectiveAt,body.PreviousEventId,body.Papone);

                        var result =
                            await workspace.DocumentAsync(
                                context,
                                new DocumentationCommand(
                                    request,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion,
                                    body.Followup),
                                ct);

                        return Results.Ok(new EventResponse(
                            result.Event,result.DerivedTaskId));
    }

    internal static async Task<IResult> CompletionAsync(
        CoordinatorWorkspace workspace,CallContext context,
        WriteIdentity write,string caseId,string taskId,
        CoordinatorCompletionBody body,CancellationToken ct)
    {

                        if (write.ExpectedVersion != "new")
                            return Conflict();

                        RequireRecordedTime(
                            body.BusinessEffectiveAt);

                        if (string.IsNullOrWhiteSpace(body.Text) ||
                            body.Text.Length > 4000)
                            throw new ArgumentException(
                                "Confirmed completion fact required.");

                        var snapshot =
                            await workspace.ReadCaseAsync(
                                context,caseId,ct);

                        var task = snapshot.History.Tasks
                            .SingleOrDefault(t => t.Id == taskId);

                        if (task is null ||
                            task.Kind != "coordinator_followup")
                            throw new UnauthorizedAccessException(
                                "Coordinator follow-up required.");

                        var request = new AppendEventRequest(
                            caseId,
                            "coordinator_followup_completed",
                            null,"written_update",
                            null,null,
                            [
                                new ConfirmedFact(
                                    taskId,
                                    body.Text.Trim(),
                                    context.ActorId)
                            ],
                            null,
                            body.BusinessEffectiveAt,
                            null);

                        var result =
                            await workspace.DocumentAsync(
                                context,
                                new DocumentationCommand(
                                    request,
                                    write.IdempotencyKey,
                                    write.ExpectedVersion),
                                ct);

                        return Results.Ok(new EventResponse(
                            result.Event,result.DerivedTaskId));
    }

    internal static async Task<IResult> CloseAsync(
        CoordinatorWorkspace workspace,CallContext context,
        WriteIdentity write,string caseId,string taskId,
        TaskCloseBody body,CancellationToken ct) =>
        Results.Ok(await workspace.CloseTaskAsync(
            context,new TaskCloseCommand(
                caseId,taskId,body.EvidenceEventId,
                write.IdempotencyKey,write.ExpectedVersion),ct));
}
