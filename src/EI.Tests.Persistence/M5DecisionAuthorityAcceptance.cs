using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5DecisionAuthorityAsync(NpgsqlConnection admin,string password,
        LocalBlobStore store,ScopedEventRepository repository,RepositoryIdentity identity)
    {
        // Fictional independently registered source evidence. The admitted case
        // remains the same; no consent follows merely from a caregiver label.
        await RegisterRevenueBlob(admin,store,"R34-AUTHORITY-BLOB",new { syntheticAuthorityReview=true });
        await Execute(admin,"""
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
            VALUES ('AGY-A','R34-CAREGIVER','parent',true,'Synthetic foster caregiver','TEST',clock_timestamp());
            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
            VALUES ('AGY-A','R34-AMBIG-CONSENTS','R34-AMBIG','OSC-001','coordinator','consents',
                    clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp()),
                   ('AGY-A','R34-AMBIG-REVIEW','R34-AMBIG','R34-REVIEWER','supervisor','documents_review',
                    clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp());
            INSERT INTO plan(agency_id,id,case_id,version,signed_at,effective_from,document_blob_id,created_by,created_at)
            VALUES ('AGY-A','R34-PLAN','R34-AMBIG',1,'2026-09-07T12:00:00Z','2026-09-07',
                    'R34-AUTHORITY-BLOB','TEST',clock_timestamp());
            INSERT INTO service(agency_id,id,case_id,plan_id,plan_version,discipline,frequency,
                duration_minutes,mode,location,status,created_by,created_at)
            SELECT 'AGY-A',id,'R34-AMBIG','R34-PLAN',1,'speech','2x weekly',30,'home','home','waiting','TEST',clock_timestamp()
            FROM (VALUES ('R34-SERVICE-A'),('R34-SERVICE-B')) s(id);
            """);
        const string purpose="synthetic-service-coordination";
        async Task Evidence(string evidence,string record,int version,string service,string signer,
            string purposeValue,bool withdrawal=false)
        {
            var revoked=withdrawal ? "2026-11-04T12:00:00Z" : null;
            await RegisterRevenueBlob(admin,store,evidence+"-BLOB",new { record,version,service,signer,purposeValue,revoked });
            var revokedSql=withdrawal ? "'2026-11-04T12:00:00Z'::timestamptz" : "NULL::timestamptz";
            await Execute(admin,$"""
                INSERT INTO case_document_evidence(agency_id,id,case_id,kind,record_id,version,blob_id,
                    reviewer_id,payload,created_by,created_at)
                VALUES ('AGY-A','{evidence}','R34-AMBIG','consent','{record}',{version},'{evidence}-BLOB',
                    'R34-REVIEWER',jsonb_build_object('id','{record}','case_id','R34-AMBIG','version',{version},
                    'service_id','{service}','purpose','{purposeValue}','recipients',ARRAY['coordinator'],
                    'fields',ARRAY['service-status'],'channel','written','signer_id','{signer}',
                    'signed_at','2026-10-12T12:00:00Z'::timestamptz,'revoked_at',{revokedSql},
                    'evidence_blob_id','{evidence}-BLOB'),'R34-REVIEWER',clock_timestamp());
                """);
        }
        async Task Review(int version,string decision,string from,string? to=null)
        {
            var end=to is null ? "NULL::timestamptz" : $"'{to}'::timestamptz";
            await Execute(admin,$"""
                INSERT INTO decision_authority_review(agency_id,case_id,person_id,service_id,purpose,version,
                    relationship,decision,effective_from,effective_to,reviewer_id,blob_id,finding)
                VALUES ('AGY-A','R34-AMBIG','R34-CAREGIVER','R34-SERVICE-A','{purpose}',{version},
                    'foster_caregiver','{decision}','{from}'::timestamptz,{end},'R34-REVIEWER',
                    'R34-AUTHORITY-BLOB','Synthetic reviewed scope');
                """);
        }
        Task<DocumentWriteResult> Bind(string evidence,string expected="0") => repository.BindDocumentAsync(identity,
            "consent",new DocumentWriteCommand("R34-AMBIG",evidence,evidence+"-KEY",expected));
        await Evidence("R34-CONSENT-A","R34-CONSENT-A",1,"R34-SERVICE-A","R34-CAREGIVER",purpose);
        await Evidence("R34-CONSENT-B","R34-CONSENT-B",1,"R34-SERVICE-B","R34-CAREGIVER",purpose);
        await Evidence("R34-CONSENT-OTHER","R34-CONSENT-OTHER",1,"R34-SERVICE-A","PRN-001",purpose);
        await Evidence("R34-CONSENT-PURPOSE","R34-CONSENT-PURPOSE",1,"R34-SERVICE-A","R34-CAREGIVER","other-purpose");
        await Evidence("R34-CONSENT-LATER","R34-CONSENT-LATER",1,"R34-SERVICE-A","R34-CAREGIVER",purpose);
        await Evidence("R34-CONSENT-WITHDRAW","R34-CONSENT-A",2,"R34-SERVICE-A","R34-CAREGIVER",purpose,true);
        await Reject<InvalidOperationException>(()=>Bind("R34-CONSENT-A"));
        await Review(1,"hold","2026-09-01T00:00:00Z");
        await Reject<InvalidOperationException>(()=>Bind("R34-CONSENT-A"));
        await Review(2,"authorized","2026-10-13T00:00:00Z");
        await Reject<InvalidOperationException>(()=>Bind("R34-CONSENT-A"));
        await Review(3,"authorized","2026-09-01T00:00:00Z","2026-11-01T00:00:00Z");
        await Reject<InvalidOperationException>(()=>Bind("R34-CONSENT-A"));
        Check(await True(admin,"""
            SELECT NOT EXISTS (SELECT 1 FROM consent WHERE case_id='R34-AMBIG')
                AND NOT EXISTS (SELECT 1 FROM case_document_receipt WHERE case_id='R34-AMBIG')
                AND NOT has_table_privilege('eisc_m2_probe','decision_authority_review','SELECT')
                AND NOT has_table_privilege('eisc_m2_probe','decision_authority_review','INSERT')
                AND NOT has_table_privilege('eisc_m2_probe','decision_authority_review','UPDATE')
                AND NOT has_table_privilege('eisc_m2_probe','decision_authority_review','DELETE')
            """),"Unverified authority created consent or runtime can change review history.");
        // Independent guard must reject a direct runtime insertion even before the
        // ordinary evidence guard. No authority version or receipt can be invented.
        await using (var runtime=new NpgsqlConnection(Connection("eisc_m2_probe",password)))
        {
            await runtime.OpenAsync();
            await Execute(runtime,"SELECT set_config('eisc.agency_id','AGY-A',false)");
            try
            {
                await Execute(runtime,"""
                    INSERT INTO consent(agency_id,id,case_id,service_id,purpose,recipients,fields,channel,
                        signer_id,signed_at,version,evidence_blob_id,created_by,created_at)
                    VALUES ('AGY-A','R34-DIRECT','R34-AMBIG','R34-SERVICE-A','synthetic-service-coordination',
                        ARRAY['coordinator'],ARRAY['service-status'],'written','R34-CAREGIVER',
                        '2026-10-12T12:00:00Z',1,'R34-CONSENT-A-BLOB','OSC-001',clock_timestamp());
                    """);
                throw new InvalidOperationException("Runtime bypassed decision-authority guard.");
            }
            catch (PostgresException ex) when (ex.SqlState=="23514" &&
                ex.MessageText=="Verified decision authority required") { }
        }
        Console.WriteLine("M5_R34B2_AUTHORITY_HOLD_PASS");
        await Review(4,"authorized","2026-09-01T00:00:00Z");
        foreach (var evidence in new[] {"R34-CONSENT-B","R34-CONSENT-OTHER","R34-CONSENT-PURPOSE"})
            await Reject<InvalidOperationException>(()=>Bind(evidence));
        var accepted=await Bind("R34-CONSENT-A");
        var replay=await Bind("R34-CONSENT-A");
        Check(accepted==replay && await True(admin,"""
            SELECT (SELECT count(*) FROM consent WHERE case_id='R34-AMBIG')=1
                AND (SELECT count(*) FROM case_document_receipt WHERE case_id='R34-AMBIG')=1
                AND (SELECT decision_authority_version=4 FROM case_document_receipt WHERE case_id='R34-AMBIG')
            """),"Consent did not bind the exact independently reviewed version.");
        Console.WriteLine("M5_R34B2_EXACT_SCOPE_AND_RECEIPT_PASS");

        async Task<string> CurrentStatus()
        {
            var asOf=new DateTimeOffset((DateTime)(await Scalar(admin,"SELECT clock_timestamp()"))!);
            var history=await repository.ReadCaseHistoryAsync(identity,"R34-AMBIG",asOf);
            return history.Consents.Single(c=>c.Id=="R34-CONSENT-A").CurrentAuthorityStatus;
        }
        Check(await CurrentStatus()=="authority_current","Exact reviewed consent was not current.");
        await Execute(admin,"""
            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
            VALUES ('AGY-A','R34-LEGACY-CONSENTS','DEMO-001','OSC-001','coordinator','consents',
                    clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp()),
                   ('AGY-A','R34-LEGACY-REVIEW','DEMO-001','R34-REVIEWER','supervisor','documents_review',
                    clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp());
            """);
        await using (var runtime=new NpgsqlConnection(Connection("eisc_m2_probe",password)))
        {
            await runtime.OpenAsync();
            await Execute(runtime,"SELECT set_config('eisc.agency_id','AGY-A',false)");
            Check(await True(runtime,"""
                SELECT eisc_consent_authority_status('R34-AMBIG','R34-CONSENT-A',1,'OSC-001','coordinator')='authority_current'
                    AND eisc_consent_authority_status('R34-AMBIG','R34-CONSENT-A',1,'R34-REVIEWER','coordinator')='restricted'
                    AND eisc_consent_authority_status('R34-AMBIG','UNKNOWN',1,'R34-REVIEWER','coordinator')='restricted'
                    AND eisc_consent_authority_status('DEMO-001','CONSENT-SPCH',1,'OSC-001','coordinator')='review_required'
                """),"Current authority projection leaked or inferred legacy authority.");
        }
        Check(await True(admin,"SELECT NOT eisc_requires_decision_authority('DEMO-001')"),
            "Legacy case was silently enrolled.");
        await Execute(admin,"""
            INSERT INTO decision_authority_review(agency_id,case_id,person_id,service_id,purpose,version,
                relationship,decision,effective_from,reviewer_id,blob_id,finding)
            VALUES ('AGY-A','DEMO-001','PRN-001','SVC-SPCH-001','synthetic-service-coordination',1,
                'parent','authorized','2026-09-01T00:00:00Z','R34-REVIEWER',
                'R34-AUTHORITY-BLOB','Synthetic legacy case reconciliation');
            """);
        Check(await True(admin,"""
            SELECT eisc_requires_decision_authority('DEMO-001')
                AND eisc_consent_authority_status('DEMO-001','CONSENT-SPCH',1,'OSC-001','coordinator')='review_required'
            """),"Authority review silently rebound an existing consent.");
        Console.WriteLine("M5_R34B3A_LEGACY_ENROLLMENT_HOLD_PASS");
        Console.WriteLine("M5_R34B3A_CURRENT_AND_RESTRICTED_AUTHORITY_PASS");
        await Review(5,"revoked","2026-09-01T00:00:00Z");
        Check(await CurrentStatus()=="review_required","Revoked authority remained usable.");
        await Reject<InvalidOperationException>(()=>Bind("R34-CONSENT-LATER"));
        var withdrawal=await Bind("R34-CONSENT-WITHDRAW","1");
        Check(withdrawal.Version==2 && await True(admin,"""
            SELECT (SELECT count(*) FROM decision_authority_review WHERE case_id='R34-AMBIG')=5
                AND (SELECT count(*) FROM consent WHERE case_id='R34-AMBIG')=2
                AND (SELECT revoked_at IS NULL FROM consent WHERE id='R34-CONSENT-A' AND version=1)
                AND (SELECT revoked_at IS NOT NULL FROM consent WHERE id='R34-CONSENT-A' AND version=2)
                AND (SELECT decision_authority_version IS NULL FROM case_document_receipt WHERE evidence_id='R34-CONSENT-WITHDRAW')
                AND eisc_verify_audit_chain()
            """),"Withdrawal or historical decision-authority provenance was lost.");
        Console.WriteLine("M5_R34B2_REVOCATION_AND_WITHDRAWAL_PASS");
        Console.WriteLine("M5_R34B2_DECISION_AUTHORITY_PASS");
        Check(await CurrentStatus()=="withdrawn","Withdrawal was not visible in current authority status.");
        await Review(6,"authorized","2026-09-01T00:00:00Z");
        Check(await CurrentStatus()=="withdrawn","Later authority revived a withdrawn consent.");
        Console.WriteLine("M5_R34B3A_REVOKED_AND_WITHDRAWN_AUTHORITY_PASS");
    }
}
