using EI.Blobs;
using EI.Data;
using EI.Domain;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    // Set only by the protected, explicit browser qualification entry point.
    private static Func<string,Task<string?>>? IntakeBrowserCheckpoint;
    private static async Task ObserveIntakeBrowserAsync(string phase)
    {
        if (IntakeBrowserCheckpoint is { } browser) await browser(phase);
    }

    private static async Task VerifyM5IntakeActivityAsync(NpgsqlConnection admin, string password, LocalBlobStore store,
        ScopedEventRepository repository, RepositoryIdentity identity)
    {
        const string caseId = "R34-UNREVIEWED";
        // Privileged synthetic registration of a case-linked family participant,
        // not a consent or independent decision-authority grant.
        await Execute(admin,"""
            INSERT INTO event(agency_id,id,case_id,kind,author_id,participant_id,channel,
                confirmed_facts,bt_effective_at,st_known_at,created_by,created_at)
            VALUES ('AGY-A','R34-INTAKE-PARTICIPANT','R34-UNREVIEWED','contact','OSC-001',
                'R34-CAREGIVER','written_update','[]',clock_timestamp(),clock_timestamp(),'TEST',clock_timestamp());
            """);
        var start = new DateTimeOffset(2026,9,8,14,0,0,TimeSpan.Zero);
        var end = start.AddMinutes(15);
        var content = new PaponeContent("Initial intake", "Explained program", "Family response",
            "Family contacted", "Arrange meeting", null, "R34-CAREGIVER", "R34-CAREGIVER", null);
        var facts = new[] { new ConfirmedFact("F1","Family response","parent"),
            new ConfirmedFact("intake_initial_contact","Actual initial contact","osc") };
        var request = new AppendEventRequest(caseId,"service_coordination","R34-CAREGIVER",
            "live_phone",start,end,facts,null,start,null,content);
        var attempt = request with { Kind="contact_attempt",Channel="phone_attempt",ParticipantId=null,
            Start=null,End=null,Facts=[new ConfirmedFact("commitment","Retry tomorrow","osc")],
            Papone=content with { ParticipantId=null,ParticipantResponse=null,Outcome=null } };
        var before = await Scalar(admin,"""
            SELECT jsonb_agg(to_jsonb(t) ORDER BY t.id)::text FROM task t WHERE case_id='R34-UNREVIEWED'
                AND kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45')
            """);
        await repository.AppendWithFollowupAsync(identity,attempt,new FollowupCommitment("commitment",end.AddDays(1)),
            "R34-INTAKE-ATTEMPT","new");
        var snapshot = await repository.ReadCoordinatorCaseAsync(identity,caseId);
        Check(snapshot.IntakeActivity is [{Kind:"attempt"}],"Attempt counted as actual milestone.");
        await Reject<ArgumentException>(()=>repository.AppendAsync(identity,request with { Kind="voicemail",Channel="voicemail" },"R34-INTAKE-BAD-CHANNEL","new"));
        await Reject<ArgumentException>(()=>repository.AppendAsync(identity,request with { BusinessEffectiveAt=start.AddDays(-10),Start=null,End=null },"R34-INTAKE-BEFORE-REFERRAL","new"));
        await Reject<ArgumentException>(()=>repository.AppendAsync(identity,request with { Papone=content with { ParticipantResponse=null } },"R34-INTAKE-NO-RESPONSE","new"));
        Console.WriteLine("M5_R34C1_ATTEMPT_AND_INVALID_REPORT_PASS");
        var first = await repository.AppendAsync(identity,request,"R34-INTAKE-CONTACT","new");
        var replay = await repository.AppendAsync(identity,request,"R34-INTAKE-CONTACT","new");
        Check(replay.Replayed && replay.Event.Id==first.Event.Id,"Intake replay duplicated activity.");
        var meeting = await repository.AppendAsync(identity,request with { Channel="live_phone",
            Start=start.AddDays(2),End=end.AddDays(2),BusinessEffectiveAt=start.AddDays(2),
            Facts=[facts[0],new ConfirmedFact("intake_initial_appointment","Family requested phone appointment for scheduling reasons","osc")] },
            "R34-INTAKE-MEETING","new");
        Check(meeting.Event.ConfirmedFacts.Any(f=>f.Id=="intake_initial_appointment" &&
            f.Text=="Family requested phone appointment for scheduling reasons"),"Remote appointment reason lost.");
        var correction = await repository.AppendAsync(identity,request with { PreviousEventId=first.Event.Id,
            Papone=content with { Outcome="Clarified initial contact narrative" } },"R34-INTAKE-CORRECTION",first.Event.Id);
        snapshot = await repository.ReadCoordinatorCaseAsync(identity,caseId);
        var reports = snapshot.IntakeActivity ?? throw new InvalidOperationException("Intake projection missing.");
        Check(reports.Length==3 && reports.Any(r=>r.EventId==correction.Event.Id && r.Kind=="reported_initial_contact" &&
                r.OccurredOn==new DateOnly(2026,9,8)) &&
            reports.Any(r=>r.EventId==meeting.Event.Id && r.Kind=="reported_initial_appointment" && r.Channel=="live_phone"),
            "Actual report projection incorrect.");
        var stage = await repository.ReadOperationalStageAsync(identity,"intake",new StageReadCommand(caseId));
        Check(stage.Decision.GetProperty("intakeActivity").GetArrayLength()==3 &&
            stage.Decision.GetProperty("day45").GetString()=="2026-10-20","Intake projection changed original clock.");
        Check(Equals(before,await Scalar(admin,"""
            SELECT jsonb_agg(to_jsonb(t) ORDER BY t.id)::text FROM task t WHERE case_id='R34-UNREVIEWED'
                AND kind IN ('initial_contact','initial_appointment','mde_packet','referral_day_45')
            """)),"Reporting changed original deadline tasks.");
        Console.WriteLine("M5_R34C1_REPORTED_MILESTONES_ORIGINAL_CLOCK_PASS");
        await VerifyM5IntakeCompletionAsync(admin,password,store,repository,identity,first.Event.Id,
            correction.Event.Id,meeting.Event.Id,reports.Single(r=>r.Kind=="attempt").EventId);
        var historical = await Scalar(admin,"SELECT to_jsonb(t)::text FROM task t WHERE case_id='R34-UNREVIEWED' AND kind='initial_contact'");
        var laterCorrection=await repository.AppendAsync(identity,request with { PreviousEventId=correction.Event.Id,
            Papone=content with { Outcome="Further clarified completed contact" } },
            "R34-C2B1-LATER-CORRECTION",correction.Event.Id);
        var reconciled = await repository.ReadCoordinatorCaseAsync(identity,caseId);
        var historicalTask = reconciled.History.Tasks.Single(t=>t.Kind=="initial_contact");
        Check(historicalTask.Status=="closed" && historicalTask.ClosingEvidenceEventId==correction.Event.Id &&
            reconciled.IntakeCompletion!.Single(x=>x.TaskId==historicalTask.Id).Status=="reconciliation_required" &&
            Equals(historical,await Scalar(admin,"SELECT to_jsonb(t)::text FROM task t WHERE case_id='R34-UNREVIEWED' AND kind='initial_contact'")),
            "Correction did not preserve historical closure and expose the reconciliation hold.");
        Console.WriteLine("M5_R34C2B1_HISTORICAL_RECONCILIATION_PASS");
        await ObserveIntakeBrowserAsync("intake-reconciliation-held");
        await VerifyM5IntakeReconciliationAsync(admin,password,store,repository,identity,request,historicalTask.Id,correction.Event.Id,laterCorrection.Event.Id);
        await Execute(admin,"""
            UPDATE assignment SET "end"=clock_timestamp() WHERE case_id='R34-UNREVIEWED' AND scope='intake';
            """);
        await Reject<UnauthorizedAccessException>(()=>repository.AppendAsync(identity,request,"R34-INTAKE-CONTACT","new"));
        await Reject<UnauthorizedAccessException>(()=>repository.ReadOperationalStageAsync(identity,"intake",new StageReadCommand(caseId)));
        var restricted = await repository.ReadCoordinatorCaseAsync(identity,caseId);
        Check(restricted.IntakeCompletion is null,"Revoked intake scope disclosed completion metadata.");
        Console.WriteLine("M5_R34C2B1_REVOKED_PROJECTION_PASS");
        Check(restricted.IntakeActivity is null &&
            await True(admin,"SELECT eisc_verify_audit_chain()"),"Revoked intake scope disclosed projection or invalid audit.");
        Console.WriteLine("M5_R34C1_SCOPE_AND_AUDIT_PASS");
        var closedTask=await Scalar(admin,"SELECT id FROM task WHERE case_id='R34-UNREVIEWED' AND kind='initial_contact'");
        await Reject<UnauthorizedAccessException>(()=>repository.CloseFollowupAsync(identity,
            new TaskCloseCommand(caseId,(string)closedTask!,correction.Event.Id,"R34-C2-CONTACT","1")));
        Console.WriteLine("M5_R34C2A_REVOKED_SCOPE_PASS");
        await ObserveIntakeBrowserAsync("intake-reconciliation-revoked");
        await VerifyM5CombinedIntakeAsync(admin,password,store,repository,identity,request);
        await VerifyM5StageEvidenceReviewAsync(admin,password,store,repository,identity);
    }
}
