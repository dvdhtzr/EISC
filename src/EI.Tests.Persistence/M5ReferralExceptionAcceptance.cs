using EI.Blobs;
using EI.Data;
using EI.Domain;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5ReferralExceptionAsync(NpgsqlConnection admin,string password,LocalBlobStore store,
        ScopedEventRepository repository,RepositoryIdentity identity,bool includeReview)
    {
        const string caseId="R34-AMBIG";
        const string taskSnapshot="""
            SELECT jsonb_agg(to_jsonb(t) ORDER BY t.id)::text FROM task t WHERE case_id='R34-AMBIG'
            """;
        var before=await Scalar(admin,taskSnapshot);
        var revenue=await Count(admin,"SELECT count(*) FROM revenue_line");
        var date=new DateTimeOffset(2026,9,10,12,0,0,TimeSpan.Zero);
        AppendEventRequest Evidence(string marker,string text,DateTimeOffset occurred,string? previous=null) =>
            new(caseId,"contact_attempt",null,"phone_attempt",null,null,
                [new ConfirmedFact(marker,text,"osc")],null,occurred,previous);
        async Task<string> Append(string marker,string text,string key,DateTimeOffset occurred) =>
            (await repository.AppendAsync(identity,Evidence(marker,text,occurred),key,"new")).Event.Id;
        var source=await Append("referral_exception_consent_unavailable_after_efforts",
            "Synthetic reported consent barrier","R34-EX-SOURCE",date);
        var first=await Append("referral_consent_effort_unsuccessful",
            "Synthetic unsuccessful consent effort one","R34-EX-EFFORT1",date);
        var second=await Append("referral_consent_effort_unsuccessful",
            "Synthetic unsuccessful consent effort two","R34-EX-EFFORT2",date.AddDays(1));
        var command=new ReferralExceptionCommand(caseId,"R34-EX-REPORT",0,
            "consent_unavailable_after_efforts",source,new DateOnly(2026,9,10),null,[first]);
        var wrong=(string)(await Scalar(admin,"SELECT id FROM event WHERE case_id='R34-UNREVIEWED' LIMIT 1"))!;
        await Reject<InvalidOperationException>(()=>repository.ReportReferralExceptionAsync(identity,
            command with { SourceEventId=wrong }));
        await Reject<ArgumentException>(()=>repository.ReportReferralExceptionAsync(identity,
            command with { UnsuccessfulEffortEventIds=[first,first] }));
        Check(await Count(admin,"SELECT count(*) FROM referral_exception_report")==0,"Rejected report retained state.");
        var one=await repository.ReportReferralExceptionAsync(identity,command);
        Check(one.Version==1 && one.AtAdmission.Status=="repeated_unsuccessful_efforts_not_established",
            "Single unsuccessful effort was accepted as repeated effort.");
        var replay=await repository.ReportReferralExceptionAsync(identity,command);
        Check(replay.Report.RevisionId==one.Report.RevisionId && replay.Version==1 &&
            await Count(admin,"SELECT count(*) FROM referral_exception_report")==1,"Replay duplicated report.");
        await Reject<InvalidOperationException>(()=>repository.ReportReferralExceptionAsync(identity,
            command with { UnsuccessfulEffortEventIds=[first,second] }));
        await Reject<InvalidOperationException>(()=>repository.ReportReferralExceptionAsync(identity,
            command with { IdempotencyKey="R34-EX-STALE" }));
        Console.WriteLine("M5_R34D1B1_EXACT_REPORT_AND_REPLAY_PASS");
        var amended=command with { IdempotencyKey="R34-EX-V2",ExpectedVersion=1,UnsuccessfulEffortEventIds=[first,second] };
        var two=await repository.ReportReferralExceptionAsync(identity,amended);
        Check(two.AtAdmission.Status=="independent_exception_review_required" &&
            two.AtAdmission.OriginalDeadline.Due==new DateOnly(2026,10,20),"Review or original deadline changed.");
        await Reject<ArgumentException>(()=>repository.AppendAsync(identity,Evidence("referral_exception_cleared",
            "Synthetic invalid evidence type replacement",date.AddDays(1),second),"R34-EX-INVALID-CORRECTION",second));
        var correction=(await repository.AppendAsync(identity,Evidence("referral_consent_effort_unsuccessful",
            "Synthetic corrected effort narrative",date.AddDays(1),second),"R34-EX-CORRECTION",second)).Event.Id;
        var held=await repository.ReadReferralExceptionAsync(identity,caseId);
        Check(held.History.Length==2 && !held.CurrentSourceEvidence &&
            held.CurrentAttention?.Status=="source_revision_hold","Correction did not hold exact evidence.");
        await Reject<InvalidOperationException>(()=>repository.ReportReferralExceptionAsync(identity,
            amended with { IdempotencyKey="R34-EX-OLD-SOURCE",ExpectedVersion=2 }));
        var clearance=await Append("referral_exception_cleared","Synthetic barrier cleared",
            "R34-EX-CLEAR",date.AddDays(2));
        var three=await repository.ReportReferralExceptionAsync(identity,amended with {
            IdempotencyKey="R34-EX-V3",ExpectedVersion=2,ClearanceEventId=clearance,
            UnsuccessfulEffortEventIds=[first,correction] });
        var read=await repository.ReadReferralExceptionAsync(identity,caseId);
        Check(three.AtAdmission.ResumeActionRequired && read.History.Length==3 && read.CurrentSourceEvidence &&
            read.CurrentAttention is { ResumeActionRequired:true, Status:"independent_exception_review_required" } &&
            read.History[1].Report.Efforts[1].EvidenceId==second,"Clearance lost history or implied approval.");
        Check(Equals(before,await Scalar(admin,taskSnapshot)) &&
            await Count(admin,"SELECT count(*) FROM revenue_line")==revenue,"Report changed tasks or revenue.");
        Console.WriteLine("M5_R34D1B1_SOURCE_HOLD_AND_RESUMPTION_PASS");
        await using(var runtime=new NpgsqlConnection(Connection("eisc_m2_probe",password)))
        {
            await runtime.OpenAsync();
            await Execute(runtime,"SELECT set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(runtime,"SELECT NOT has_table_privilege(current_user,'referral_exception_report','UPDATE') AND NOT has_table_privilege(current_user,'referral_exception_report','DELETE')"),
                "Runtime can mutate report history.");
        }
        if (includeReview) await VerifyM5ReferralExceptionReviewAsync(admin,password,store,repository,identity,
            amended with { ExpectedVersion=3,ClearanceEventId=clearance,UnsuccessfulEffortEventIds=[first,correction] },
            three.Report.RevisionId,two.Report.RevisionId,date.AddDays(2));
        int reportCount=includeReview ? 4 : 3;
        if (includeReview && IntakeBrowserCheckpoint is { } browser)
        {
            var browserKey=await browser("exception-submit") ??
                throw new InvalidOperationException("Browser exception request identity missing.");
            var actual=await repository.ReadReferralExceptionAsync(identity,caseId);
            var latest=actual.History.Last();
            Check(actual.History.Length==5 && latest.Report.Reason=="exceptional_family_circumstances" &&
                actual.CurrentAttention is { Status:"independent_exception_review_required" } &&
                actual.Reviews.Length==2 && Equals(before,await Scalar(admin,taskSnapshot)) &&
                await Count(admin,"SELECT count(*) FROM revenue_line")==revenue,
                "Browser report did not preserve review, tasks and revenue.");
            var browserSource=await repository.ReadAsOfAsync(identity,caseId,DateTimeOffset.UtcNow);
            Check(browserSource.Any(e=>e.Id==latest.Report.SourceEvidenceId && e.Kind=="written_update" &&
                e.ConfirmedFacts.Any(f=>f.Id=="referral_exception_exceptional_family_circumstances" &&
                    f.Text=="Synthetic browser family barrier evidence.")),"Browser source was not persisted.");
            var replayed=await repository.ReportReferralExceptionAsync(identity,new ReferralExceptionCommand(caseId,
                browserKey,4,"exceptional_family_circumstances",latest.Report.SourceEvidenceId,
                new DateOnly(2026,9,13),null,[]));
            Check(replayed.Report.RevisionId==latest.Report.RevisionId,"Browser exact replay failed.");
            reportCount=5;
            Console.WriteLine("M5_R34D1C_BROWSER_REPORT_REPLAY_PASS");
        }
        await Execute(admin,"""
            UPDATE assignment SET "end"=clock_timestamp() WHERE case_id='R34-AMBIG'
                AND agency_user_id='OSC-001' AND role='coordinator' AND scope='intake'
            """);
        await Reject<UnauthorizedAccessException>(()=>repository.ReadReferralExceptionAsync(identity,caseId));
        await Reject<UnauthorizedAccessException>(()=>repository.ReportReferralExceptionAsync(identity,command));
        Check(await Count(admin,"SELECT count(*) FROM referral_exception_report")==reportCount &&
            await True(admin,"SELECT eisc_verify_audit_chain()"),"History or audit chain invalid.");
        await Reject<UnauthorizedAccessException>(()=>repository.AppendAsync(identity,Evidence(
            "referral_exception_cleared","Synthetic revoked write",date),"R34-EX-REVOKED","new"));
        var restricted=await repository.ReadCoordinatorCaseAsync(identity,caseId);
        Check(!restricted.History.Events.Any(e=>e.ConfirmedFacts.Any(f=>
            f.Id.StartsWith("referral_exception_",StringComparison.Ordinal) ||
            f.Id.StartsWith("referral_consent_effort_",StringComparison.Ordinal))),
            "Revoked scope disclosed exception source facts.");
        Console.WriteLine("M5_R34D1B1_REVOKED_SCOPE_AND_AUDIT_PASS");
        if (includeReview) await ObserveIntakeBrowserAsync("exception-revoked");
    }
}
