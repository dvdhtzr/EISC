using EI.Data;
using EI.Domain;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private static async Task VerifyM5PaponeAsync(NpgsqlConnection admin, string password)
    {
        // Dedicated mode runs only against the fresh synthetic seed.
        await Execute(admin,"""
            UPDATE user_account SET disabled_at=NULL,
                argon2_hash='DISPOSABLE-TEST-ONLY', totp_secret='DISPOSABLE-TEST-ONLY'
            WHERE id='OSC-001';
            """);
        await Execute(admin,"""
            INSERT INTO person(agency_id,id,kind,verified_identity,display_name,created_by,created_at)
            VALUES ('AGY-A','R33-OTHER-CHILD','child',true,'Other synthetic child','TEST',clock_timestamp()),
                   ('AGY-A','R33-OTHER-PARENT','parent',true,'Other synthetic parent','TEST',clock_timestamp());
            INSERT INTO "case"(agency_id,id,child_id,referral_date,status,created_by,created_at)
            VALUES ('AGY-A','R33-OTHER','R33-OTHER-CHILD','2026-09-01','open','TEST',clock_timestamp());
            INSERT INTO event(agency_id,id,case_id,kind,author_id,participant_id,channel,
                confirmed_facts,bt_effective_at,st_known_at,created_by,created_at)
            VALUES ('AGY-A','R33-OTHER-EVIDENCE','R33-OTHER','contact','OSC-001',
                'R33-OTHER-PARENT','written_update','[]',clock_timestamp(),clock_timestamp(),'TEST',clock_timestamp());
            """);
        var repository = new ScopedEventRepository(Connection("eisc_m2_probe",password),Agency);
        var identity = new RepositoryIdentity(Agency,"OSC-001","coordination");
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds());
        var end = start.AddMinutes(9);
        var content = new PaponeContent("Check service start", "Asked about visits",
            "No speech visit yet", "Speech remains unresolved", "Call tomorrow",
            "Prior contact remains available", "PRN-001", "PRN-001", "E01");
        var facts = new[] { new ConfirmedFact("F1","No speech visit yet","parent"),
            new ConfirmedFact("commitment","Call tomorrow","osc") };
        var request = new AppendEventRequest(CaseId,"service_coordination","PRN-001",
            "live_phone",start,end,facts,null,start,null,content);
        var followup = new FollowupCommitment("commitment",end.AddDays(1));
        var events = await Count(admin,"SELECT count(*) FROM event");
        var tasks = await Count(admin,"SELECT count(*) FROM task");
        var result = await repository.AppendWithFollowupAsync(identity,request,followup,"PAPONE-1","new");
        var note = result.Event.Papone ?? throw new InvalidOperationException("Missing structured note.");
        Check(note.Content == content && note.ServiceRecipientName == "Maya Example" &&
              note.ParticipantName == "Avery Example" && note.AuthorName == "Synthetic Coordinator" &&
              note.SignatureStatus == "unsigned" && note.SignedAt is null &&
              note.CommitmentDueAt == followup.DueAt,"Incorrect note metadata.");
        var replay = await repository.AppendWithFollowupAsync(identity,request,followup,"PAPONE-1","new");
        Check(replay.Replayed && replay.Event.Id == result.Event.Id &&
              replay.DerivedTaskId == result.DerivedTaskId &&
              await Count(admin,"SELECT count(*) FROM event") == events+1 &&
              await Count(admin,"SELECT count(*) FROM task") == tasks+1,"PAPONE replay duplicated activity.");
        await Reject<InvalidOperationException>(() => repository.AppendWithFollowupAsync(identity,
            request with { Papone=content with { Outcome="Changed content" } },followup,"PAPONE-1","new"));
        Console.WriteLine("M5_R33_ATOMIC_PAPONE_PASS");

        await Reject<UnauthorizedAccessException>(() => repository.AppendAsync(identity,
            request with { ParticipantId="PERSON-OSC",Papone=content with { ParticipantId="PERSON-OSC" } },
            "PAPONE-WRONG-PERSON","new"));
        await Reject<UnauthorizedAccessException>(() => repository.AppendAsync(identity,
            request with { Papone=content with { EvidenceEventId="not-a-case-event" } },"PAPONE-WRONG-SOURCE","new"));
        await Reject<UnauthorizedAccessException>(() => repository.AppendAsync(identity,
            request with { ParticipantId="R33-OTHER-PARENT",Papone=content with { ParticipantId="R33-OTHER-PARENT" } },
            "PAPONE-CROSS-CASE-PERSON","new"));
        await Reject<UnauthorizedAccessException>(() => repository.AppendAsync(identity,
            request with { Papone=content with { EvidenceEventId="R33-OTHER-EVIDENCE" } },
            "PAPONE-CROSS-CASE-SOURCE","new"));
        await Reject<ArgumentException>(() => repository.AppendAsync(identity,
            request with { End=start.AddSeconds(-1) },"PAPONE-BAD-INTERVAL","new"));
        var attempt = request with { Kind="contact_attempt",Channel="phone_attempt",ParticipantId=null,
            Start=null,End=null,Facts=[new ConfirmedFact("commitment","Retry later","osc")],
            Papone=content with { ParticipantId=null,ParticipantResponse=null,Purpose=null,Outcome=null } };
        await Reject<ArgumentException>(() => repository.AppendAsync(identity,attempt,"PAPONE-NO-RETRY","new"));
        var attempted = await repository.AppendWithFollowupAsync(identity,attempt,followup,"PAPONE-ATTEMPT","new");
        Check(attempted.Event.Papone?.Content.ParticipantResponse is null && attempted.Event.Start is null &&
              attempted.Event.End is null,"Missing attempt facts were invented.");
        var written = await repository.AppendAsync(identity,attempt with { Kind="written_update",Channel="written_update" },
            "PAPONE-WRITTEN","new");
        Check(written.Event.Channel=="written_update" && written.Event.Start is null && written.Event.End is null,
            "Written timestamp manufactured a live interval.");
        Console.WriteLine("M5_R33_MISSING_AND_SCOPE_PASS");

        var correction = request with { PreviousEventId=result.Event.Id,
            Papone=content with { Evidence="Clarified evidence description" } };
        var recoveryIdentity = new RepositoryIdentity(
            Agency,"OSC-001","mutation_recovery");

        const string contactPath =
            "/api/workspace/cases/DEMO-001/contacts";

        const string recoveryKey = "PAPONE-CORRECT";

        var predecessorId = result.Event.Id;

        var payload = System.Text.Json.JsonSerializer.Serialize(
            new
            {
                kind=correction.Kind,
                channel=correction.Channel,
                start=correction.Start,
                end=correction.End,
                businessEffectiveAt=correction.BusinessEffectiveAt,
                facts=correction.Facts,
                followup=(object?)null,
                papone=correction.Papone,
                previousEventId=predecessorId
            },
            new System.Text.Json.JsonSerializerOptions(
                System.Text.Json.JsonSerializerDefaults.Web));

        await Reject<ArgumentException>(() =>
            repository.PrepareRecoveryAsync(
                recoveryIdentity,recoveryKey,contactPath,
                "new",payload));

        await Reject<ArgumentException>(() =>
            repository.PrepareRecoveryAsync(
                recoveryIdentity,recoveryKey,contactPath,
                Guid.NewGuid().ToString("N"),payload));

        await Reject<ArgumentException>(() =>
            repository.PrepareRecoveryAsync(
                recoveryIdentity,recoveryKey,contactPath,
                predecessorId,"{}"));

        await Reject<ArgumentException>(() =>
            repository.PrepareRecoveryAsync(
                recoveryIdentity,recoveryKey,contactPath,
                "invalid-version",payload));

        Check(await repository.ReadRecoveryAsync(recoveryIdentity) is null,
            "Invalid contact version created a recovery entry.");

        var prepared = await repository.PrepareRecoveryAsync(
            recoveryIdentity,recoveryKey,contactPath,
            predecessorId,payload);

        Check(prepared.State=="prepared" &&
              prepared.ExpectedVersion==predecessorId &&
              prepared.Payload==payload,
            "Exact correction predecessor was not retained.");

        var preparedReplay = await repository.PrepareRecoveryAsync(
            recoveryIdentity,recoveryKey,contactPath,
            predecessorId,payload);

        Check(preparedReplay.RequestKey==prepared.RequestKey,
            "Recovery preparation replay changed identity.");

        await Reject<InvalidOperationException>(() =>
            repository.PrepareRecoveryAsync(
                recoveryIdentity,recoveryKey,contactPath,
                predecessorId,payload+" "));

        var attemptedRecovery = await repository.BeginRecoveryAsync(
            recoveryIdentity,recoveryKey);

        Check(attemptedRecovery.State=="attempted" &&
              attemptedRecovery.Attempts==1,
            "Correction recovery was not attempted.");

        var corrected = await repository.AppendAsync(
            identity,correction,recoveryKey,predecessorId);

        Check(corrected.Event.PreviousEventId==predecessorId,
            "Recovery execution did not retain the exact predecessor.");

        Check(await repository.FinishRecoveryAsync(
            recoveryIdentity,recoveryKey,attemptedRecovery.Attempts,200),
            "Correction recovery did not settle.");

        var settledRecovery = await repository.ReadRecoveryAsync(
            recoveryIdentity);

        Check(settledRecovery is { State:"confirmed" } &&
              settledRecovery.ExpectedVersion==predecessorId,
            "Settled correction lost its predecessor version.");

        Check(await repository.AcknowledgeRecoveryAsync(
            recoveryIdentity,recoveryKey),
            "Confirmed correction could not be acknowledged.");

        Check(await repository.ReadRecoveryAsync(recoveryIdentity) is null,
            "Acknowledged correction was retained.");

        Console.WriteLine("M5_R33_CORRECTION_RECOVERY_VERSION_PASS");
        var old = await repository.ReadAsOfAsync(identity,CaseId,result.Event.SystemKnownAt);
        var current = await repository.ReadAsOfAsync(identity,CaseId,DateTimeOffset.UtcNow);
        Check(old.Single(e=>e.Id==result.Event.Id).Papone?.Content==content &&
              current.Any(e=>e.Id==corrected.Event.Id && e.PreviousEventId==result.Event.Id &&
                  e.Papone!.CommitmentDueAt==followup.DueAt) &&
              !current.Any(e=>e.Id==result.Event.Id) &&
              await Count(admin,"SELECT count(*) FROM task")==tasks+2,"Correction lost history or duplicated task.");
        await Reject<InvalidOperationException>(() => repository.AppendAsync(identity,correction,"PAPONE-STALE",result.Event.Id));
        await Reject<InvalidOperationException>(() => repository.AppendAsync(identity,
            correction with { PreviousEventId=corrected.Event.Id,End=end.AddMinutes(1) },"PAPONE-DURATION",corrected.Event.Id));
        await Reject<InvalidOperationException>(() => repository.AppendAsync(identity,
            correction with { PreviousEventId=corrected.Event.Id,Papone=null },"PAPONE-ERASE",corrected.Event.Id));
        // An interval changes only with a stated reason, in a new linked version.
        ConfirmedFact Reason(string text,string by="osc") => new("interval_correction",text,by);
        var shorter = correction with { PreviousEventId=corrected.Event.Id,End=end.AddMinutes(-1),
            Facts=[..facts,Reason("Call log shows the call ended one minute earlier")] };
        foreach (var (key,invalid) in new (string,AppendEventRequest)[] {
            ("SPEAKER",shorter with { Facts=[..facts,Reason("Parent said so","parent")] }),
            ("TWICE",shorter with { Facts=[..shorter.Facts,Reason("Second reason")] }),
            ("FACTS",shorter with { Facts=[facts[0],shorter.Facts[2]] }),
            ("UNCHANGED",shorter with { End=end }),
            ("OTHER-DAY",shorter with { Start=start.AddDays(-2),End=end.AddDays(-2) }) })
            await Reject<InvalidOperationException>(() => repository.AppendAsync(
                identity,invalid,"PAPONE-INTERVAL-"+key,corrected.Event.Id));
        await Reject<ArgumentException>(() => repository.AppendAsync(
            identity,shorter with { End=null },"PAPONE-INTERVAL-MISSING",corrected.Event.Id));
        await Reject<ArgumentException>(() => repository.AppendAsync(
            identity,shorter with { PreviousEventId=null },"PAPONE-INTERVAL-UNLINKED","new"));
        var retimed = await repository.AppendAsync(identity,shorter,"PAPONE-INTERVAL",corrected.Event.Id);
        var again = await repository.AppendAsync(identity,shorter with { PreviousEventId=retimed.Event.Id,
            Papone=correction.Papone! with { Outcome="Narrative clarified later" } },"PAPONE-INTERVAL-NOTE",retimed.Event.Id);
        var versions = await repository.ReadAsOfAsync(identity,CaseId,DateTimeOffset.UtcNow);
        Check(retimed.Event.End==end.AddMinutes(-1) && retimed.Event.Start==start &&
              retimed.Event.Papone is { SignatureStatus:"unsigned" } &&
              again.Event.End==end.AddMinutes(-1) && again.Event.ConfirmedFacts.Any(f=>f.Id=="interval_correction") &&
              versions.Count(e=>e.Id==again.Event.Id)==1 &&
              !versions.Any(e=>e.Id==retimed.Event.Id || e.Id==corrected.Event.Id) &&
              await True(admin,$"SELECT end_ts-start_ts=interval '9 minutes' FROM event WHERE id='{corrected.Event.Id}'") &&
              await Count(admin,"SELECT count(*) FROM task")==tasks+2,
            "Interval correction lost the original interval or its reason.");
        Console.WriteLine("M5_R33_INTERVAL_CORRECTION_PASS");
        var snapshot = await repository.ReadCoordinatorCaseAsync(identity,CaseId);
        Check(snapshot.PaponeHistory.Any(e=>e.Id==result.Event.Id && e.Papone?.Content==content),
            "Superseded note absent from authorized history.");
        var correctionReplay = await repository.AppendAsync(identity,correction,"PAPONE-CORRECT",result.Event.Id);
        Check(correctionReplay.Replayed && correctionReplay.Event.Id==corrected.Event.Id,
            "Correction replay changed identity.");
        Console.WriteLine("M5_R33_LINKED_CORRECTION_PASS");
        await Execute(admin,"""
            UPDATE assignment SET "end"=clock_timestamp()
            WHERE agency_id='AGY-A' AND id='ASGN-001';
            """);
        await Reject<UnauthorizedAccessException>(() => repository.ReadCoordinatorCaseAsync(identity,CaseId));
        await Reject<UnauthorizedAccessException>(() => repository.AppendWithFollowupAsync(
            identity,request,followup,"PAPONE-1","new"));
        Check(await True(admin,"SELECT eisc_verify_audit_chain()"),"PAPONE audit invalid.");
        Console.WriteLine("M5_R33_REVOKED_ACCESS_PASS");
        Console.WriteLine("M5_R33_MANUAL_PAPONE_LIVE_PASS");
    }
}
