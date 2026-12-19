using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EI.Blobs;
using EI.Data;
using EI.Data.Authentication;
using EI.Domain;
using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5PaponeSigningAsync(NpgsqlConnection admin,string password)
    {
        const string reviewerId="R33-SIGNING-REVIEWER";
        const string reviewerLogin="eisc_r33_signing_probe";
        const string route="SYNTHETIC-SIGNING-SYSTEM";
        const string policy="R33-SYNTHETIC-SIGNING-POLICY";
        const string receipt="SYNTHETIC-EXTERNAL-RECEIPT-01";
        var directory=Path.Combine(Path.GetTempPath(),"eisc-papone-signing-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory,
            UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
        var reviewerPassword=LocalCredentialCrypto.NewToken();
        var key=RandomNumberGenerator.GetBytes(32);
        var secret=LocalCredentialCrypto.NewTotpSecret();
        try
        {
            await LocalAccountProvisioner.ProvisionAsync(Connection("postgres",password),
                Agency,reviewerId,"r33-signing-reviewer","supervisor",reviewerPassword,secret,key);
            await Execute(admin,$"""
                UPDATE user_account SET disabled_at=NULL,
                    argon2_hash='DISPOSABLE-TEST-ONLY',totp_secret='DISPOSABLE-TEST-ONLY'
                WHERE agency_id='AGY-A' AND id='OSC-001';
                CREATE ROLE {reviewerLogin} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE
                    NOREPLICATION NOBYPASSRLS PASSWORD '{reviewerPassword}';
                GRANT eisc_packet_operator TO {reviewerLogin};
                INSERT INTO mde_packet_principal(login_name,agency_id,actor_id)
                    VALUES('{reviewerLogin}','AGY-A','{reviewerId}');
                INSERT INTO policy_rule(agency_id,id,version,jurisdiction,activity,source_doc_id,
                    section,effective_from,rule_json,created_by,created_at)
                VALUES('AGY-A','{policy}',1,'NYC','papone_external_signing',
                    'SYNTHETIC-NOT-AUTHORITATIVE','acceptance only',CURRENT_DATE-1,
                    jsonb_build_object('approved',true,'system','{route}'),'TEST',clock_timestamp());
                """);
            var repository=new ScopedEventRepository(Connection("eisc_m2_probe",password),Agency);
            var identity=new RepositoryIdentity(Agency,"OSC-001","coordination");
            var start=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds());
            var end=start.AddMinutes(9);
            var content=new PaponeContent("Check service start","Asked about visits","No speech visit yet",
                "Speech remains unresolved","Call tomorrow","Prior contact available","PRN-001","PRN-001","E01");
            var facts=new[] { new ConfirmedFact("F1","No speech visit yet","parent"),
                new ConfirmedFact("commitment","Call tomorrow","osc") };
            var request=new AppendEventRequest(CaseId,"service_coordination","PRN-001","live_phone",start,end,
                facts,null,start,null,content);
            var result=await repository.AppendWithFollowupAsync(identity,request,
                new FollowupCommitment("commitment",end.AddDays(1)),"R33-SIGNING-NOTE","new");
            var target=result.Event.Id;
            var signedAt=new DateTimeOffset((DateTime)(await Scalar(admin,"SELECT clock_timestamp()"))!);
            var taskCount=await Count(admin,"SELECT count(*) FROM task");
            var eventCount=await Count(admin,"SELECT count(*) FROM event");
            using var store=new LocalBlobStore(new Uri("http://127.0.0.1:9000/"),
                RequiredEnvironment("EISC_M2_BLOB_KEY"),RequiredEnvironment("EISC_M2_BLOB_SECRET"));
            await store.ProvisionBucketsAsync();
            var reviewer=new PacketDocumentClient(Connection(reviewerLogin,reviewerPassword),store);
            var runtime=new PacketDocumentClient(Connection("eisc_m2_probe",password),store);
            string Copy()=>Path.Combine(directory,Guid.NewGuid().ToString("N")+".pdf");
            async Task Denied(string sqlState,Func<Task> action)
            {
                try { await action(); }
                catch (PostgresException error) when(error.SqlState==sqlState) { return; }
                throw new InvalidOperationException("Expected signing review rejection: "+sqlState);
            }
            var missing=Path.Combine(directory,"not-present.pdf");
            PaponeSigningDecision Unexpected(string _,string __)=>throw new InvalidOperationException("Unauthorized file inspection.");
            await Denied("42501",()=>runtime.ReviewPaponeSigningAsync(CaseId,target,Guid.NewGuid().ToString("N"),0,missing,Copy(),Unexpected));
            await Denied("42501",()=>reviewer.ReviewPaponeSigningAsync(CaseId,target,Guid.NewGuid().ToString("N"),0,missing,Copy(),Unexpected));
            await Execute(admin,$"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES('AGY-A','R33-SIGNING-ASSIGNMENT','DEMO-001','{reviewerId}','supervisor','documents_review',
                    clock_timestamp(),'OSC-001','TEST',clock_timestamp());
                """);
            await Denied("42501",()=>reviewer.ReviewPaponeSigningAsync("UNASSIGNED",target,Guid.NewGuid().ToString("N"),0,missing,Copy(),Unexpected));
            Check(await True(admin,"""
                SELECT NOT has_table_privilege('eisc_runtime','papone_signing_review','INSERT')
                    AND NOT has_table_privilege('eisc_runtime','papone_signing_review','SELECT')
                    AND NOT has_table_privilege('eisc_packet_operator','papone_signing_review','INSERT')
                """),"Unexpected direct signing-table privileges.");
            Console.WriteLine("M5_R33C1_SIGNING_ADMISSION_PASS");

            async Task<string> Digest(string eventId)
            {
                await using var connection=new NpgsqlConnection(Connection(reviewerLogin,reviewerPassword));
                await connection.OpenAsync();
                return (string)(await Scalar(connection,"SELECT eisc_papone_signing_source(@case_id,@target)->>'targetHash'",
                    ("case_id",CaseId),("target",eventId)))!;
            }
            var digest=await Digest(target);
            var path=Path.Combine(directory,"synthetic-receipt.pdf");
            // Synthetic media fixture, never a real or legally operative signature.
            await File.WriteAllBytesAsync(path,Encoding.UTF8.GetBytes($"%PDF-1.4\n% SYNTHETIC receipt {receipt} {digest} OSC-001 {signedAt:O} {route}\n%%EOF\n"));
            var verified=new PaponeSigningDecision("verified","Synthetic independent receipt inspection.",digest,"OSC-001",signedAt,route,receipt,policy,1);
            Task<string> Review(PaponeSigningDecision decision,int version,string? id=null,string? eventId=null)=>
                reviewer.ReviewPaponeSigningAsync(CaseId,eventId??target,id??Guid.NewGuid().ToString("N"),version,path,Copy(),
                    (note,_)=> { using var parsed=JsonDocument.Parse(note); Check(parsed.RootElement.GetProperty("targetHash").GetString() is { Length:64 },"Exact note digest absent."); return decision; });
            await Reject<InvalidDataException>(()=>Review(verified with { ReceiptNoteHash=new string('0',64) },0));
            await Denied("23514",()=>Review(verified with { SignerId=reviewerId },0));
            await Denied("23514",()=>Review(verified with { SignedAt=signedAt.AddDays(-1) },0));
            await Denied("23514",()=>Review(verified with { SignedAt=signedAt.AddDays(1) },0));
            await Denied("42501",()=>Review(verified with { SigningSystem="UNAPPROVED" },0));
            await Denied("42501",()=>Review(verified with { PolicyId="MISSING" },0));
            Check(await Count(admin,"SELECT count(*) FROM papone_signing_review")==0,"Invalid evidence created a signing record.");
            await Review(new PaponeSigningDecision("rejected","Synthetic receipt initially rejected."),0);
            Check(await True(admin,"SELECT count(*)=1 FROM papone_signing_review WHERE decision='rejected' AND signed_at IS NULL AND signer_id IS NULL"),"Rejection established signing metadata.");
            var id=Guid.NewGuid().ToString("N");
            Check(await Review(verified,1,id)==id,"Verified receipt identity mismatch.");
            Check(await Review(verified,1,id)==id,"Exact review replay failed.");
            await Denied("23505",()=>Review(verified with { Finding="Conflicting changed finding." },1,id));
            await Denied("23514",()=>Review(new PaponeSigningDecision("rejected","Synthetic stale review attempt."),0));
            Check(await Count(admin,"SELECT count(*) FROM papone_signing_review")==2,"Review replay duplicated evidence.");
            Check(await Scalar(admin,"""
                SELECT r.signed_at=@signed AND r.created_at>=r.signed_at AND r.signer_id='OSC-001'
                    AND r.target_hash=@digest AND r.policy_version=1 AND r.source_hash=b.hash
                    AND r.created_at>e.created_at AND e.papone_json->>'signatureStatus'='unsigned'
                FROM papone_signing_review r
                JOIN blob b ON b.agency_id=r.agency_id AND b.id=r.blob_id
                JOIN event e ON e.agency_id=r.agency_id AND e.id=r.target_event_id
                WHERE r.id=@id AND r.decision='verified'
                """,("signed",signedAt), ("digest",digest), ("id",id)) is true,"Exact receipt, signing time or immutable note binding failed.");
            Check(await Count(admin,"SELECT count(*) FROM task")==taskCount && await Count(admin,"SELECT count(*) FROM event")==eventCount,
                "Signing review changed clinical activity or task count.");
            var projected = (await repository.ReadCoordinatorCaseAsync(identity,CaseId)).PaponeSigningReviews;
            Check(projected.Length==2 && projected[0].EventId==target &&
                projected[0].ReviewId==id && projected[0].Status=="verified_external_evidence" &&
                projected[0].SignedAt==signedAt && projected[0].ReviewedAt>=signedAt &&
                projected[1].Status=="rejected", "Current signing metadata mismatch.");
            await Reject<UnauthorizedAccessException>(() => repository.ReadCoordinatorCaseAsync(identity,"UNASSIGNED"));
            Console.WriteLine("M5_R33C1_SIGNING_EVIDENCE_PASS");

            var corrected=await repository.AppendAsync(identity,request with { PreviousEventId=target,
                Papone=content with { Outcome="Clarified original narrative" } },"R33-SIGNING-CORRECTION",target);
            Check(corrected.Event.Papone is { SignatureStatus:"unsigned", SignedAt:null },"Correction inherited a signature.");
            await Denied("42501",()=>reviewer.ReviewPaponeSigningAsync(CaseId,target,Guid.NewGuid().ToString("N"),2,missing,Copy(),Unexpected));
            var correctedSnapshot=await repository.ReadCoordinatorCaseAsync(identity,CaseId);
            Check(correctedSnapshot.PaponeHistory.Any(e=>e.Id==target) &&
                correctedSnapshot.PaponeSigningReviews.All(r=>r.EventId==target) &&
                correctedSnapshot.PaponeSigningReviews[0].Status=="verified_external_evidence",
                "Correction lost historical signing evidence or inherited it.");
            var nextDigest=await Digest(corrected.Event.Id);
            Check(nextDigest!=digest,"Correction reused original note digest.");
            // Even a claimed digest for the corrected note cannot reuse a previously bound receipt.
            var correctedSigningTime=new DateTimeOffset((DateTime)(await Scalar(admin,"SELECT clock_timestamp()"))!);
            await Denied("23514",()=>Review(verified with { ReceiptNoteHash=nextDigest,
                SignedAt=correctedSigningTime },0,eventId:corrected.Event.Id));
            Check(await Count(admin,"SELECT count(*) FROM papone_signing_review")==2 &&
                await Count(admin,"SELECT count(*) FROM task")==taskCount,"Historical review or task changed on correction.");
            await Execute(admin,$"""
                INSERT INTO policy_rule(agency_id,id,version,jurisdiction,activity,source_doc_id,section,effective_from,rule_json,created_by,created_at)
                VALUES('AGY-A','{policy}',2,'NYC','papone_external_signing','SYNTHETIC-NOT-AUTHORITATIVE','revoked',CURRENT_DATE-1,
                    jsonb_build_object('approved',false,'system','{route}'),'TEST',clock_timestamp());
                """);
            var policyRevoked=await repository.ReadCoordinatorCaseAsync(identity,CaseId);
            Check(policyRevoked.PaponeSigningReviews[0].Status=="review_required" &&
                policyRevoked.PaponeSigningReviews[0].SignedAt==signedAt,
                "Policy revocation did not invalidate current verification.");
            var newSignedAt=new DateTimeOffset((DateTime)(await Scalar(admin,"SELECT clock_timestamp()"))!);
            await Denied("42501",()=>Review(verified with { ReceiptNoteHash=nextDigest,SignedAt=newSignedAt,
                ReceiptReference="SYNTHETIC-NEW-RECEIPT" },0,eventId:corrected.Event.Id));
            await Execute(admin,"""
                UPDATE assignment SET "end"=clock_timestamp() WHERE agency_id='AGY-A' AND id='R33-SIGNING-ASSIGNMENT';
                """);
            await Denied("42501",()=>reviewer.ReviewPaponeSigningAsync(CaseId,corrected.Event.Id,Guid.NewGuid().ToString("N"),0,missing,Copy(),Unexpected));
            await Denied("55000",()=>Execute(admin,$"UPDATE papone_signing_review SET finding='Attempted history rewrite' WHERE id='{id}'"));
            Check(await Count(admin,"SELECT count(*) FROM papone_signing_review")==2 && await True(admin,"SELECT eisc_verify_audit_chain()"),"Signing evidence or audit integrity changed.");
            var revokedSnapshot=await repository.ReadCoordinatorCaseAsync(identity,CaseId);
            Check(revokedSnapshot.PaponeSigningReviews.Length==2 &&
                revokedSnapshot.PaponeSigningReviews[0].Status=="review_required" &&
                revokedSnapshot.PaponeSigningReviews[0].SignedAt==signedAt &&
                revokedSnapshot.PaponeSigningReviews[1].Status=="rejected",
                "Revocation erased history or retained current verification.");
            Console.WriteLine("M5_R33C2_SIGNING_PROJECTION_PASS");
            Console.WriteLine("M5_R33C1_SIGNING_HISTORY_AND_REVOCATION_PASS");
            Console.WriteLine("M5_R33C1_SIGNING_BOUNDARY_PASS");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(secret);
            Directory.Delete(directory,true);
        }
    }
}
