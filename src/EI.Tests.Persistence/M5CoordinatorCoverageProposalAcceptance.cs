using System.Text.Json;
using EI.Data.Authentication;
using EI.Ingest;
using Npgsql;
using NpgsqlTypes;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5CoordinatorCoverageProposalAsync(NpgsqlConnection admin,string password)
    {
        const string caseId="R34-GOOD", login="eisc_r34_coverage_probe";
        var secret=LocalCredentialCrypto.NewToken();
        // Re-establish an explicitly separate synthetic event assignment after the earlier
        // revoked-scope regression. The original assignment remains historical.
        await Execute(admin,$"""
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
            VALUES('AGY-A','R34-COVERAGE-PERSON','staff',true,'Synthetic alternate coordinator','TEST',clock_timestamp());
            INSERT INTO user_account(agency_id,id,person_id,username,roles,argon2_hash,totp_secret,created_by,created_at)
            VALUES('AGY-A','R34-COVERAGE-TARGET','R34-COVERAGE-PERSON','r34-coverage-target',ARRAY['coordinator'],
                'DISPOSABLE-TEST-ONLY','DISPOSABLE-TEST-ONLY','TEST',clock_timestamp());
            INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
            VALUES('AGY-A','R34-COVERAGE-EVENTS','R34-GOOD','OSC-001','coordinator','events',
                clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp());
            CREATE ROLE {login} LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS PASSWORD '{secret}';
            GRANT eisc_coverage_operator TO {login};
            """);
        var browserKey=System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var browserSecret=LocalCredentialCrypto.NewTotpSecret();
        var browserPassword=LocalCredentialCrypto.NewToken();
        var primarySecret=LocalCredentialCrypto.NewTotpSecret();
        var primaryPassword=LocalCredentialCrypto.NewToken();
        var supervisorSecret=LocalCredentialCrypto.NewTotpSecret();
        var supervisorPassword=LocalCredentialCrypto.NewToken();
        try
        {
            // Enroll the existing synthetic recipient before any grant is issued.
            await LocalAccountProvisioner.ProvisionAsync(Connection("postgres",password),Agency,
                "R34-COVERAGE-TARGET","r34-coverage-target",null,browserPassword,browserSecret,browserKey);
            await LocalAccountProvisioner.ProvisionAsync(Connection("postgres",password),Agency,
                "OSC-001","synthetic-osc",null,primaryPassword,primarySecret,browserKey);
            await LocalAccountProvisioner.ProvisionAsync(Connection("postgres",password),Agency,
                "R34-REVIEWER","r34-reviewer",null,supervisorPassword,supervisorSecret,browserKey);
            await using var op=new NpgsqlConnection(Connection(login,secret));
            await op.OpenAsync();
            await using var runtime=new NpgsqlConnection(Connection("eisc_m2_probe",password));
            await runtime.OpenAsync();
            string Id()=>Guid.NewGuid().ToString("N");
            var end=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds());
            var allSources=(string[])(await Scalar(admin,"""
                SELECT array_agg(id ORDER BY id) FROM assignment WHERE case_id='R34-GOOD' AND agency_user_id='OSC-001'
                    AND role='coordinator' AND "start"<=clock_timestamp() AND ("end" IS NULL OR "end">clock_timestamp())
                """))!;
            var intake=(string)(await Scalar(admin,"""
                SELECT id FROM assignment WHERE case_id='R34-GOOD' AND agency_user_id='OSC-001' AND scope='intake'
                    AND ("end" IS NULL OR "end">clock_timestamp())
                """))!;
            var contact=(string)(await Scalar(admin,"SELECT id FROM task WHERE case_id='R34-GOOD' AND kind='initial_contact'"))!;
            var openTasks=(string[])(await Scalar(admin,"""
                SELECT array_agg(id ORDER BY id) FROM task WHERE case_id='R34-GOOD' AND owner_id='OSC-001' AND status='open'
                """))!;
            string[] selected=["R34-COVERAGE-EVENTS",intake];
            async Task<string> Submit(NpgsqlConnection conn,string id,int expected=0,string mode="temporary_coverage",
                DateTimeOffset? expires=null,string[]? sources=null,string[]? tasks=null,string reason="Synthetic ordinary coverage",
                string target="R34-COVERAGE-TARGET",string targetCase=caseId,string primary="OSC-001")
            {
                await using var cmd=new NpgsqlCommand("""
                    SELECT eisc_submit_coverage_proposal(@case,@id,@expected,@primary,@target,@mode,@ends,@sources,@tasks,@reason)::text
                    """,conn);
                cmd.Parameters.AddWithValue("case",targetCase);
                cmd.Parameters.AddWithValue("id",id);
                cmd.Parameters.AddWithValue("expected",expected);
                cmd.Parameters.AddWithValue("primary",primary);
                cmd.Parameters.AddWithValue("target",target);
                cmd.Parameters.AddWithValue("mode",mode);
                cmd.Parameters.Add("ends",NpgsqlDbType.TimestampTz).Value=(object?)(mode=="temporary_coverage" ? expires??end : expires)??DBNull.Value;
                cmd.Parameters.AddWithValue("sources",sources??selected);
                cmd.Parameters.AddWithValue("tasks",tasks??new[]{contact});
                cmd.Parameters.AddWithValue("reason",reason);
                return (string)(await cmd.ExecuteScalarAsync())!;
            }
            async Task Denied(string state,Func<Task> action)
            {
                try { await action(); }
                catch(PostgresException e) when(e.SqlState==state) { return; }
                throw new InvalidOperationException("Expected coverage proposal denial: "+state);
            }
            async Task<string> Inspect(NpgsqlConnection conn,string targetCase,string id)
                => (string)(await Scalar(conn,"SELECT eisc_inspect_coverage_proposal(@case,@id)::text",
                    ("case",targetCase),("id",id)))!;
            async Task<string> Command(string verb,string lines,int expectedExit=0)
            {
                using var input=new StringReader(lines);
                using var output=new StringWriter();
                var exit=await CoordinatorCoverageOperator.RunAsync(verb,input,output,()=>
                    expectedExit==0 ? Connection(login,secret) :
                    throw new InvalidOperationException("Unconfirmed operation opened a connection."));
                Check(exit==expectedExit,"Unexpected coverage operator result.");
                return output.ToString();
            }
            await Denied("42501",()=>Inspect(runtime,caseId,Id()));
            await Denied("42501",()=>Inspect(admin,caseId,Id()));
            await Denied("42501",()=>Inspect(op,caseId,Id()));
            await Denied("42501",()=>Submit(runtime,Id()));
            await Denied("42501",()=>Submit(admin,Id()));
            await Denied("42501",()=>Submit(op,Id()));
            await Execute(admin,$"INSERT INTO coordinator_coverage_principal(login_name,agency_id,actor_id) VALUES('{login}','AGY-A','R34-REVIEWER')");
            await Denied("42501",()=>Submit(op,Id()));
            await Execute(admin,"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES('AGY-A','R34-COVERAGE-APPROVAL','R34-GOOD','R34-REVIEWER','supervisor','coordination_assignment',
                    clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp());
                """);
            await Denied("42501",()=>Submit(op,Id(),targetCase:"R34-AMBIG"));
            await Denied("42501",()=>Inspect(op,"R34-AMBIG",Id()));
            await Denied("42501",()=>Inspect(op,caseId,Id()));
            var candidates=await Command("coverage-candidates",caseId);
            Check(candidates.Contains("planning_only",StringComparison.Ordinal) &&
                candidates.Contains(contact,StringComparison.Ordinal) &&
                candidates.Contains(intake,StringComparison.Ordinal) &&
                candidates.Contains("R34-COVERAGE-EVENTS",StringComparison.Ordinal),
                "Scoped planning facts missing.");
            Console.WriteLine("M5_R34D2B2_SCOPED_PLANNING_PASS");
            await Denied("42501",()=>Execute(op,"SELECT * FROM coordinator_coverage_proposal"));
            await Denied("42501",()=>Execute(op,"SELECT * FROM coordinator_coverage_principal"));
            await Denied("42501",()=>Execute(op,"UPDATE assignment SET scope='events' WHERE false"));
            await Denied("42501",()=>Execute(op,"UPDATE task SET owner_id='R34-COVERAGE-TARGET' WHERE false"));
            Check(await True(admin,"""
                SELECT NOT has_table_privilege('eisc_coverage_operator','coordinator_coverage_proposal','INSERT')
                AND NOT has_table_privilege('eisc_runtime','coordinator_coverage_proposal','SELECT')
                AND NOT has_table_privilege('eisc_packet_operator','coordinator_coverage_proposal','SELECT')
                AND NOT has_function_privilege('eisc_packet_operator',
                  'eisc_submit_coverage_proposal(text,text,integer,text,text,text,timestamptz,text[],text[],text)','EXECUTE')
                AND NOT has_function_privilege('eisc_runtime','eisc_inspect_coverage_proposal(text,text)','EXECUTE')
                AND NOT has_function_privilege('eisc_packet_operator','eisc_inspect_coverage_proposal(text,text)','EXECUTE')
                """),"Coverage privilege boundary was expanded.");
            Console.WriteLine("M5_R34D2B1_EXACT_OPERATOR_ADMISSION_PASS");

            await Execute(admin,"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES('AGY-A','R34-COVERAGE-OVERLAP','R34-GOOD','R34-COVERAGE-TARGET','coordinator','events',
                    clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp());
                """);
            await Denied("23514",()=>Submit(op,Id()));
            await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='R34-COVERAGE-OVERLAP'");
            await Execute(admin,"UPDATE user_account SET disabled_at=clock_timestamp() WHERE id='R34-COVERAGE-TARGET'");
            await Denied("42501",()=>Submit(op,Id()));
            await Execute(admin,"UPDATE user_account SET disabled_at=NULL WHERE id='R34-COVERAGE-TARGET'");

            const string caseSnapshot="""
                SELECT jsonb_build_object('case',(SELECT to_jsonb(c) FROM "case" c WHERE id='R34-GOOD'),
                    'tasks',(SELECT jsonb_agg(to_jsonb(t) ORDER BY t.id) FROM task t WHERE case_id='R34-GOOD'),
                    'assignments',(SELECT jsonb_agg(to_jsonb(a) ORDER BY a.id) FROM assignment a WHERE case_id='R34-GOOD'),
                    'revenue',(SELECT count(*) FROM revenue_line))::text
                """;
            var before=await Scalar(admin,caseSnapshot);
            await Denied("23514",()=>Submit(op,Id(),expires:DateTimeOffset.UtcNow.AddSeconds(-1)));
            await Denied("22023",()=>Submit(op,Id(),sources:[intake,intake]));
            await Denied("23514",()=>Submit(op,Id(),sources:[intake]));
            await Denied("23514",()=>Submit(op,Id(),tasks:["wrong-task"]));
            await Denied("23514",()=>Submit(op,Id(),target:"OSC-001"));
            await Denied("23514",()=>Submit(op,Id(),mode:"permanent_reassignment",sources:selected,tasks:openTasks));
            await Denied("23514",()=>Submit(op,Id(),mode:"permanent_reassignment",sources:allSources,tasks:[contact]));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_coverage_proposal")==0,"Rejected proposals persisted.");
            var tempId=Id();
            var lines=string.Join("\n",caseId,tempId,"0","OSC-001","R34-COVERAGE-TARGET",
                "temporary_coverage",end.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",System.Globalization.CultureInfo.InvariantCulture),
                string.Join(",",selected),contact,"Synthetic ordinary coverage");
            await Command("coverage-propose",lines+"\nCANCEL",2);
            Check(await Count(admin,"SELECT count(*) FROM coordinator_coverage_proposal")==0,
                "Unconfirmed proposal persisted.");
            var recorded=await Command("coverage-propose",lines+"\nRECORD PROPOSAL "+tempId);
            var first=(string)(await Scalar(admin,"SELECT result_json::text FROM coordinator_coverage_proposal WHERE id=@id",("id",tempId)))!;
            Check(recorded.Contains(first,StringComparison.Ordinal),"Operator did not print exact persisted receipt.");
            var readback=await Command("coverage-inspect",caseId+"\n"+tempId);
            Check(readback.Contains(first,StringComparison.Ordinal) &&
                await Inspect(op,caseId,tempId)==first,"Historical inspection altered receipt.");
            Console.WriteLine("M5_R34D2B2_CONFIRMED_OPERATOR_AND_RECEIPT_PASS");
            var replay=await Submit(op,tempId);
            var commandReplay=await Command("coverage-propose",lines+"\nRECORD PROPOSAL "+tempId);
            Check(commandReplay.Contains(first,StringComparison.Ordinal),"Operator replay altered historical receipt.");
            Check(first==replay,"Exact proposal replay changed its immutable result.");
            using(var receipt=JsonDocument.Parse(first))
            {
                var r=receipt.RootElement;
                var t=r.GetProperty("tasks")[0];
                Check(r.GetProperty("status").GetString()=="proposal_only" &&
                    r.GetProperty("proposedPrimaryId").GetString()=="OSC-001" &&
                    r.GetProperty("originalReferralDate").GetString()=="2026-09-05" &&
                    r.GetProperty("approvalAssignmentIds")[0].GetString()=="R34-COVERAGE-APPROVAL" &&
                    r.GetProperty("scopes").GetArrayLength()==2 &&
                    r.GetProperty("tasks").GetArrayLength()==1 &&
                    t.GetProperty("taskId").GetString()==contact &&
                    !t.GetProperty("transferOwnership").GetBoolean() &&
                    t.GetProperty("originalDeadlineBasis").GetString()==(string?)(await Scalar(admin,
                        "SELECT deadline_basis FROM task WHERE id=@id",("id",contact))),
                    "Temporary proposal changed source facts or ownership.");
            }
            await Denied("23505",()=>Submit(op,tempId,reason:"Changed request reason"));
            await Denied("23514",()=>Submit(op,Id()));
            var permanent=await Submit(op,Id(),1,"permanent_reassignment",sources:allSources,tasks:openTasks);
            using(var receipt=JsonDocument.Parse(permanent))
            {
                var r=receipt.RootElement;
                Check(r.GetProperty("version").GetInt32()==2 &&
                    r.GetProperty("status").GetString()=="proposal_only" &&
                    r.GetProperty("proposedPrimaryId").GetString()=="R34-COVERAGE-TARGET" &&
                    r.GetProperty("tasks").GetArrayLength()==openTasks.Length &&
                    r.GetProperty("scopes").GetArrayLength()==allSources.Length &&
                    r.GetProperty("tasks").EnumerateArray().All(t=>t.GetProperty("transferOwnership").GetBoolean()),
                    "Permanent proposal omitted exact current work or grants.");
            }
            Check(await Count(admin,"SELECT count(*) FROM coordinator_coverage_proposal")==2 &&
                Equals(before,await Scalar(admin,caseSnapshot)),"Proposals changed operational assignment, task or revenue state.");
            await Denied("55000",()=>Execute(admin,"UPDATE coordinator_coverage_proposal SET version=99"));
            await Denied("55000",()=>Execute(admin,"DELETE FROM coordinator_coverage_proposal"));
            // The new dependent ledger rejects a parent-only truncate before
            // its append-only trigger runs. Including all dependents must still
            // reach the immutable-history trigger, not permit erasure.
            await Denied("0A000",()=>Execute(admin,"TRUNCATE coordinator_coverage_proposal"));
            await Denied("55000",()=>Execute(admin,"TRUNCATE coordinator_coverage_proposal,coordinator_temporary_coverage,coordinator_temporary_coverage_revocation,coordinator_delegated_work,coordinator_delegated_work_handoff,coordinator_delegated_followup,coordinator_delegated_followup_reconciliation,coordinator_permanent_reassignment"));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_coverage_proposal")==2,
                "Truncation attempts removed immutable proposal history.");
            Console.WriteLine("M5_R34D2B1_EXACT_SNAPSHOT_AND_REPLAY_PASS");
            Console.WriteLine("M5_R34D2B1_NO_OPERATIONAL_MUTATION_PASS");

            // Prior proposal-only assertions above are retained. A new grant
            // requires a new, current exact temporary proposal.
            async Task<string> Activate(NpgsqlConnection conn,string id) =>
                (string)(await Scalar(conn,"SELECT eisc_activate_temporary_coverage(@case,@id)::text",
                    ("case",caseId),("id",id)))!;
            await Denied("42501",()=>Activate(runtime,tempId));
            await Denied("42501",()=>Activate(admin,tempId));
            await Denied("23514",()=>Activate(op,tempId));
            var activationId=Id();
            await Submit(op,activationId,2);
            await Command("coverage-activate",caseId+"\n"+activationId+"\nCANCEL",2);
            Check(await Count(admin,"SELECT count(*) FROM coordinator_temporary_coverage")==0,
                "Unconfirmed temporary coverage persisted.");
            await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp()+interval '1 hour' WHERE id='R34-COVERAGE-EVENTS'");
            await Denied("23514",()=>Activate(op,activationId));
            await Execute(admin,"UPDATE assignment SET \"end\"=NULL WHERE id='R34-COVERAGE-EVENTS'");
            await Execute(admin,"UPDATE user_account SET disabled_at=clock_timestamp() WHERE id='R34-COVERAGE-TARGET'");
            await Denied("23514",()=>Activate(op,activationId));
            await Execute(admin,"UPDATE user_account SET disabled_at=NULL WHERE id='R34-COVERAGE-TARGET'");
            Check(await Count(admin,"SELECT count(*) FROM coordinator_temporary_coverage")==0,
                "Rejected activation persisted.");
            Console.WriteLine("M5_R34D2C1_EXACT_ACTIVATION_ADMISSION_PASS");

            var activation=await Command("coverage-activate",caseId+"\n"+activationId+"\nACTIVATE COVERAGE "+activationId);
            var activated=(string)(await Scalar(admin,"SELECT result_json::text FROM coordinator_temporary_coverage WHERE proposal_id=@id",("id",activationId)))!;
            Check(activation.Contains(activated,StringComparison.Ordinal) && await Activate(op,activationId)==activated,
                "Exact activation receipt or replay mismatch.");
            Check(await Count(admin,"SELECT count(*) FROM coordinator_temporary_coverage")==1 &&
                Equals(before,await Scalar(admin,caseSnapshot)),
                "Temporary coverage changed ordinary assignments, ownership, deadlines or revenue.");
            Check(await True(admin,"""
                SELECT starts_at>=p.created_at AND ends_at=(p.result_json->>'endsAt')::timestamptz
                    AND g.result_json->>'access'='selected_task_metadata_only'
                FROM coordinator_temporary_coverage g JOIN coordinator_coverage_proposal p
                    ON p.agency_id=g.agency_id AND p.id=g.proposal_id
                """),"Temporary coverage backdated or changed the approved interval.");
            await Denied("55000",()=>Execute(admin,"UPDATE coordinator_temporary_coverage SET ends_at=clock_timestamp()"));
            await Denied("55000",()=>Execute(admin,"DELETE FROM coordinator_temporary_coverage"));
            await Denied("42501",()=>Execute(op,"SELECT * FROM coordinator_temporary_coverage"));
            await Denied("42501",()=>Execute(runtime,"SELECT * FROM coordinator_temporary_coverage"));
            Console.WriteLine("M5_R34D2C1_IMMUTABLE_BOUNDED_GRANT_PASS");

            var repo=new EI.Data.ScopedEventRepository(Connection("eisc_m2_probe",password),Agency);
            var targetIdentity=new EI.Data.RepositoryIdentity(Agency,"R34-COVERAGE-TARGET","coordination");
            var work=await repo.ReadTemporaryCoverageAsync(targetIdentity,caseId);
            using(var receipt=JsonDocument.Parse(work))
            {
                var r=receipt.RootElement;
                Check(r.GetProperty("status").GetString()=="active_task_coverage" &&
                    r.GetProperty("tasks").GetArrayLength()==1 &&
                    r.GetProperty("tasks")[0].GetProperty("taskId").GetString()==contact,
                    "Recipient cannot see exact bounded task metadata.");
            }
            await Reject<UnauthorizedAccessException>(()=>repo.ReadTemporaryCoverageAsync(
                new EI.Data.RepositoryIdentity(Agency,"OSC-001","coordination"),caseId));
            await Reject<UnauthorizedAccessException>(()=>repo.ReadTemporaryCoverageAsync(targetIdentity,"R34-AMBIG"));
            await Reject<UnauthorizedAccessException>(()=>repo.ReadCaseHistoryAsync(targetIdentity,caseId,DateTimeOffset.UtcNow));
            Console.WriteLine("M5_R34D2C1_RECIPIENT_SCOPE_AND_NO_GENERAL_ACCESS_PASS");

            var primaryIdentity=new EI.Data.RepositoryIdentity(Agency,"OSC-001","coordination");
            var eventCount=await Count(admin,"SELECT count(*) FROM event");
            var now=DateTimeOffset.UtcNow;
            var report=new EI.Data.DelegatedWorkCommand(caseId,activationId,contact,Id(),"contact_attempt",
                now,"Synthetic attempted contact; no answer.","Retry the family contact.",now.AddDays(1),null);
            await Reject<UnauthorizedAccessException>(()=>repo.RecordDelegatedWorkAsync(primaryIdentity,report));
            await Reject<UnauthorizedAccessException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,report with {CaseId="R34-AMBIG"}));
            await Reject<UnauthorizedAccessException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,report with {TaskId=openTasks.First(t=>t!=contact)}));
            await Reject<UnauthorizedAccessException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,report with {ProposalId=tempId}));
            await Reject<ArgumentException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,report with {OccurredAt=now.AddDays(-1)}));
            await Reject<ArgumentException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,report with {OccurredAt=now.AddDays(1)}));
            await Reject<ArgumentException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,report with {RetryAt=null}));
            await Reject<ArgumentException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,report with {Activity="signed_consent"}));
            await Reject<ArgumentException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,report with {ParticipantId="R34-CAREGIVER"}));
            await Reject<UnauthorizedAccessException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,
                report with {Activity="reported_live_contact",ParticipantId="R34-CAREGIVER"}));
            await Denied("42501",()=>Execute(op,"SELECT * FROM coordinator_delegated_work"));
            await Denied("42501",()=>Execute(runtime,"SELECT * FROM coordinator_delegated_work"));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_delegated_work")==0,"Denied report persisted.");
            Console.WriteLine("M5_R34D2C2_EXACT_DELEGATED_REPORT_ADMISSION_PASS");

            var reportReceipt=await repo.RecordDelegatedWorkAsync(targetIdentity,report);
            Check(await repo.RecordDelegatedWorkAsync(targetIdentity,report)==reportReceipt,
                "Exact report replay changed the receipt.");
            await Reject<InvalidOperationException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,report with {Summary="Changed summary."}));
            await Reject<InvalidOperationException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,report with {RequestId=Id()}));
            using(var receipt=JsonDocument.Parse(reportReceipt))
            {
                var r=receipt.RootElement;
                Check(r.GetProperty("status").GetString()=="reported_for_primary_review" &&
                    r.GetProperty("actorId").GetString()==targetIdentity.ActorId &&
                    r.GetProperty("originalOwnerId").GetString()==primaryIdentity.ActorId &&
                    r.GetProperty("taskId").GetString()==contact &&
                    r.GetProperty("participantId").ValueKind==JsonValueKind.Null,
                    "Attempt report implied actual family contact or changed task ownership.");
            }
            await Denied("55000",()=>Execute(admin,"UPDATE coordinator_delegated_work SET occurred_at=clock_timestamp()"));
            await Denied("55000",()=>Execute(admin,"DELETE FROM coordinator_delegated_work"));
            await Reject<UnauthorizedAccessException>(()=>repo.CloseFollowupAsync(targetIdentity,
                new EI.Data.TaskCloseCommand(caseId,contact,report.RequestId,Id(),"1")));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_delegated_work")==1 &&
                await Count(admin,"SELECT count(*) FROM event")==eventCount &&
                Equals(before,await Scalar(admin,caseSnapshot)),"Delegated attempt changed ordinary workflow state.");
            Console.WriteLine("M5_R34D2C2_IMMUTABLE_REPORT_AND_NO_IMPLICIT_CLOSURE_PASS");

            var overlapId=Id();
            await Submit(op,overlapId,3);
            await Denied("23514",()=>Activate(op,overlapId));
            await VerifyM5ReferralRoutingAsync(admin,password);
            var renderedReportKey=await VerifyM5TemporaryCoverageBrowserReadAsync(password,browserPassword,browserSecret,browserKey,
                primaryPassword,primarySecret,caseId,activationId,contact,async () =>
                {
                    await Execute(admin,"UPDATE user_account SET disabled_at=clock_timestamp() WHERE id='R34-COVERAGE-TARGET'");
                    await Reject<UnauthorizedAccessException>(()=>repo.ReadTemporaryCoverageAsync(targetIdentity,caseId));
                    await Execute(admin,"UPDATE user_account SET disabled_at=NULL WHERE id='R34-COVERAGE-TARGET'");
                    await Reject<UnauthorizedAccessException>(()=>repo.ReadTemporaryCoverageAsync(targetIdentity,caseId));
                },async () => await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='R34-COVERAGE-EVENTS'"),
                async () => await Execute(admin,"UPDATE assignment SET \"end\"=NULL WHERE id='R34-COVERAGE-EVENTS'"),
                origin=>VerifyM5SupervisionAsync(admin,password,supervisorPassword,supervisorSecret,origin));
            var renderedHandoffCount=renderedReportKey is null ? 0 : 1;
            Check(await Count(admin,"""
                SELECT count(*) FROM coordinator_delegated_work_handoff
                WHERE reviewer_id='OSC-001' AND decision='needs_correction'
                    AND result_json->>'finding'='Synthetic primary browser correction hold.'
                """)==1 &&
                await Count(admin,"SELECT count(*) FROM coordinator_delegated_work_handoff")==1+renderedHandoffCount,
                "Browser handoff did not persist exactly one immutable disposition.");
            Console.WriteLine("M5_R34D2C5C1_PRIMARY_HANDOFF_IMMUTABLE_PASS");
            var renderedReportCount=renderedReportKey is null ? 0 : 1;
            if (renderedReportKey is not null)
            {
                Check(await Scalar(admin,"""
                    SELECT EXISTS(SELECT 1 FROM coordinator_delegated_work_handoff
                        WHERE report_id=@id AND reviewer_id='OSC-001' AND decision='received_for_followup'
                        AND result_json->>'finding'='Synthetic rendered primary receipt; task remains open.')
                    """,("id",renderedReportKey)) is true,"Exact rendered primary receipt not persisted.");
                Console.WriteLine("M5_R34D2C5C2_INTERACTIVE_PRIMARY_HANDOFF_PASS");
                Check(await Scalar(admin,"""
                    SELECT EXISTS(SELECT 1 FROM coordinator_delegated_work
                        WHERE id=@id AND proposal_id=@proposal AND task_id=@task
                        AND actor_id='R34-COVERAGE-TARGET' AND case_id='R34-GOOD'
                        AND result_json->>'activity'='contact_attempt'
                        AND result_json->>'summary'='Synthetic interactive delegated attempt.'
                        AND result_json->>'nextAction'='Retry the contact and report to the primary.'
                        AND result_json->>'retryAt' IS NOT NULL
                        AND result_json->>'participantId' IS NULL
                        AND result_json->>'status'='reported_for_primary_review')
                    """,("id",renderedReportKey),("proposal",activationId),("task",contact)) is true,
                    "Exact interactive delegated report not retained.");
            }
            Check(await Count(admin,"SELECT count(*) FROM coordinator_delegated_work")==2+renderedReportCount &&
                await Count(admin,"SELECT count(*) FROM event")==eventCount &&
                Equals(before,await Scalar(admin,caseSnapshot)),
                "Browser report replay duplicated work or changed ordinary workflow state.");
            if (renderedReportKey is not null)
                Console.WriteLine("M5_R34D2C5B2_INTERACTIVE_DELEGATED_REPORT_RECOVERY_PASS");
            await Denied("42501",()=>Activate(op,activationId));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_temporary_coverage_revocation")==1 &&
                await True(admin,"SELECT eisc_verify_audit_chain()"),"Lifecycle invalidation or audit integrity failed.");
            Console.WriteLine("M5_R34D2C1_OVERLAP_AND_LIFECYCLE_REVOCATION_PASS");

            await Reject<UnauthorizedAccessException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,report));
            await Reject<UnauthorizedAccessException>(()=>repo.ReadDelegatedWorkHandoffAsync(targetIdentity,caseId,report.RequestId));
            await Reject<UnauthorizedAccessException>(()=>repo.ReadDelegatedWorkHandoffAsync(primaryIdentity,"R34-AMBIG",report.RequestId));
            var primaryRead=await repo.ReadDelegatedWorkHandoffAsync(primaryIdentity,caseId,report.RequestId);
            using(var receipt=JsonDocument.Parse(primaryRead))
                Check(receipt.RootElement.GetProperty("status").GetString()=="awaiting_primary_review" &&
                    receipt.RootElement.GetProperty("report").GetProperty("reportId").GetString()==report.RequestId,
                    "Primary could not recover the exact report after revocation.");
            var handoff=new EI.Data.DelegatedHandoffCommand(caseId,report.RequestId,"received_for_followup","Synthetic primary receipt; task remains open.");
            await Reject<UnauthorizedAccessException>(()=>repo.RecordDelegatedWorkHandoffAsync(targetIdentity,handoff));
            var acknowledged=await repo.RecordDelegatedWorkHandoffAsync(primaryIdentity,handoff);
            Check(await repo.RecordDelegatedWorkHandoffAsync(primaryIdentity,handoff)==acknowledged,
                "Handoff replay changed immutable receipt.");
            await Reject<InvalidOperationException>(()=>repo.RecordDelegatedWorkHandoffAsync(primaryIdentity,
                handoff with {Decision="needs_correction"}));
            await Denied("55000",()=>Execute(admin,"DELETE FROM coordinator_delegated_work_handoff"));
            await Denied("42501",()=>Execute(runtime,"SELECT * FROM coordinator_delegated_work_handoff"));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_delegated_work_handoff")==2+renderedHandoffCount &&
                await Count(admin,"SELECT count(*) FROM event")==eventCount &&
                Equals(before,await Scalar(admin,caseSnapshot)),"Handoff changed original task or event state.");
            Console.WriteLine("M5_R34D2C2_REVOKED_RECIPIENT_PRIMARY_HANDOFF_PASS");

            // The latest overlap proposal can be activated only after the
            // previous grant is revoked. Losing an exact source permanently
            // invalidates the resulting grant even if the interval is restored.
            await Activate(op,overlapId);
            await repo.ReadTemporaryCoverageAsync(targetIdentity,caseId);
            // The test owner registers a verified case-linked parent. The
            // delegated report must not infer or create an ordinary event.
            await Execute(admin,"""
                INSERT INTO event(agency_id,id,case_id,kind,author_id,participant_id,channel,
                    confirmed_facts,bt_effective_at,st_known_at,created_by,created_at)
                VALUES ('AGY-A','R34-COVERAGE-PARTICIPANT','R34-GOOD','contact','OSC-001',
                    'R34-CAREGIVER','written_update','[]',clock_timestamp(),clock_timestamp(),'TEST',clock_timestamp())
                """);
            eventCount=await Count(admin,"SELECT count(*) FROM event");
            var liveReport=report with {ProposalId=overlapId,RequestId=Id(),Activity="reported_live_contact",
                OccurredAt=DateTimeOffset.UtcNow,Summary="Synthetic family response reported.",ParticipantId="R34-CAREGIVER",RetryAt=null};
            var liveReceipt=await repo.RecordDelegatedWorkAsync(targetIdentity,liveReport);
            using(var receipt=JsonDocument.Parse(liveReceipt))
                Check(receipt.RootElement.GetProperty("participantId").GetString()=="R34-CAREGIVER" &&
                    receipt.RootElement.GetProperty("status").GetString()=="reported_for_primary_review",
                    "Live family contact implicitly established milestone or lost attribution.");
            Console.WriteLine("M5_R34D2C2_LINKED_FAMILY_REPORT_ONLY_PASS");
            await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp()+interval '1 hour' WHERE id='R34-COVERAGE-EVENTS'");
            await Reject<UnauthorizedAccessException>(()=>repo.ReadTemporaryCoverageAsync(targetIdentity,caseId));
            await Execute(admin,"UPDATE assignment SET \"end\"=NULL WHERE id='R34-COVERAGE-EVENTS'");
            await Reject<UnauthorizedAccessException>(()=>repo.ReadTemporaryCoverageAsync(targetIdentity,caseId));
            await Denied("42501",()=>Activate(op,overlapId));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_temporary_coverage_revocation")==2,
                "Source assignment revocation failed to persist.");
            Console.WriteLine("M5_R34D2C1_SOURCE_REVOCATION_PASS");
            await Reject<UnauthorizedAccessException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,liveReport));
            var correction=await repo.RecordDelegatedWorkHandoffAsync(primaryIdentity,
                new EI.Data.DelegatedHandoffCommand(caseId,liveReport.RequestId,"needs_correction","Primary requires clarification."));
            using(var receipt=JsonDocument.Parse(correction))
                Check(receipt.RootElement.GetProperty("decision").GetString()=="needs_correction" &&
                    receipt.RootElement.GetProperty("status").GetString()=="handoff_only","Missing explicit correction hold.");
            Check(await Count(admin,"SELECT count(*) FROM coordinator_delegated_work")==3+renderedReportCount &&
                await Count(admin,"SELECT count(*) FROM coordinator_delegated_work_handoff")==3+renderedHandoffCount,
                "Revocation removed historical delegated evidence.");
            Console.WriteLine("M5_R34D2C2_SOURCE_REVOKED_CORRECTION_HOLD_PASS");

            var clinicalId=Id();
            await Submit(op,clinicalId,4,sources:allSources,tasks:[contact]);
            await Denied("23514",()=>Activate(op,clinicalId));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_temporary_coverage")==2,
                "Clinical scope proposal gained temporary metadata authority.");
            Console.WriteLine("M5_R34D2C1_CLINICAL_SCOPE_HOLD_PASS");

            var expiryId=Id();
            var expires=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddSeconds(20).ToUnixTimeSeconds());
            await Submit(op,expiryId,5,expires:expires);
            await Activate(op,expiryId);
            await repo.ReadTemporaryCoverageAsync(targetIdentity,caseId);
            var expiryReport=report with {ProposalId=expiryId,RequestId=Id(),OccurredAt=DateTimeOffset.UtcNow,
                Activity="written_update",Summary="Synthetic written follow-up sent.",RetryAt=null};
            await repo.RecordDelegatedWorkAsync(targetIdentity,expiryReport);
            await Execute(admin,"SELECT pg_sleep(21)");
            await Reject<UnauthorizedAccessException>(()=>repo.ReadTemporaryCoverageAsync(targetIdentity,caseId));
            await Denied("23514",()=>Activate(op,expiryId));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_temporary_coverage")==3 &&
                Equals(before,await Scalar(admin,caseSnapshot)),"Expiry removed history or altered primary work.");
            Console.WriteLine("M5_R34D2C1_EXPIRY_WITH_HISTORY_PASS");
            await Reject<UnauthorizedAccessException>(()=>repo.RecordDelegatedWorkAsync(targetIdentity,expiryReport));
            await repo.ReadDelegatedWorkHandoffAsync(primaryIdentity,caseId,expiryReport.RequestId);
            await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='R34-COVERAGE-EVENTS'");
            await Reject<UnauthorizedAccessException>(()=>repo.ReadDelegatedWorkHandoffAsync(primaryIdentity,caseId,expiryReport.RequestId));
            await Execute(admin,"UPDATE assignment SET \"end\"=NULL WHERE id='R34-COVERAGE-EVENTS'");
            Check(await Count(admin,"SELECT count(*) FROM coordinator_delegated_work")==4+renderedReportCount &&
                await Count(admin,"SELECT count(*) FROM coordinator_delegated_work_handoff")==3+renderedHandoffCount &&
                await Count(admin,"SELECT count(*) FROM event")==eventCount &&
                Equals(before,await Scalar(admin,caseSnapshot)) && await True(admin,"SELECT eisc_verify_audit_chain()"),
                "Expired work lost history or changed original workflow state.");
            Console.WriteLine("M5_R34D2C2_EXPIRED_REPORT_HISTORY_AND_AUDIT_PASS");

            // Only a separately documented actual primary followup may be
            // linked. The earlier report and handoff cannot manufacture one.
            await Reject<UnauthorizedAccessException>(()=>repo.ReadDelegatedPrimaryFollowupAsync(targetIdentity,caseId,report.RequestId));
            await Reject<UnauthorizedAccessException>(()=>repo.ReadDelegatedPrimaryFollowupAsync(primaryIdentity,"R34-AMBIG",report.RequestId));
            await Reject<InvalidOperationException>(()=>repo.LinkDelegatedPrimaryFollowupAsync(primaryIdentity,caseId,report.RequestId,report.RequestId));
            await Reject<InvalidOperationException>(()=>repo.LinkDelegatedPrimaryFollowupAsync(primaryIdentity,caseId,liveReport.RequestId,"R34-COVERAGE-PARTICIPANT"));
            await Reject<InvalidOperationException>(()=>repo.LinkDelegatedPrimaryFollowupAsync(primaryIdentity,caseId,expiryReport.RequestId,"R34-COVERAGE-PARTICIPANT"));
            await Denied("42501",()=>Execute(runtime,"SELECT * FROM coordinator_delegated_followup"));
            await Denied("42501",()=>Execute(op,"SELECT * FROM coordinator_delegated_followup"));
            using(var pending=JsonDocument.Parse(await repo.ReadDelegatedPrimaryFollowupAsync(primaryIdentity,caseId,report.RequestId)))
                Check(pending.RootElement.GetProperty("status").GetString()=="awaiting_primary_followup","Missing pending followup.");
            using(var held=JsonDocument.Parse(await repo.ReadDelegatedPrimaryFollowupAsync(primaryIdentity,caseId,liveReport.RequestId)))
                Check(held.RootElement.GetProperty("status").GetString()=="correction_hold","Rejected handoff lost hold.");
            Console.WriteLine("M5_R34D2C3_EXACT_FOLLOWUP_ADMISSION_PASS");
            var actual=new EI.Data.AppendEventRequest(caseId,"service_coordination","R34-CAREGIVER","live_phone",
                null,null,[new EI.Domain.ConfirmedFact("family-response","Synthetic actual primary contact response","parent"),
                    new EI.Domain.ConfirmedFact("delegated_followup:"+report.RequestId,"Primary actually contacted the family following the earlier attempt.","osc"),
                    new EI.Domain.ConfirmedFact("intake_initial_contact","Primary reported actual initial contact.","osc")],
                null,DateTimeOffset.UtcNow,null,new EI.Domain.PaponeContent("Primary followup","Discussed intake","Family response",
                    "Actual primary contact","Arrange meeting",null,"R34-CAREGIVER","R34-CAREGIVER",null));
            var actualEvent=await repo.AppendAsync(primaryIdentity,actual,Id(),"new");
            var actualId=actualEvent.Event.Id;
            await VerifyM5DelegatedFollowupBrowserMutationAsync(admin,password,primaryPassword,primarySecret,browserKey,
                caseId,report.RequestId,actualId,null);
            var link=await repo.LinkDelegatedPrimaryFollowupAsync(primaryIdentity,caseId,report.RequestId,actualId);
            Check(await repo.LinkDelegatedPrimaryFollowupAsync(primaryIdentity,caseId,report.RequestId,actualId)==link,
                "Exact primary followup replay changed receipt.");
            await Reject<InvalidOperationException>(()=>repo.LinkDelegatedPrimaryFollowupAsync(primaryIdentity,caseId,report.RequestId,"R34-COVERAGE-PARTICIPANT"));
            await Reject<InvalidOperationException>(()=>repo.CloseFollowupAsync(primaryIdentity,new EI.Data.TaskCloseCommand(caseId,contact,actualId,Id(),"1")));
            await Denied("55000",()=>Execute(admin,"DELETE FROM coordinator_delegated_followup"));
            await Denied("55000",()=>Execute(admin,"UPDATE coordinator_delegated_followup SET event_id=event_id"));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_delegated_followup")==1 &&
                Equals(before,await Scalar(admin,caseSnapshot)),"Primary followup link changed ordinary task, assignment or billing.");
            Console.WriteLine("M5_R34D2C3_IMMUTABLE_LINK_AND_INDEPENDENT_REVIEW_HOLD_PASS");
            var revised=await repo.AppendAsync(primaryIdentity,actual with {PreviousEventId=actualId,
                BusinessEffectiveAt=actualEvent.Event.BusinessEffectiveAt,
                Papone=actual.Papone! with {Outcome="Clarified actual primary followup"}},Id(),actualId);
            Check(revised.Event.Id!=actualId,"Synthetic followup correction did not produce successor.");
            using(var held=JsonDocument.Parse(await repo.ReadDelegatedPrimaryFollowupAsync(primaryIdentity,caseId,report.RequestId)))
                Check(held.RootElement.GetProperty("status").GetString()=="superseded_evidence_hold","Superseded evidence remained current.");
            await Reject<InvalidOperationException>(()=>repo.LinkDelegatedPrimaryFollowupAsync(primaryIdentity,caseId,report.RequestId,actualId));
            await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='R34-COVERAGE-EVENTS'");
            await Reject<UnauthorizedAccessException>(()=>repo.ReadDelegatedPrimaryFollowupAsync(primaryIdentity,caseId,report.RequestId));
            await Execute(admin,"UPDATE assignment SET \"end\"=NULL WHERE id='R34-COVERAGE-EVENTS'");
            Check(Equals(before,await Scalar(admin,caseSnapshot)) &&
                await Count(admin,"SELECT count(*) FROM coordinator_delegated_followup")==1 &&
                await True(admin,"SELECT eisc_verify_audit_chain()"),"Followup correction or revoked access altered historical workflow.");
            Console.WriteLine("M5_R34D2C3_SUPERSESSION_SCOPE_AND_AUDIT_PASS");
            await VerifyM5DelegatedFollowupReviewAsync(admin,password,repo,primaryIdentity,caseId,contact,report.RequestId,
                actual with {BusinessEffectiveAt=revised.Event.BusinessEffectiveAt},actualId,revised.Event.Id,
                primaryPassword,primarySecret,browserKey);

            await VerifyM5PermanentReassignmentAsync(admin,op,runtime,password,Connection(login,secret));

            await Execute(admin,"UPDATE assignment SET \"end\"=clock_timestamp() WHERE id='R34-COVERAGE-APPROVAL'");
            await Denied("42501",()=>Submit(op,tempId));
            await Denied("42501",()=>Inspect(op,caseId,tempId));
            await Denied("42501",()=>Command("coverage-candidates",caseId));
            await Execute(admin,"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES('AGY-A','R34-COVERAGE-APPROVAL-NEW','R34-GOOD','R34-REVIEWER','supervisor','coordination_assignment',
                    clock_timestamp(),'R34-REVIEWER','TEST',clock_timestamp());
                UPDATE user_account SET disabled_at=clock_timestamp() WHERE id='R34-REVIEWER';
                UPDATE user_account SET disabled_at=NULL WHERE id='R34-REVIEWER';
                """);
            await Denied("42501",()=>Submit(op,tempId));
            await Denied("42501",()=>Inspect(op,caseId,tempId));
            await Denied("42501",()=>Command("coverage-candidates",caseId));
            await Denied("23514",()=>Execute(admin,$"UPDATE coordinator_coverage_principal SET revoked_at=NULL WHERE login_name='{login}'"));
            Check(await Count(admin,"SELECT count(*) FROM coordinator_coverage_proposal WHERE case_id='R34-GOOD'")==6 &&
                await True(admin,"SELECT eisc_verify_audit_chain()"),"Revoked operator changed proposal history or damaged audit chain.");
            Check(await Count(admin,"SELECT count(*) FROM audit_event WHERE action='coverage_candidates_inspected'")==1 &&
                await Count(admin,"SELECT count(*) FROM audit_event WHERE action='coverage_proposal_inspected'")==2,
                "Coverage inspection audit mismatch.");
            Console.WriteLine("M5_R34D2B1_REVOKED_OPERATOR_AND_AUDIT_PASS");
            Console.WriteLine("M5_R34D2B2_REVOKED_INSPECTION_AND_AUDIT_PASS");
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(browserKey);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(browserSecret);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(primarySecret);
            await Execute(admin,$"""
                UPDATE coordinator_coverage_principal SET revoked_at=clock_timestamp()
                WHERE login_name='{login}' AND revoked_at IS NULL;
                ALTER ROLE {login} NOLOGIN;
                """);
        }
    }
}
