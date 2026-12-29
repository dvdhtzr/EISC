using System.Text;
using System.Text.Json;
using EI.Blobs;
using EI.Data;
using EI.Ingest;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5PacketDocumentsAsync(
        NpgsqlConnection admin,string password,
        Func<string,Task>? browserCheckpoint=null)
    {
        const string testCase="Q43-PACKET-CASE";
        const string evaluator="Q43-PACKET-EVAL";
        const string reviewer="Q43-PACKET-REVIEW";
        const string kind="signed_health_evidence";

        var evaluatorPassword=Guid.NewGuid().ToString("N");
        var reviewerPassword=Guid.NewGuid().ToString("N");

        var directory=Path.Combine(
            Path.GetTempPath(),
            "eisc-packet-test-"+Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(directory,
                UnixFileMode.UserRead |
                UnixFileMode.UserWrite |
                UnixFileMode.UserExecute);

        try
        {
            // Synthetic accounts and case are independent
            // of DEMO-001 and all previous financial fixtures.
            await Execute(admin,"""
                INSERT INTO person(
                    agency_id,id,kind,verified_identity,
                    created_by,created_at)
                VALUES
                    ('AGY-A','Q43-PACKET-CHILD','child',true,
                        'TEST',clock_timestamp()),
                    ('AGY-A','Q43-PACKET-EVAL-P','staff',true,
                        'TEST',clock_timestamp()),
                    ('AGY-A','Q43-PACKET-REVIEW-P','staff',true,
                        'TEST',clock_timestamp());

                INSERT INTO user_account(
                    agency_id,id,person_id,username,roles,
                    argon2_hash,totp_secret,
                    created_by,created_at)
                VALUES
                    ('AGY-A','Q43-PACKET-EVAL',
                        'Q43-PACKET-EVAL-P',
                        'q43-packet-eval',
                        ARRAY['evaluator','supervisor'],
                        'DISPOSABLE-TEST-ONLY',
                        'DISPOSABLE-TEST-ONLY',
                        'TEST',clock_timestamp()),
                    ('AGY-A','Q43-PACKET-REVIEW',
                        'Q43-PACKET-REVIEW-P',
                        'q43-packet-review',
                        ARRAY['supervisor'],
                        'DISPOSABLE-TEST-ONLY',
                        'DISPOSABLE-TEST-ONLY',
                        'TEST',clock_timestamp());

                INSERT INTO "case"(
                    agency_id,id,child_id,referral_date,
                    assigned_coordinator_id,status,
                    created_by,created_at)
                VALUES(
                    'AGY-A','Q43-PACKET-CASE',
                    'Q43-PACKET-CHILD',
                    '2026-09-01','OSC-001','open',
                    'TEST',clock_timestamp());

                INSERT INTO assignment(
                    agency_id,id,case_id,agency_user_id,
                    role,scope,"start",approver_id,
                    created_by,created_at)
                VALUES
                    ('AGY-A','Q43-PACKET-EVAL-ASGN',
                        'Q43-PACKET-CASE','Q43-PACKET-EVAL',
                        'evaluator','evaluation',
                        clock_timestamp(),'OSC-001',
                        'TEST',clock_timestamp()),
                    ('AGY-A','Q43-PACKET-SELF-ASGN',
                        'Q43-PACKET-CASE','Q43-PACKET-EVAL',
                        'supervisor','documents_review',
                        clock_timestamp(),'OSC-001',
                        'TEST',clock_timestamp()),
                    ('AGY-A','Q43-PACKET-REVIEW-ASGN',
                        'Q43-PACKET-CASE','Q43-PACKET-REVIEW',
                        'supervisor','documents_review',
                        clock_timestamp(),'OSC-001',
                        'TEST',clock_timestamp());
                """);

            // Disposable database credentials only.
            // Never use these bindings outside this test.
            await Execute(admin,$"""
                CREATE ROLE eisc_packet_test_eval LOGIN
                    NOSUPERUSER NOCREATEDB NOCREATEROLE
                    NOREPLICATION NOBYPASSRLS
                    PASSWORD '{evaluatorPassword}';

                CREATE ROLE eisc_packet_test_review LOGIN
                    NOSUPERUSER NOCREATEDB NOCREATEROLE
                    NOREPLICATION NOBYPASSRLS
                    PASSWORD '{reviewerPassword}';

                GRANT eisc_packet_operator
                    TO eisc_packet_test_eval,
                       eisc_packet_test_review;

                INSERT INTO mde_packet_principal(
                    login_name,agency_id,actor_id)
                VALUES
                    ('eisc_packet_test_eval',
                        'AGY-A','Q43-PACKET-EVAL'),
                    ('eisc_packet_test_review',
                        'AGY-A','Q43-PACKET-REVIEW');
                """);

            using var store=new LocalBlobStore(
                new Uri("http://127.0.0.1:9000/"),
                RequiredEnvironment("EISC_M2_BLOB_KEY"),
                RequiredEnvironment("EISC_M2_BLOB_SECRET"));

            await store.ProvisionBucketsAsync();

            var intake=new PacketDocumentClient(
                Connection(
                    "eisc_packet_test_eval",evaluatorPassword),
                store);

            var review=new PacketDocumentClient(
                Connection(
                    "eisc_packet_test_review",reviewerPassword),
                store);

            var repository=new ScopedEventRepository(
                Connection("eisc_m2_probe",password),Agency);

            var identity=new RepositoryIdentity(
                Agency,evaluator,"evaluation");

            var jsonOptions=new JsonSerializerOptions(
                JsonSerializerDefaults.Web);

            async Task<JsonElement> Workspace() =>
                JsonSerializer.SerializeToElement(
                    await repository.ReadEvaluationAsync(
                        identity,testCase),jsonOptions);

            async Task RequireState(
                string expected,bool blocked)
            {
                var value=await Workspace();

                var health=value.GetProperty("packetChecklist")
                    .EnumerateArray().Single(item =>
                        item.GetProperty("id").GetString()=="04");

                Check(health.GetProperty("status")
                        .GetString()==expected,
                    "Unexpected current health checklist state.");

                Check(value.GetProperty("decision")
                        .GetProperty("blocked").GetBoolean()==blocked,
                    "Unexpected evaluation hold.");

                Check(value.GetProperty("referralDate")
                        .GetString()=="2026-09-01",
                    "Original referral date changed.");

                Check(!value.GetProperty(
                        "submissionAuthorized").GetBoolean()
                    && value.GetProperty(
                        "packetReviewRequired").GetBoolean(),
                    "Evidence action authorized submission.");
            }

            async Task Deny(
                Func<Task> action,string expectedState="42501")
            {
                try
                {
                    await action();
                }
                catch (PostgresException error)
                    when (error.SqlState==expectedState)
                {
                    return;
                }

                throw new InvalidOperationException(
                    "Expected database rejection: "+expectedState);
            }

            // Build small structurally valid synthetic PDFs.
            // These are not real clinical documents.
            byte[] Document(string text)
            {
                using var output=new MemoryStream();

                void Write(string value) =>
                    output.Write(Encoding.ASCII.GetBytes(value));

                Write("%PDF-1.4\n");

                var offsets=new List<long> { 0 };

                var content=
                    $"BT /F1 12 Tf 40 120 Td ({text}) Tj ET\n";

                string[] objects=[
                    "<< /Type /Catalog /Pages 2 0 R >>",
                    "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                    "<< /Type /Page /Parent 2 0 R "+
                        "/MediaBox [0 0 420 180] "+
                        "/Resources << /Font << /F1 4 0 R >> >> "+
                        "/Contents 5 0 R >>",
                    "<< /Type /Font /Subtype /Type1 "+
                        "/BaseFont /Helvetica >>",
                    $"<< /Length {Encoding.ASCII.GetByteCount(content)} "+
                        $">>\nstream\n{content}endstream"
                ];

                for (var index=0;index<objects.Length;index++)
                {
                    offsets.Add(output.Position);

                    Write($"{index+1} 0 obj\n"+
                        objects[index]+"\nendobj\n");
                }

                var xref=output.Position;

                Write($"xref\n0 {offsets.Count}\n");
                Write("0000000000 65535 f \n");

                foreach (var offset in offsets.Skip(1))
                    Write($"{offset:D10} 00000 n \n");

                Write(
                    $"trailer\n<< /Size {offsets.Count} "+
                    $"/Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");

                return output.ToArray();
            }

            var originalPath=Path.Combine(
                directory,"original.pdf");

            var correctionPath=Path.Combine(
                directory,"correction.pdf");

            var replacementPath=Path.Combine(
                directory,"replacement.pdf");

            await File.WriteAllBytesAsync(
                originalPath,Document("Synthetic original"));

            await File.WriteAllBytesAsync(
                correctionPath,Document("Synthetic correction"));

            await File.WriteAllBytesAsync(
                replacementPath,Document("Synthetic replacement"));

            var originalId=Guid.NewGuid().ToString("N");
            var correctionId=Guid.NewGuid().ToString("N");
            var replacementId=Guid.NewGuid().ToString("N");

            var tasksBefore=await Count(admin,
                "SELECT count(*) FROM task");

            var eventsBefore=await Count(admin,
                "SELECT count(*) FROM event");

            // Ordinary runtime cannot invoke any of the
            // independently privileged packet functions.
            Check(await True(admin,"""
                SELECT NOT has_function_privilege(
                    'eisc_m2_probe',
                    'eisc_mde_packet_admit(text,text)',
                    'EXECUTE')
                AND NOT has_function_privilege(
                    'eisc_m2_probe',
                    'eisc_mde_packet_receive(text,text,text,text,text,bigint,text)',
                    'EXECUTE')
                AND NOT has_function_privilege(
                    'eisc_m2_probe',
                    'eisc_mde_packet_source(text,text,text)',
                    'EXECUTE')
                AND NOT has_function_privilege(
                    'eisc_m2_probe',
                    'eisc_mde_packet_decide(text,text,text,text,text,text)',
                    'EXECUTE')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','case_stage_evidence','INSERT')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','mde_packet_intake','INSERT')
                AND NOT has_table_privilege(
                    'eisc_m2_probe','mde_packet_review','INSERT')
                AND NOT has_table_privilege(
                    'eisc_packet_test_eval',
                    'mde_packet_principal','SELECT')
                AND NOT has_table_privilege(
                    'eisc_packet_test_review',
                    'mde_packet_review','INSERT')
                """),
                "Packet privilege separation failed.");

            var runtime=new PacketDocumentClient(
                Connection("eisc_m2_probe",password),store);

            await Deny(() => runtime.ReceiveAsync(
                testCase,kind,originalId,null,originalPath));

            await Deny(() => intake.ReceiveAsync(
                "DEMO-001",kind,originalId,null,originalPath));

            await Deny(() => review.ReceiveAsync(
                testCase,kind,originalId,null,originalPath));

            await Deny(() => intake.ReceiveAsync(
                testCase,"mde_signed_evaluation_consent",
                originalId,null,originalPath));

            Console.WriteLine(
                "M5_PACKET_ADMISSION_SECURITY_PASS");

            await RequireState("not_verified",true);

            // Original document enters pending review.
            Check(await intake.ReceiveAsync(
                    testCase,kind,originalId,null,originalPath)
                    ==originalId,
                "Original intake not confirmed.");

            await RequireState("not_verified",true);

            if (browserCheckpoint is not null)
                await browserCheckpoint("packet-pending");

            Check(await intake.ReceiveAsync(
                    testCase,kind,originalId,null,originalPath)
                    ==originalId,
                "Identical intake retry failed.");

            Check(await Scalar(admin,"""
                SELECT count(*)=1
                FROM mde_packet_intake
                WHERE agency_id='AGY-A'
                  AND case_id='Q43-PACKET-CASE'
                  AND id=@id
                """,("id",originalId)) is true,
                "Identical intake created duplicate history.");

            await Deny(() => intake.SourceAsync(
                testCase,kind,originalId));

            // Self-review is denied even though the
            // evaluator also has a supervisor assignment.
            await Deny(() => intake.DecideAsync(
                testCase,kind,originalId,originalPath,
                "verified","Synthetic prohibited self-review"));

            var inspectedOriginal=Path.Combine(
                directory,"inspected-original.pdf");

            var original=await review.InspectAsync(
                testCase,kind,originalId,inspectedOriginal);

            var originalBytes=await File.ReadAllBytesAsync(
                originalPath);

            var inspectedBytes=await File.ReadAllBytesAsync(
                inspectedOriginal);

            Check(originalBytes.SequenceEqual(inspectedBytes),
                "Independent original retrieval differs.");

            Check(await review.DecideAsync(
                    testCase,kind,originalId,inspectedOriginal,
                    "rejected","Synthetic signature missing")
                    =="rejected",
                "Original rejection not recorded.");

            await RequireState("not_verified",true);

            Console.WriteLine(
                "M5_PACKET_ORIGINAL_REJECTION_PASS");

            if (browserCheckpoint is not null)
                await browserCheckpoint("packet-rejected");

            // Receive corrected bytes without altering
            // the original intake or its review decision.
            await intake.ReceiveAsync(
                testCase,kind,correctionId,
                originalId,correctionPath);

            await RequireState("not_verified",true);

            var inspectedCorrection=Path.Combine(
                directory,"inspected-correction.pdf");

            var corrected=await review.InspectAsync(
                testCase,kind,correctionId,
                inspectedCorrection);

            Check(corrected.PreviousId==originalId,
                "Correction predecessor lost.");

            Check(corrected.Address!=original.Address,
                "Corrected source identity did not change.");

            // A changed review copy must never establish
            // verification of the registered source.
            await File.WriteAllBytesAsync(
                inspectedCorrection,
                Document("Synthetic modified review copy"));

            await Reject<InvalidDataException>(
                () => review.DecideAsync(
                    testCase,kind,correctionId,
                    inspectedCorrection,"verified",
                    "Synthetic invalid modified copy"));

            Check(await Scalar(admin,"""
                SELECT count(*)=0
                FROM mde_packet_review
                WHERE agency_id='AGY-A'
                  AND intake_id=@id
                """,("id",correctionId)) is true,
                "Modified review copy created a decision.");

            File.Delete(inspectedCorrection);

            await review.InspectAsync(
                testCase,kind,correctionId,
                inspectedCorrection);

            Check(await review.DecideAsync(
                    testCase,kind,correctionId,
                    inspectedCorrection,"verified",
                    "Synthetic corrected document reviewed")
                    =="verified",
                "Corrected verification not recorded.");

            await RequireState("verified",false);

            // Exact review replay must be idempotent.
            await review.DecideAsync(
                testCase,kind,correctionId,
                inspectedCorrection,"verified",
                "Synthetic corrected document reviewed");

            Check(await Scalar(admin,"""
                SELECT count(*)=1
                FROM audit_event
                WHERE agency_id='AGY-A'
                  AND target_id=@id
                  AND action='mde_document_verified'
                """,("id",correctionId)) is true,
                "Review replay duplicated verification audit.");

            await Deny(() => review.DecideAsync(
                testCase,kind,correctionId,
                inspectedCorrection,"rejected",
                "Synthetic conflicting review decision"),
                "23505");

            Console.WriteLine(
                "M5_PACKET_CORRECTED_INTEGRITY_PASS");

            if (browserCheckpoint is not null)
                await browserCheckpoint("packet-corrected");

            // Receiving a further correction invalidates
            // readiness based on the previous verified version.
            await intake.ReceiveAsync(
                testCase,kind,replacementId,
                correctionId,replacementPath);

            await RequireState("not_verified",true);

            await Deny(() => intake.ReceiveAsync(
                testCase,kind,Guid.NewGuid().ToString("N"),
                originalId,replacementPath),"23514");

            var inspectedReplacement=Path.Combine(
                directory,"inspected-replacement.pdf");

            await review.InspectAsync(
                testCase,kind,replacementId,
                inspectedReplacement);

            await review.DecideAsync(
                testCase,kind,replacementId,
                inspectedReplacement,"verified",
                "Synthetic replacement independently reviewed");

            await RequireState("verified",false);

            var final=await Workspace();

            var history=final.GetProperty("packetHistory")
                .EnumerateArray().ToArray();

            Check(history.Length==3,
                "Document version history incomplete.");

            Check(history.Count(item =>
                    item.GetProperty("superseded")
                        .GetBoolean())==2,
                "Superseded version status incorrect.");

            var current=history.Single(item =>
                !item.GetProperty("superseded").GetBoolean());

            Check(current.GetProperty("id").GetString()
                    ==replacementId
                && current.GetProperty("previousId").GetString()
                    ==correctionId
                && current.GetProperty("reviewerId").GetString()
                    ==reviewer
                && current.GetProperty("decision").GetString()
                    =="verified",
                "Current review provenance incorrect.");

            Check(await Scalar(admin,"""
                SELECT count(*)=3
                FROM mde_packet_intake
                WHERE agency_id='AGY-A'
                  AND case_id='Q43-PACKET-CASE'
                """) is true,
                "Immutable document history incomplete.");

            Check(await Scalar(admin,"""
                SELECT count(*)=3
                FROM mde_packet_review r
                JOIN mde_packet_intake p
                  ON p.agency_id=r.agency_id
                 AND p.id=r.intake_id
                WHERE p.agency_id='AGY-A'
                  AND p.case_id='Q43-PACKET-CASE'
                """) is true,
                "Immutable review history incomplete.");

            var retainedOriginal=await store.FetchVerifiedAsync(
                original.Address);

            Check(originalBytes.SequenceEqual(retainedOriginal),
                "Original object was not preserved.");

            Console.WriteLine(
                "M5_PACKET_IMMUTABLE_LINEAGE_PASS");

            if (browserCheckpoint is not null)
            {
                // A real consent document must exist before
                // testing that restricted browsers cannot see it.
                await Execute(admin,"""
                    INSERT INTO assignment(
                        agency_id,id,case_id,agency_user_id,
                        role,scope,"start",approver_id,
                        created_by,created_at)
                    VALUES(
                        'AGY-A','Q43-PACKET-INTAKE-CONSENT',
                        'Q43-PACKET-CASE','Q43-PACKET-EVAL',
                        'evaluator','consents',
                        clock_timestamp(),'OSC-001',
                        'TEST',clock_timestamp())
                    """);

                var consentPath=Path.Combine(
                    directory,"consent.pdf");

                var consentId=Guid.NewGuid().ToString("N");

                await File.WriteAllBytesAsync(
                    consentPath,
                    Document("Synthetic consent scope only"));

                Check(await intake.ReceiveAsync(
                        testCase,"mde_signed_evaluation_consent",
                        consentId,null,consentPath)==consentId,
                    "Synthetic consent intake not confirmed.");

                Check(await Scalar(admin,"""
                    SELECT count(*)=1
                    FROM mde_packet_intake
                    WHERE agency_id='AGY-A'
                      AND case_id='Q43-PACKET-CASE'
                      AND kind='mde_signed_evaluation_consent'
                      AND id=@id
                    """,("id",consentId)) is true,
                    "Consent disclosure fixture missing.");

                await browserCheckpoint(
                    "packet-consent-restricted");

                await browserCheckpoint(
                    "packet-consent-scoped");
            }

            // Conditional applicability and actual document
            // lifecycle use the same restricted offline boundary.
            var initialConditional = (await Workspace())
                .GetProperty("conditionalItems")
                .EnumerateArray().ToArray();

            Check(initialConditional.Length==4 &&
                initialConditional.All(item =>
                    item.GetProperty("status").GetString()
                        is "applicability_unknown" or "restricted"),
                "Unassessed conditional items were treated as resolved.");

            async Task<(string Id,string Copy)> RegisterConditionalSource(
                string classification,string content)
            {
                var id=Guid.NewGuid().ToString("N");
                var file=Path.Combine(directory,id+".pdf");
                var copy=Path.Combine(directory,id+"-review.pdf");

                await File.WriteAllBytesAsync(file,Document(content));

                await intake.ReceiveAsync(
                    testCase,classification,id,null,file);

                await review.InspectAsync(
                    testCase,classification,id,copy);

                await review.DecideAsync(
                    testCase,classification,id,copy,
                    "verified","Synthetic independent source verification");

                return (id,copy);
            }

            const string delayKind="mde_delay_documentation";
            const string telehealthKind="mde_telehealth_consent";
            const string outsideKind="mde_outside_evaluation";
            const string familyKind="mde_family_assessment";

            var checklistSource=await RegisterConditionalSource(
                "mde_submission_checklist",
                "Synthetic reviewed conditional applicability checklist");

            async Task<JsonElement> Conditional(string classification) =>
                (await Workspace()).GetProperty("conditionalItems")
                    .EnumerateArray().Single(item =>
                        item.GetProperty("kind").GetString()==classification);

            Check(await review.ReadApplicabilityVersionAsync(
                    testCase,delayKind)==0,
                "Initial applicability version incorrect.");

            var request=Guid.NewGuid().ToString("N");

            const string requiredReason=
                "Synthetic delay documentation required";

            Check(await review.RecordApplicabilityAsync(
                    testCase,delayKind,request,0,
                    checklistSource.Id,checklistSource.Copy,
                    "required",requiredReason)=="required",
                "Required determination not confirmed.");

            Check(await review.RecordApplicabilityAsync(
                    testCase,delayKind,request,0,
                    checklistSource.Id,checklistSource.Copy,
                    "required",requiredReason)=="required",
                "Exact applicability replay failed.");

            Check(await review.ReadApplicabilityVersionAsync(
                    testCase,delayKind)==1,
                "Applicability replay created another version.");

            await Deny(() => review.RecordApplicabilityAsync(
                testCase,delayKind,request,0,
                checklistSource.Id,checklistSource.Copy,
                "not_applicable","Synthetic conflicting decision"),
                "23505");

            await Deny(() => review.RecordApplicabilityAsync(
                testCase,delayKind,Guid.NewGuid().ToString("N"),0,
                checklistSource.Id,checklistSource.Copy,
                "required",requiredReason),"23514");

            await Deny(() => intake.RecordApplicabilityAsync(
                testCase,delayKind,Guid.NewGuid().ToString("N"),1,
                checklistSource.Id,checklistSource.Copy,
                "required",requiredReason));

            await Deny(() => runtime.RecordApplicabilityAsync(
                testCase,delayKind,Guid.NewGuid().ToString("N"),1,
                checklistSource.Id,checklistSource.Copy,
                "required",requiredReason));

            await Deny(() => review.ReadApplicabilityVersionAsync(
                "DEMO-001",delayKind));

            await Deny(() => review.RecordApplicabilityAsync(
                testCase,telehealthKind,
                Guid.NewGuid().ToString("N"),0,
                checklistSource.Id,checklistSource.Copy,
                "not_applicable","Synthetic telehealth not applicable"));

            Check((await Conditional(delayKind))
                    .GetProperty("status").GetString()=="not_verified",
                "Required item without evidence established readiness.");

            await RegisterConditionalSource(
                delayKind,"Synthetic verified delay documentation");

            Check((await Conditional(delayKind))
                    .GetProperty("status").GetString()=="verified",
                "Required conditional evidence did not clear its blocker.");

            await review.RecordApplicabilityAsync(
                testCase,delayKind,Guid.NewGuid().ToString("N"),1,
                checklistSource.Id,checklistSource.Copy,
                "not_applicable","Synthetic conflicting applicability");

            Check((await Conditional(delayKind))
                    .GetProperty("status").GetString()=="review_required",
                "Contradictory document was ignored.");

            await review.RecordApplicabilityAsync(
                testCase,delayKind,Guid.NewGuid().ToString("N"),2,
                checklistSource.Id,checklistSource.Copy,
                "required",requiredReason);

            await review.RecordApplicabilityAsync(
                testCase,outsideKind,Guid.NewGuid().ToString("N"),0,
                checklistSource.Id,checklistSource.Copy,
                "not_applicable","Synthetic no outside evaluation");

            Check((await Conditional(outsideKind))
                    .GetProperty("status").GetString()=="not_applicable",
                "Explicit non-applicability not retained.");

            // The existing packet browser tests may already
            // have granted the evaluator consent scope.
            await Execute(admin,"""
                INSERT INTO assignment(
                    agency_id,id,case_id,agency_user_id,
                    role,scope,"start",approver_id,
                    created_by,created_at)
                SELECT 'AGY-A','Q43-COND-EVAL-CONSENT',
                    'Q43-PACKET-CASE','Q43-PACKET-EVAL',
                    'evaluator','consents',clock_timestamp(),
                    'OSC-001','TEST',clock_timestamp()
                WHERE NOT EXISTS (
                    SELECT 1 FROM assignment
                    WHERE agency_id='AGY-A'
                      AND case_id='Q43-PACKET-CASE'
                      AND agency_user_id='Q43-PACKET-EVAL'
                      AND role='evaluator' AND scope='consents'
                      AND "start"<=clock_timestamp()
                      AND ("end" IS NULL OR "end">clock_timestamp())
                );

                INSERT INTO assignment(
                    agency_id,id,case_id,agency_user_id,
                    role,scope,"start",approver_id,
                    created_by,created_at)
                VALUES (
                    'AGY-A','Q43-COND-REVIEW-CONSENT',
                    'Q43-PACKET-CASE','Q43-PACKET-REVIEW',
                    'supervisor','consents',clock_timestamp(),
                    'OSC-001','TEST',clock_timestamp());
                """);

            foreach (var conditionalKind in new[]
                { telehealthKind,familyKind })
            {
                await review.RecordApplicabilityAsync(
                    testCase,conditionalKind,
                    Guid.NewGuid().ToString("N"),0,
                    checklistSource.Id,checklistSource.Copy,
                    "not_applicable",
                    "Synthetic independently reviewed applicability");
            }

            var resolvedConditional=await Workspace();

            Check(resolvedConditional.GetProperty(
                    "conditionalRequirementsResolved").GetBoolean(),
                "Four resolved conditional requirements not recognized.");

            Check(!resolvedConditional.GetProperty(
                    "submissionAuthorized").GetBoolean(),
                "Applicability decision authorized packet submission.");

            var familyChoice=resolvedConditional.GetProperty("familyAssessmentChoice");
            Check(familyChoice.GetProperty("status").GetString()=="not_required" &&
                familyChoice.GetProperty("ready").GetBoolean() &&
                familyChoice.GetProperty("choice").ValueKind==JsonValueKind.Null,
                "Family assessment choice was inferred from silence or non-applicability.");
            Console.WriteLine("M5_R35D_FAMILY_CHOICE_EXPLICIT_PASS");

            // Complete remaining base items using genuine
            // independent review and object-store verification.
            foreach (var baseKind in new[]
                { "mde_eihub_summary","mde_report","mde_summary" })
            {
                await RegisterConditionalSource(
                    baseKind,"Synthetic verified "+baseKind);
            }

            var existingConsent=await Scalar(admin,"""
                SELECT id FROM mde_packet_intake
                WHERE agency_id='AGY-A'
                  AND case_id='Q43-PACKET-CASE'
                  AND kind='mde_signed_evaluation_consent'
                """) as string;

            if (existingConsent is null)
            {
                await RegisterConditionalSource(
                    "mde_signed_evaluation_consent",
                    "Synthetic evaluation consent evidence");
            }
            else
            {
                var consentCopy=Path.Combine(
                    directory,"conditional-consent-review.pdf");

                await review.InspectAsync(
                    testCase,"mde_signed_evaluation_consent",
                    existingConsent,consentCopy);

                await review.DecideAsync(
                    testCase,"mde_signed_evaluation_consent",
                    existingConsent,consentCopy,
                    "verified","Synthetic consent independently reviewed");
            }

            var withoutTeam=await Workspace();
            Check(!withoutTeam.GetProperty("team").GetProperty("ready").GetBoolean() &&
                !withoutTeam.GetProperty("packetReadyForReview").GetBoolean(),
                "Missing team review did not hold MDE readiness.");
            await Execute(admin,"""
                INSERT INTO person(agency_id,id,kind,verified_identity,created_by,created_at)
                VALUES ('AGY-A','R35B-EVAL-P','staff',false,'TEST',clock_timestamp()),
                    ('AGY-A','R35B-ADMIN-P','staff',true,'TEST',clock_timestamp());
                INSERT INTO user_account(agency_id,id,person_id,username,roles,argon2_hash,totp_secret,created_by,created_at)
                VALUES ('AGY-A','R35B-EVAL','R35B-EVAL-P','r35b-eval',ARRAY['evaluator'],
                        'DISPOSABLE-TEST-ONLY','DISPOSABLE-TEST-ONLY','TEST',clock_timestamp()),
                    ('AGY-A','R35B-ADMIN','R35B-ADMIN-P','r35b-admin',ARRAY['admin'],
                        'DISPOSABLE-TEST-ONLY','DISPOSABLE-TEST-ONLY','TEST',clock_timestamp());
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES ('AGY-A','R35B-EVAL-ASGN','Q43-PACKET-CASE','R35B-EVAL','evaluator','evaluation',
                        clock_timestamp(),'OSC-001','TEST',clock_timestamp());
                """);
            var teamPlan=await RegisterConditionalSource("evaluation_team_plan",
                "Synthetic team roster and qualification records");
            Check((await Workspace()).GetProperty("team").GetProperty("status").GetString()
                =="structured_review_required","Verified document alone established a team.");
            const string disciplines="""["communication","development"]""";
            const string members="""
                [{"actorId":"Q43-PACKET-EVAL","discipline":"communication","qualificationReference":"SYNTH-Q1"},
                 {"actorId":"R35B-EVAL","discipline":"development","qualificationReference":"SYNTH-Q2"}]
                """;
            const string oneMember="""
                [{"actorId":"Q43-PACKET-EVAL","discipline":"communication","qualificationReference":"SYNTH-Q1"}]
                """;
            const string teamFinding="Synthetic reviewer confirmed roster and credentials";
            await Deny(()=>review.RecordEvaluationTeamAsync(testCase,teamPlan.Id,teamPlan.Copy,
                disciplines,oneMember,teamFinding),"23514");
            await Deny(()=>review.RecordEvaluationTeamAsync(testCase,teamPlan.Id,teamPlan.Copy,
                disciplines,members.Replace("R35B-EVAL","UNASSIGNED"),teamFinding));

            // An evaluator joins a team only after an administrator verified them.
            Task<string> VerifyMember(bool verified)=>repository.VerifyAccountIdentityAsync(
                new(Agency,"R35B-ADMIN","administration"),"R35B-EVAL",verified,"Synthetic check in person");
            await Deny(()=>review.RecordEvaluationTeamAsync(testCase,teamPlan.Id,teamPlan.Copy,
                disciplines,members,teamFinding));
            await VerifyMember(true);
            Check(await review.RecordEvaluationTeamAsync(testCase,teamPlan.Id,teamPlan.Copy,
                disciplines,members,teamFinding)==teamPlan.Id,"Team review failed.");
            await VerifyMember(false);
            Check((await Workspace()).GetProperty("team").GetProperty("status").GetString()
                =="member_review_required","A withdrawn identity still counted for the team.");
            await VerifyMember(true);
            Check(await review.RecordEvaluationTeamAsync(testCase,teamPlan.Id,teamPlan.Copy,
                disciplines,members,teamFinding)==teamPlan.Id,"Exact team replay failed.");
            await Deny(()=>review.RecordEvaluationTeamAsync(testCase,teamPlan.Id,teamPlan.Copy,
                disciplines,members,teamFinding+" changed"),"23505");

            var missingAccess=await Workspace();
            Check(!missingAccess.GetProperty("access").GetProperty("ready").GetBoolean() &&
                !missingAccess.GetProperty("packetReadyForReview").GetBoolean(),
                "Missing accessibility evidence admitted final review.");
            var accessPlan=await RegisterConditionalSource("evaluation_access_plan",
                "Synthetic language and specialist access plan pending interpreter");
            Check((await Workspace()).GetProperty("access").GetProperty("status").GetString()
                =="structured_review_required","Verified access document alone cleared prerequisites.");
            const string pendingAccess="""
                {"preferredLanguage":"Spanish","evaluationLanguage":"English","languageReference":"SYNTH-L1",
                 "specialistStatus":"pending","specialistReference":"","interpreterStatus":"pending",
                 "interpreterReference":"","feasibilityStatus":"hold","feasibilityReference":"SYNTH-F1"}
                """;
            const string accessFinding="Synthetic independent access plan finding";
            await Deny(()=>review.RecordEvaluationAccessAsync(testCase,accessPlan.Id,
                Guid.NewGuid().ToString("N"),accessPlan.Copy,pendingAccess,accessFinding),"23514");
            await Deny(()=>review.RecordEvaluationAccessAsync(testCase,accessPlan.Id,teamPlan.Id,
                accessPlan.Copy,pendingAccess.Replace("\"interpreterStatus\":\"pending\"",
                    "\"interpreterStatus\":\"not_required\"").Replace(
                    "\"interpreterReference\":\"\"","\"interpreterReference\":\"SYNTH-NOT-REQUIRED\""),accessFinding),"23514");
            Check(await review.RecordEvaluationAccessAsync(testCase,accessPlan.Id,teamPlan.Id,
                accessPlan.Copy,pendingAccess,accessFinding)==accessPlan.Id,"Pending access review not recorded.");
            var unresolvedAccess=await Workspace();
            Check(unresolvedAccess.GetProperty("access").GetProperty("status").GetString()=="prerequisites_pending" &&
                !unresolvedAccess.GetProperty("packetReadyForReview").GetBoolean() &&
                unresolvedAccess.GetProperty("team").GetProperty("ready").GetBoolean(),
                "Unresolved interpreter or specialist incorrectly cleared readiness.");
            var successorAccess=Guid.NewGuid().ToString("N");
            var successorPath=Path.Combine(directory,successorAccess+".pdf");
            var successorCopy=Path.Combine(directory,successorAccess+"-review.pdf");
            await File.WriteAllBytesAsync(successorPath,Document("Synthetic confirmed specialist and interpreter arrangements"));
            await intake.ReceiveAsync(testCase,"evaluation_access_plan",successorAccess,accessPlan.Id,successorPath);
            var pendingCorrection=await Workspace();
            Check(!pendingCorrection.GetProperty("access").GetProperty("ready").GetBoolean() &&
                pendingCorrection.GetProperty("team").GetProperty("ready").GetBoolean(),
                "Access correction cleared readiness or invalidated unrelated team evidence.");
            await review.InspectAsync(testCase,"evaluation_access_plan",successorAccess,successorCopy);
            await review.DecideAsync(testCase,"evaluation_access_plan",successorAccess,successorCopy,
                "verified","Synthetic corrected access source verified");
            const string confirmedAccess="""
                {"preferredLanguage":"Spanish","evaluationLanguage":"English","languageReference":"SYNTH-L1",
                 "specialistStatus":"confirmed","specialistReference":"SYNTH-S1","interpreterStatus":"confirmed",
                 "interpreterReference":"SYNTH-I1","feasibilityStatus":"confirmed","feasibilityReference":"SYNTH-F2"}
                """;
            Check(await review.RecordEvaluationAccessAsync(testCase,successorAccess,teamPlan.Id,
                successorCopy,confirmedAccess,accessFinding)==successorAccess,"Access review not recorded.");
            Check(await review.RecordEvaluationAccessAsync(testCase,successorAccess,teamPlan.Id,
                successorCopy,confirmedAccess,accessFinding)==successorAccess,"Exact access replay failed.");
            await Deny(()=>review.RecordEvaluationAccessAsync(testCase,successorAccess,teamPlan.Id,
                successorCopy,confirmedAccess,accessFinding+" changed"),"23505");
            Check((await Workspace()).GetProperty("access").GetProperty("ready").GetBoolean(),
                "Confirmed access prerequisites not projected.");
            Console.WriteLine("M5_R35C_ACCESS_PREREQUISITES_AND_CORRECTION_PASS");

            var completePacket=await Workspace();

            var reportId=await Scalar(admin,"""
                SELECT id FROM mde_packet_intake
                WHERE agency_id='AGY-A' AND case_id='Q43-PACKET-CASE'
                  AND kind='mde_report'
                  AND NOT EXISTS (
                    SELECT 1 FROM mde_packet_intake s
                    WHERE s.agency_id=mde_packet_intake.agency_id
                      AND s.previous_id=mde_packet_intake.id)
                ORDER BY created_at DESC LIMIT 1
                """) as string;
            Check(reportId is not null,"Current MDE report was not available for domain review.");
            var reportCopy=Path.Combine(directory,"mde-report-domain-review.pdf");
            await review.InspectAsync(testCase,"mde_report",reportId!,reportCopy);
            var domainBefore=await Workspace();
            Check(!domainBefore.GetProperty("evaluationDomainReviewReady").GetBoolean() &&
                domainBefore.GetProperty("evaluationDomainEvidence").EnumerateArray().All(x =>
                    x.GetProperty("disposition").GetString()=="not_assessed"),
                "Missing domain dispositions did not hold readiness.");
            foreach (var domain in new[] {"physical","cognitive","communication","social-emotional","adaptive"})
            {
                Check(await review.RecordEvaluationDomainEvidenceAsync(
                    testCase,reportId!,reportCopy,domain,"verified",
                    "Synthetic independently reviewed domain evidence") == reportId,
                    "Domain review was not recorded.");
            }
            Check(await review.RecordEvaluationDomainEvidenceAsync(
                testCase,reportId!,reportCopy,"physical","verified",
                "Synthetic independently reviewed domain evidence") == reportId,
                "Exact domain review replay failed.");
            await Deny(() => review.RecordEvaluationDomainEvidenceAsync(
                testCase,reportId!,reportCopy,"physical","conflicting",
                "Synthetic conflicting replay evidence"),"23505");
            Check((await Workspace()).GetProperty("evaluationDomainReviewReady").GetBoolean(),
                "All five verified domains did not clear readiness.");
            Console.WriteLine("M5_R35E_ALL_DOMAINS_EXPLICITLY_REVIEWED_PASS");

            var domainSuccessorId=Guid.NewGuid().ToString("N");
            var domainSuccessorPath=Path.Combine(directory,"mde-report-domain-successor.pdf");
            var domainSuccessorCopy=Path.Combine(directory,"mde-report-domain-successor-review.pdf");
            await File.WriteAllBytesAsync(domainSuccessorPath,Document("Synthetic successor MDE report"));
            await intake.ReceiveAsync(testCase,"mde_report",domainSuccessorId,reportId,domainSuccessorPath);
            await review.InspectAsync(testCase,"mde_report",domainSuccessorId,domainSuccessorCopy);
            await review.DecideAsync(testCase,"mde_report",domainSuccessorId,domainSuccessorCopy,
                "verified","Synthetic independent successor report verification");
            var successorWorkspace=await Workspace();
            Check(!successorWorkspace.GetProperty("evaluationDomainReviewReady").GetBoolean() &&
                successorWorkspace.GetProperty("evaluationDomainEvidence").EnumerateArray().All(x =>
                    x.GetProperty("disposition").GetString()=="not_assessed"),
                "Successor report retained prior domain authority.");
            await review.RecordEvaluationDomainEvidenceAsync(testCase,domainSuccessorId,domainSuccessorCopy,
                "physical","insufficient","Synthetic insufficient physical evidence");
            Check(! (await Workspace()).GetProperty("evaluationDomainReviewReady").GetBoolean(),
                "Insufficient domain evidence cleared readiness.");
            Console.WriteLine("M5_R35E_SUCCESSOR_INVALIDATION_AND_HOLD_PASS");

            var sourceBefore=await Workspace();
            Check(!sourceBefore.GetProperty("evaluationSourceEvidenceReady").GetBoolean() &&
                sourceBefore.GetProperty("evaluationSourceEvidence").EnumerateArray().All(x =>
                    x.GetProperty("disposition").GetString()=="not_assessed"),
                "Missing source-specific findings did not hold readiness.");
            var sourceDetails = new Dictionary<string,string>
            {
                ["family_report"] = "{}",
                ["direct_observation"] = "{}",
                ["measurement"] = "{\"instrument\":\"SYNTH-INSTRUMENT\",\"unit\":\"cm\"}",
                ["qualified_interpretation"] = "{\"qualificationReference\":\"SYNTH-QUAL-1\"}"
            };
            foreach (var sourceKind in new[]
                { "family_report", "direct_observation", "measurement", "qualified_interpretation" })
            {
                Check(await review.RecordEvaluationSourceEvidenceAsync(
                    testCase,domainSuccessorId,domainSuccessorCopy,sourceKind,"verified",
                    "Synthetic independently reviewed source-specific finding",sourceDetails[sourceKind])
                    ==domainSuccessorId,"Source-specific finding was not recorded.");
            }
            Check(await review.RecordEvaluationSourceEvidenceAsync(
                testCase,domainSuccessorId,domainSuccessorCopy,"measurement","verified",
                "Synthetic independently reviewed source-specific finding",sourceDetails["measurement"])
                ==domainSuccessorId,"Exact source-specific replay failed.");
            await Deny(() => review.RecordEvaluationSourceEvidenceAsync(
                testCase,domainSuccessorId,domainSuccessorCopy,"measurement","conflicting",
                "Synthetic conflicting source-specific replay",sourceDetails["measurement"]),"23505");
            Check((await Workspace()).GetProperty("evaluationSourceEvidenceReady").GetBoolean(),
                "All source-specific findings did not clear their evidence readiness.");

            Check((await Workspace()).GetProperty("evaluationTeamConclusion").ValueKind==JsonValueKind.Null,
                "A team conclusion was inferred before explicit recording.");
            const string conclusionFinding="Synthetic human team reviewed current evidence and recorded a bounded conclusion";
            Check(await review.RecordEvaluationTeamConclusionAsync(
                testCase,domainSuccessorId,teamPlan.Id,domainSuccessorCopy,
                "verified",conclusionFinding)==domainSuccessorId,
                "Team conclusion was not recorded.");
            Check(await review.RecordEvaluationTeamConclusionAsync(
                testCase,domainSuccessorId,teamPlan.Id,domainSuccessorCopy,
                "verified",conclusionFinding)==domainSuccessorId,
                "Exact team conclusion replay failed.");
            await Deny(() => review.RecordEvaluationTeamConclusionAsync(
                testCase,domainSuccessorId,teamPlan.Id,domainSuccessorCopy,
                "conflicting","Synthetic conflicting team conclusion"),"23505");
            Check((await Workspace()).GetProperty("evaluationTeamConclusion").GetProperty("disposition").GetString()=="verified",
                "Verified team conclusion was not projected.");
            Console.WriteLine("M5_R35G_HUMAN_TEAM_CONCLUSION_REPLAY_PASS");

            const string externalReceiptHash="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
            const string transferFinding="Synthetic external transfer receipt manually reconciled by reviewer";
            Check(await review.RecordEvaluationPacketReceiptAsync(
                testCase,domainSuccessorId,teamPlan.Id,domainSuccessorCopy,
                "transfer","SYNTH-TRANSFER-1",externalReceiptHash,transferFinding)==domainSuccessorId,
                "Manual packet transfer receipt was not recorded.");
            Check(await review.RecordEvaluationPacketReceiptAsync(
                testCase,domainSuccessorId,teamPlan.Id,domainSuccessorCopy,
                "transfer","SYNTH-TRANSFER-1",externalReceiptHash,transferFinding)==domainSuccessorId,
                "Exact packet transfer receipt replay failed.");
            await Deny(() => review.RecordEvaluationPacketReceiptAsync(
                testCase,domainSuccessorId,teamPlan.Id,domainSuccessorCopy,
                "transfer","SYNTH-TRANSFER-1","bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
                transferFinding),"23505");
            Check(await review.RecordEvaluationPacketReceiptAsync(
                testCase,domainSuccessorId,teamPlan.Id,domainSuccessorCopy,
                "return","SYNTH-RETURN-1",externalReceiptHash,
                "Synthetic external return receipt manually reconciled by reviewer")==domainSuccessorId,
                "Manual packet return receipt was not recorded.");
            Check((await Workspace()).GetProperty("evaluationPacketReceipt").GetProperty("receiptKind").GetString()=="return" &&
                !(await Workspace()).GetProperty("submissionAuthorized").GetBoolean(),
                "Manual transfer receipt projected automatic submission authority.");
            Console.WriteLine("M5_R35H_MANUAL_PACKET_RECEIPT_BOUNDARY_PASS");
            Check(completePacket.GetProperty(
                    "baseItemsVerified").GetBoolean() &&
                completePacket.GetProperty(
                    "conditionalRequirementsResolved").GetBoolean(),
                "Complete applicable requirements not recognized.");

            // Packet-only tests may not have installed a policy.
            // Missing policy must remain a hold, not be fabricated.
            var hasDeadline=completePacket.GetProperty(
                "packetDeadline").ValueKind!=JsonValueKind.Null;

            Check(completePacket.GetProperty(
                    "packetReadyForReview").GetBoolean()==
                    (hasDeadline && completePacket.GetProperty(
                        "evaluationDomainReviewReady").GetBoolean()) &&
                !completePacket.GetProperty(
                    "submissionAuthorized").GetBoolean(),
                "Final-review readiness boundary incorrect.");

            Check(completePacket.GetProperty("team").GetProperty("ready").GetBoolean() &&
                completePacket.GetProperty("team").GetProperty("review").GetProperty("members").GetArrayLength()==2,
                "Reviewed team or discipline coverage not projected.");
            Console.WriteLine("M5_R35B_TEAM_DISCIPLINE_AND_IMMUTABLE_REVIEW_PASS");
            await Execute(admin,"""
                UPDATE assignment SET "end"=clock_timestamp()
                WHERE agency_id='AGY-A' AND id='R35B-EVAL-ASGN';
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,"start",approver_id,created_by,created_at)
                VALUES ('AGY-A','R35B-EVAL-ASGN-NEW','Q43-PACKET-CASE','R35B-EVAL','evaluator','evaluation',
                    clock_timestamp(),'OSC-001','TEST',clock_timestamp());
                """);
            var invalidTeam=await Workspace();
            Check(invalidTeam.GetProperty("team").GetProperty("status").GetString()=="member_review_required" &&
                !invalidTeam.GetProperty("packetReadyForReview").GetBoolean() &&
                invalidTeam.GetProperty("baseItemsVerified").GetBoolean(),
                "Replacement scope silently restored readiness or damaged unrelated evidence.");
            Console.WriteLine("M5_R35B_MEMBER_ASSIGNMENT_INVALIDATION_PASS");
            Check(invalidTeam.GetProperty("access").GetProperty("status").GetString()=="team_review_required" &&
                !invalidTeam.GetProperty("access").GetProperty("ready").GetBoolean(),
                "Stale team binding silently retained access readiness.");
            Console.WriteLine("M5_R35C_TEAM_BOUND_ACCESS_REVIEW_PASS");

            var newChecklistId=Guid.NewGuid().ToString("N");
            var newChecklist=Path.Combine(
                directory,"conditional-checklist-successor.pdf");

            await File.WriteAllBytesAsync(
                newChecklist,
                Document("Synthetic amended applicability checklist"));

            await intake.ReceiveAsync(
                testCase,"mde_submission_checklist",
                newChecklistId,checklistSource.Id,newChecklist);

            var supersededChecklist=await Workspace();

            Check(!supersededChecklist.GetProperty(
                    "conditionalRequirementsResolved").GetBoolean() &&
                !supersededChecklist.GetProperty(
                    "packetReadyForReview").GetBoolean() &&
                supersededChecklist.GetProperty("conditionalItems")
                    .EnumerateArray().All(item =>
                        item.GetProperty("status").GetString()
                            =="applicability_review_required"),
                "Superseded checklist retained applicability authority.");

            await Deny(() => review.RecordApplicabilityAsync(
                testCase,delayKind,
                Guid.NewGuid().ToString("N"),3,
                checklistSource.Id,checklistSource.Copy,
                "required",requiredReason),"23514");

            Check(await Scalar(admin,"""
                SELECT count(*)=6
                FROM mde_packet_applicability
                WHERE agency_id='AGY-A'
                  AND case_id='Q43-PACKET-CASE'
                """) is true,
                "Applicability history or replay count incorrect.");

            Check(await True(admin,"""
                SELECT NOT has_table_privilege(
                    'eisc_runtime','mde_packet_applicability','INSERT')
                AND NOT has_table_privilege(
                    'eisc_runtime','mde_packet_applicability','UPDATE')
                AND NOT has_table_privilege(
                    'eisc_runtime','mde_packet_applicability','DELETE')
                AND NOT has_table_privilege(
                    'eisc_packet_test_review',
                    'mde_packet_applicability','INSERT')
                AND NOT has_function_privilege(
                    'eisc_runtime',
                    'eisc_mde_packet_applicability(text,text,text,integer,text,text,text,text)',
                    'EXECUTE')
                """),
                "Conditional review privilege separation failed.");

            Console.WriteLine(
                "M5_R31C2_CONDITIONAL_REQUIREMENTS_PASS");

            const string screeningCase="R35-SCREENING";
            const string diagnosisCase="R35-DIAGNOSIS";
            await Execute(admin,"""
                INSERT INTO person(agency_id,id,kind,verified_identity,created_by,created_at)
                VALUES ('AGY-A','R35-SCREENING-CHILD','child',true,'TEST',clock_timestamp()),
                       ('AGY-A','R35-DIAGNOSIS-CHILD','child',true,'TEST',clock_timestamp());
                INSERT INTO "case"(agency_id,id,child_id,referral_date,assigned_coordinator_id,
                    status,created_by,created_at)
                VALUES ('AGY-A','R35-SCREENING','R35-SCREENING-CHILD','2026-09-01',
                        'OSC-001','open','TEST',clock_timestamp()),
                       ('AGY-A','R35-DIAGNOSIS','R35-DIAGNOSIS-CHILD','2026-09-01',
                        'OSC-001','open','TEST',clock_timestamp());
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,
                    "start",approver_id,created_by,created_at)
                SELECT 'AGY-A',c.id||'-'||roles.suffix,c.id,roles.actor,roles.role,roles.scope,
                       clock_timestamp(),'OSC-001','TEST',clock_timestamp()
                FROM "case" c CROSS JOIN (VALUES
                    ('eval','Q43-PACKET-EVAL','evaluator','evaluation'),
                    ('review','Q43-PACKET-REVIEW','supervisor','documents_review'),
                    ('review-consent','Q43-PACKET-REVIEW','supervisor','consents'))
                    AS roles(suffix,actor,role,scope)
                WHERE c.agency_id='AGY-A' AND c.id IN ('R35-SCREENING','R35-DIAGNOSIS');
                """);

            async Task<JsonElement> PathwayWorkspace(string caseRef) =>
                JsonSerializer.SerializeToElement(await repository.ReadEvaluationAsync(
                    identity,caseRef),jsonOptions);

            async Task<string> ReceivePathway(string caseRef,string classification,
                string? prior=null)
            {
                var id=Guid.NewGuid().ToString("N");
                var path=Path.Combine(directory,id+".pdf");
                await File.WriteAllBytesAsync(path,Document("Synthetic "+classification+" "+id));
                await intake.ReceiveAsync(caseRef,classification,id,prior,path);
                return id;
            }

            async Task VerifyPathwaySource(string caseRef,string classification,string id)
            {
                var copy=Path.Combine(directory,id+"-pathway-review.pdf");
                await review.InspectAsync(caseRef,classification,id,copy);
                await review.DecideAsync(caseRef,classification,id,copy,
                    "verified","Synthetic independent pathway verification");
            }

            static JsonElement PathwayItem(JsonElement workspace,string id) =>
                workspace.GetProperty("pathway").GetProperty("screeningItems")
                    .EnumerateArray().Single(item=>item.GetProperty("id").GetString()==id);

            static string? PathwayStatus(JsonElement workspace) =>
                workspace.GetProperty("pathway").GetProperty("status").GetString();

            Check(PathwayStatus(await PathwayWorkspace(screeningCase))=="undetermined",
                "Missing evaluation pathway was inferred.");
            var plan=await ReceivePathway(screeningCase,"screening_plan");
            var pending=await PathwayWorkspace(screeningCase);
            Check(PathwayStatus(pending)=="review_required" &&
                !pending.GetProperty("responsibility").GetProperty("canClaim").GetBoolean() &&
                !pending.GetProperty("packetReadyForReview").GetBoolean(),
                "Pending screening plan permitted MDE follow-up or readiness.");
            await Deny(()=>review.SourceAsync(diagnosisCase,"screening_plan",plan));
            await VerifyPathwaySource(screeningCase,"screening_plan",plan);
            var screening=await PathwayWorkspace(screeningCase);
            Check(PathwayStatus(screening)=="screening" &&
                PathwayItem(screening,"S1").GetProperty("status").GetString()=="verified" &&
                PathwayItem(screening,"S2").GetProperty("status").GetString()=="restricted" &&
                PathwayItem(screening,"S3").GetProperty("status").GetString()=="not_verified",
                "Screening checklist or restricted consent incorrect.");

            await Deny(()=>intake.ReceiveAsync(screeningCase,"screening_consent",
                Guid.NewGuid().ToString("N"),null,newChecklist));
            await Execute(admin,"""
                INSERT INTO assignment(agency_id,id,case_id,agency_user_id,role,scope,
                    "start",approver_id,created_by,created_at)
                VALUES ('AGY-A','R35-SCREENING-EVAL-CONSENT','R35-SCREENING',
                    'Q43-PACKET-EVAL','evaluator','consents',clock_timestamp(),
                    'OSC-001','TEST',clock_timestamp());
                """);
            var consent=await ReceivePathway(screeningCase,"screening_consent");
            await VerifyPathwaySource(screeningCase,"screening_consent",consent);
            var report=await ReceivePathway(screeningCase,"screening_report");
            await VerifyPathwaySource(screeningCase,"screening_report",report);
            var completeScreening=await PathwayWorkspace(screeningCase);
            Check(PathwayStatus(completeScreening)=="screening" &&
                completeScreening.GetProperty("pathway").GetProperty("screeningItems")
                    .EnumerateArray().All(item=>item.GetProperty("status").GetString()=="verified") &&
                completeScreening.GetProperty("packetChecklist").GetArrayLength()==0 &&
                completeScreening.GetProperty("conditionalItems").GetArrayLength()==0 &&
                !completeScreening.GetProperty("packetReadyForReview").GetBoolean() &&
                !completeScreening.GetProperty("submissionAuthorized").GetBoolean(),
                "Screening evidence was treated as MDE readiness or release.");
            var correctedReport=await ReceivePathway(screeningCase,"screening_report",report);
            var correction=await PathwayWorkspace(screeningCase);
            Check(PathwayItem(correction,"S1").GetProperty("status").GetString()=="verified" &&
                PathwayItem(correction,"S2").GetProperty("status").GetString()=="verified" &&
                PathwayItem(correction,"S3").GetProperty("status").GetString()=="not_verified",
                "Unrelated screening evidence was lost on correction.");
            await VerifyPathwaySource(screeningCase,"screening_report",correctedReport);
            await Execute(admin,"""
                UPDATE assignment SET "end"=clock_timestamp()
                WHERE agency_id='AGY-A' AND id='R35-SCREENING-EVAL-CONSENT';
                """);
            var restricted=await PathwayWorkspace(screeningCase);
            Check(PathwayItem(restricted,"S2").GetProperty("status").GetString()=="restricted" &&
                PathwayItem(restricted,"S2").GetProperty("sourceBlobIds").GetArrayLength()==0 &&
                restricted.GetProperty("packetHistory").EnumerateArray().All(item=>
                    item.GetProperty("kind").GetString()!="screening_consent"),
                "Revoked consent scope exposed screening consent.");
            Console.WriteLine("M5_R35A_SCREENING_PATHWAY_AND_SCOPE_PASS");

            var diagnosis=await ReceivePathway(diagnosisCase,"diagnosed_condition_pathway");
            await VerifyPathwaySource(diagnosisCase,"diagnosed_condition_pathway",diagnosis);
            var diagnosed=await PathwayWorkspace(diagnosisCase);
            Check(PathwayStatus(diagnosed)=="diagnosed_condition" &&
                !diagnosed.GetProperty("packetReadyForReview").GetBoolean() &&
                !diagnosed.GetProperty("submissionAuthorized").GetBoolean(),
                "Diagnosed-condition evidence admitted automatic MDE readiness or release.");
            await ReceivePathway(diagnosisCase,"screening_plan");
            var conflict=await PathwayWorkspace(diagnosisCase);
            Check(PathwayStatus(conflict)=="conflicting" &&
                !conflict.GetProperty("pathway").GetProperty("mdeCollectionAllowed").GetBoolean() &&
                !conflict.GetProperty("responsibility").GetProperty("canClaim").GetBoolean(),
                "Conflicting pathway evidence did not hold new MDE actions.");
            Console.WriteLine("M5_R35A_DIAGNOSIS_AND_CONFLICT_HOLD_PASS");

            // Current assignment must be checked again
            // for every retrieval and decision.
            await Execute(admin,"""
                UPDATE assignment
                SET "end"=clock_timestamp()
                WHERE agency_id='AGY-A'
                  AND id='Q43-PACKET-REVIEW-ASGN'
                """);

            await Deny(() => review.SourceAsync(
                testCase,kind,replacementId));

            await Deny(() => review.DecideAsync(
                testCase,kind,replacementId,
                inspectedReplacement,"verified",
                "Synthetic replacement independently reviewed"));

            var sourceSuccessorId=Guid.NewGuid().ToString("N");
            var sourceSuccessorPath=Path.Combine(directory,"mde-report-source-successor.pdf");
            await File.WriteAllBytesAsync(sourceSuccessorPath,Document("Synthetic source evidence successor report"));
            await intake.ReceiveAsync(testCase,"mde_report",sourceSuccessorId,domainSuccessorId,sourceSuccessorPath);
            var sourceSuccessorWorkspace=await Workspace();
            Check(!sourceSuccessorWorkspace.GetProperty("evaluationSourceEvidenceReady").GetBoolean() &&
                sourceSuccessorWorkspace.GetProperty("evaluationSourceEvidence").EnumerateArray().All(x =>
                    x.GetProperty("disposition").GetString()=="not_assessed"),
                "Successor report retained prior source-specific authority.");
            Check(sourceSuccessorWorkspace.GetProperty("evaluationTeamConclusion").ValueKind==JsonValueKind.Null,
                "Successor report retained prior human team conclusion.");
            Check(sourceSuccessorWorkspace.GetProperty("evaluationPacketReceipt").ValueKind==JsonValueKind.Null,
                "Successor report retained prior packet receipt authority.");
            Console.WriteLine("M5_R35F_SOURCE_FINDINGS_REPLAY_AND_INVALIDATION_PASS");

            // Account lifecycle must permanently invalidate
            // the existing offline principal binding.
            await Execute(admin,"""
                UPDATE user_account
                SET disabled_at=clock_timestamp()
                WHERE agency_id='AGY-A'
                  AND id='Q43-PACKET-EVAL'
                """);

            await Execute(admin,"""
                UPDATE user_account SET disabled_at=NULL
                WHERE agency_id='AGY-A'
                  AND id='Q43-PACKET-EVAL'
                """);

            await Deny(() => intake.ReceiveAsync(
                testCase,kind,Guid.NewGuid().ToString("N"),
                replacementId,replacementPath));

            Check(await True(admin,"""
                SELECT revoked_at IS NOT NULL
                FROM mde_packet_principal
                WHERE login_name='eisc_packet_test_eval'
                """),
                "Offline principal was resurrected.");

            Console.WriteLine(
                "M5_PACKET_LIVE_AUTHORIZATION_PASS");

            Check(await Count(admin,
                    "SELECT count(*) FROM task")==tasksBefore
                && await Count(admin,
                    "SELECT count(*) FROM event")==eventsBefore,
                "Packet workflow changed clinical tasks or events.");

            Check(await True(admin,
                "SELECT eisc_verify_audit_chain()"),
                "Packet workflow damaged audit chain.");

            Console.WriteLine(
                "M5_PACKET_AUDIT_AND_NO_IMPLICIT_ACTION_PASS");

            Console.WriteLine(
                "M5_PACKET_DOCUMENT_LIFECYCLE_PASS");
        }
        finally
        {
            Directory.Delete(directory,true);
        }
    }
}
