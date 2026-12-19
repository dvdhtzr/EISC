using System.Text;
using EI.Blobs;
using EI.Data;
using EI.Data.Authentication;
using EI.Domain;
using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5ReferralExceptionReviewAsync(NpgsqlConnection admin,string password,
        LocalBlobStore store,ScopedEventRepository repository,RepositoryIdentity identity,
        ReferralExceptionCommand next,string reportId,string oldReportId,DateTimeOffset clearedAt)
    {
        const string caseId="R34-AMBIG", login="eisc_r34_exception_probe";
        var secret=LocalCredentialCrypto.NewToken();
        var directory=Path.Combine(Path.GetTempPath(),"eisc-r34-exception-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        await Execute(admin,$"""
            CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
            GRANT eisc_packet_operator TO {login};
            INSERT INTO mde_packet_principal(login_name,agency_id,actor_id) VALUES('{login}','AGY-A','R34-REVIEWER');
            """);
        try
        {
            const string tasks="SELECT jsonb_agg(to_jsonb(t) ORDER BY t.id)::text FROM task t WHERE case_id='R34-AMBIG'";
            var before=await Scalar(admin,tasks);
            var revenue=await Count(admin,"SELECT count(*) FROM revenue_line");
            var client=new PacketDocumentClient(Connection(login,secret),store);
            var runtime=new PacketDocumentClient(Connection("eisc_m2_probe",password),store);
            var owner=new PacketDocumentClient(Connection("postgres",password),store);
            var rejected=Path.Combine(directory,"rejected.pdf");
            var verified=Path.Combine(directory,"verified.pdf");
            var absent=Path.Combine(directory,"missing.pdf");
            await File.WriteAllBytesAsync(rejected,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC INCOMPLETE EXCEPTION EVIDENCE\n%%EOF\n"));
            await File.WriteAllBytesAsync(verified,Encoding.UTF8.GetBytes("%PDF-1.4\n% SYNTHETIC INDEPENDENT EXCEPTION EVIDENCE\n%%EOF\n"));
            string Copy()=>Path.Combine(directory,Guid.NewGuid().ToString("N")+".pdf");
            string Id()=>Guid.NewGuid().ToString("N");
            (string,string) Unexpected(string _,string __)=>throw new InvalidOperationException("Unauthorized inspection.");
            (string,string) Approve(string _,string __)=>("verified","Synthetic independently verified exception evidence");
            async Task Denied(string state,Func<Task> action)
            {
                try { await action(); }
                catch(PostgresException e) when(e.SqlState==state) { return; }
                throw new InvalidOperationException("Expected exception review rejection: "+state);
            }
            await Denied("42501",()=>runtime.ReviewReferralExceptionAsync(caseId,reportId,Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>owner.ReviewReferralExceptionAsync(caseId,reportId,Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>client.ReviewReferralExceptionAsync(caseId,reportId,Id(),0,absent,Copy(),Unexpected));
            await Execute(admin,"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES ('AGY-A','R34-EX-INDEPENDENT-SCOPE','R34-AMBIG','R34-REVIEWER','supervisor',
                'referral_exception_review',clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp());
                """);
            await Denied("42501",()=>client.ReviewReferralExceptionAsync("R34-GOOD",reportId,Id(),0,absent,Copy(),Unexpected));
            await Denied("42501",()=>client.ReviewReferralExceptionAsync(caseId,oldReportId,Id(),0,absent,Copy(),Unexpected));
            var badCopy=Copy();
            await Reject<InvalidDataException>(()=>client.ReviewReferralExceptionAsync(caseId,reportId,Id(),0,verified,badCopy,(_,_)=>{
                File.AppendAllText(badCopy,"changed"); return Approve("","");
            }));
            Console.WriteLine("M5_R34D1B2_OPERATOR_ADMISSION_PASS");
            var rejectedId=Id();
            await client.ReviewReferralExceptionAsync(caseId,reportId,rejectedId,0,rejected,Copy(),
                (_,_)=>("rejected","Synthetic incomplete supporting evidence"));
            var held=await repository.ReadReferralExceptionAsync(identity,caseId);
            Check(held.CurrentAttention is {Status:"exception_evidence_rejected",ResumeActionRequired:true} &&
                held.Reviews.Length==1,"Rejected review erased clearance or implied verification.");
            await Denied("23514",()=>client.ReviewReferralExceptionAsync(caseId,reportId,Id(),1,rejected,Copy(),Approve));
            Console.WriteLine("M5_R34D1B2_REJECTED_EVIDENCE_HOLD_PASS");
            await ObserveIntakeBrowserAsync("exception-rejected");
            var id=Id();
            await Denied("23514",()=>client.ReviewReferralExceptionAsync(caseId,reportId,Id(),0,verified,Copy(),Approve));
            var receipt=await client.ReviewReferralExceptionAsync(caseId,reportId,id,1,verified,Copy(),Approve);
            var replay=await client.ReviewReferralExceptionAsync(caseId,reportId,id,1,verified,Copy(),Approve);
            await Denied("23505",()=>client.ReviewReferralExceptionAsync(caseId,reportId,id,1,verified,Copy(),
                (_,_)=>("verified","Conflicting synthetic review finding")));
            var reviewed=await repository.ReadReferralExceptionAsync(identity,caseId);
            Check(receipt==id && replay==id && reviewed.Reviews.Length==2 &&
                reviewed.CurrentAttention is {Status:"reviewed_barrier_cleared",ResumeActionRequired:true} &&
                reviewed.CurrentAttention.OriginalDeadline.Due==new DateOnly(2026,10,20),
                "Verified report did not retain the original clock and review identity.");
            Console.WriteLine("M5_R34D1B2_EXACT_REVIEW_AND_REPLAY_PASS");
            await ObserveIntakeBrowserAsync("exception-verified");
            var oldClearance=next.ClearanceEventId!;
            var corrected=(await repository.AppendAsync(identity,new AppendEventRequest(caseId,"contact_attempt",null,
                "phone_attempt",null,null,[new ConfirmedFact("referral_exception_cleared","Synthetic corrected clearance","osc")],
                null,clearedAt,oldClearance),"R34-EX-REVIEW-CORRECTION",oldClearance)).Event.Id;
            var stale=await repository.ReadReferralExceptionAsync(identity,caseId);
            Check(!stale.CurrentSourceEvidence && stale.CurrentAttention?.Status=="source_revision_hold" &&
                stale.Reviews.Length==2,"Source correction failed to hold reviewed exception.");
            await ObserveIntakeBrowserAsync("exception-source-hold");
            await Denied("42501",()=>client.ReviewReferralExceptionAsync(caseId,reportId,id,1,absent,Copy(),Unexpected));
            var successor=await repository.ReportReferralExceptionAsync(identity,next with {
                IdempotencyKey="R34-EX-REVIEW-SUCCESSOR",ClearanceEventId=corrected,
                UnsuccessfulEffortEventIds=[next.UnsuccessfulEffortEventIds[0]] });
            var pending=await repository.ReadReferralExceptionAsync(identity,caseId);
            Check(pending.History.Length==4 && pending.Reviews.Length==2 &&
                pending.CurrentAttention?.Status=="repeated_unsuccessful_efforts_not_established",
                "Successor inherited approval or lost evidence.");
            await Denied("23514",()=>client.ReviewReferralExceptionAsync(caseId,successor.Report.RevisionId,Id(),0,verified,Copy(),Approve));
            Console.WriteLine("M5_R34D1B2_SUCCESSOR_INVALIDATION_PASS");
            await Denied("42501",()=>client.ReviewReferralExceptionAsync(caseId,successor.Report.RevisionId,Id(),0,verified,Copy(),(_,_)=>{
                Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}'").GetAwaiter().GetResult();
                return ("rejected","Synthetic decision after revoked binding");
            }));
            Check(await Count(admin,"SELECT count(*) FROM referral_exception_review")==2 &&
                Equals(before,await Scalar(admin,tasks)) && await Count(admin,"SELECT count(*) FROM revenue_line")==revenue &&
                await True(admin,"SELECT eisc_verify_audit_chain()"),"Review changed task, financial or audit state.");
            await using var probe=new NpgsqlConnection(Connection("eisc_m2_probe",password));
            await probe.OpenAsync();
            Check(await True(probe,"SELECT NOT has_table_privilege(current_user,'referral_exception_review','INSERT') AND NOT has_table_privilege(current_user,'referral_exception_review','UPDATE') AND NOT has_table_privilege(current_user,'referral_exception_review','SELECT')"),"Runtime has raw independent review authority.");
            Console.WriteLine("M5_R34D1B2_REVOKED_OPERATOR_AND_AUDIT_PASS");
        }
        finally
        {
            try { await Execute(admin,$"UPDATE mde_packet_principal SET revoked_at=clock_timestamp() WHERE login_name='{login}' AND revoked_at IS NULL; ALTER ROLE {login} NOLOGIN;"); }
            finally { Directory.Delete(directory,true); }
        }
    }
}
