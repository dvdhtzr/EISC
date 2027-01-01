using System.Net;
using System.Text;
using System.Text.Json;
using EI.Api;
using EI.Blobs;
using EI.Data;
using Npgsql;

namespace EI.Tests.Persistence;

internal static partial class Program
{
    private const string BillingRoot = "/api/workspace/billing";

    // Runs in the prepared demo workspace. OSC-001 bills DEMO-001, where
    // DEMO-REVIEWER approves, and approves DEMO-002, which DEMO-BILLER bills.
    private static async Task VerifyM14BillingAsync(
        NpgsqlConnection admin, string password, SliceSend send)
    {
        const string service = "SVC-DEMO-SC", reviewer = "DEMO-REVIEWER", biller = "DEMO-BILLER";
        var repository = new ScopedRevenueRepository(Connection("eisc_m2_probe", password), Agency);
        RepositoryIdentity Reviewer(string actor = reviewer) => new(Agency, actor, "audit");

        static string Line(string id) => $"{BillingRoot}/lines/{id}";
        static string Day(string caseId, string serviceId, string day) =>
            $"{BillingRoot}/cases/{caseId}/services/{serviceId}/days/{day}";

        async Task<Dictionary<string, JsonElement>> Lines() =>
            (await SliceReadAsync(send, BillingRoot + "/lines")).GetProperty("lines").EnumerateArray()
                .ToDictionary(x => x.GetProperty("lineId").GetString()!);

        async Task Next(string id, string state, string step)
        {
            var item = (await Lines())[id];
            Check(item.GetProperty("state").GetString() == state &&
                item.GetProperty("nextStep").GetString() == step,
                $"{id} should be {state}/{step}: {item}");
        }

        async Task<string> Revision(string id) =>
            (await Lines())[id].GetProperty("revision").GetInt32().ToString();

        async Task<(HttpStatusCode Status, JsonElement Body)> Act(string id, string operation, object body) =>
            await SliceSaveAsync(send, $"{Line(id)}/{operation}", await Revision(id), body);

        async Task Applied(string id, string operation, object body, string state)
        {
            var result = await Act(id, operation, body);
            Check(result.Status == HttpStatusCode.OK &&
                result.Body.GetProperty("outcome").GetString() == "Applied" &&
                result.Body.GetProperty("line").GetProperty("state").GetString() == state,
                $"{operation} on {id} should give {state}: {result.Status} {result.Body}");
        }

        async Task<string> Decide(string caseId, int revision, BillingReviewBody body,
            string actor = reviewer, string? id = null) =>
            JsonSerializer.SerializeToElement(await repository.DecideBillingReviewAsync(Reviewer(actor),
                    new(caseId, id ?? Guid.NewGuid().ToString("N"), revision, body)))
                .GetProperty("evidence")[0].GetProperty("id").GetString()!;

        async Task RefusedDecision(string code, int revision, BillingReviewBody body)
        {
            try { await Decide(CaseId, revision, body); }
            catch (OperationConflictException e) when (e.Code == code) { return; }
            throw new InvalidOperationException($"The decision should be refused with {code}.");
        }

        var evidence = await Count(admin, "SELECT count(*) FROM revenue_evidence");

        // Queue, candidate days and the first calculation.
        await Next("DEMO-LINE-001", "Validated", "release");
        await Next("DEMO-LINE-002", "Submitted", "post_payment");
        await Next("DEMO-LINE-003", "ReconciliationReview", "close");
        var candidates = (await SliceReadAsync(send, BillingRoot + "/lines")).GetProperty("candidates")
            .EnumerateArray().Where(c => string.CompareOrdinal(c.GetProperty("day").GetString(), "2026-12") < 0)
            .ToArray();
        Check(candidates.Length == 1 && candidates[0].GetProperty("day").GetString() == "2026-11-02" &&
            candidates[0].GetProperty("confirmed").GetInt32() == 1 &&
            candidates[0].GetProperty("holds").GetArrayLength() == 0,
            $"Candidate days are wrong: {JsonSerializer.Serialize(candidates)}");

        var write = SliceWrite("0");
        var november2 = Day(CaseId, service, "2026-11-02");
        Check((await send(HttpMethod.Post, SliceRecovery + "/prepare",
            new { path = november2, payload = new { } }, write)).Status == HttpStatusCode.OK,
            "A new billing day was not retained.");
        // The day is calculated, but the answer never reached the browser.
        var stored = await repository.CalculateDayAsync(new(Agency, "OSC-001", "billing"),
            CaseId, service, new DateOnly(2026, 11, 2), write.Key);
        var again = await send(HttpMethod.Post, SliceRecovery + "/execute", null, write);
        Check(again.Status == HttpStatusCode.OK &&
            again.Body.GetProperty("line").GetProperty("lineId").GetString() == stored.Line.LineId &&
            stored.Line is { CountedMinutes: 12, Units: 1 } && await Count(admin,
                "SELECT count(*) FROM revenue_line WHERE service_date='2026-11-02'") == 1,
            $"An interrupted calculation was not recovered: {again.Status} {again.Body}");
        await send(HttpMethod.Post, SliceRecovery + "/acknowledge", null, write);
        foreach (var day in new[] { "2026-11-02", "2026-10-26", "2026-10-12" })
            CheckRefused(await SliceSaveAsync(send, Day(CaseId, service, day), "0", new { }),
                "billing_day_unavailable", $"{day} was calculated again.");
        Check((await SliceSaveAsync(send, Day(SupervisedCase, "SVC-DEMO-002-SC", "2026-11-11"), "0", new { }))
            .Status == HttpStatusCode.Forbidden, "A day of an unassigned case was calculated.");
        Console.WriteLine("M14_CANDIDATE_DAY_PASS");

        // Submission, then delivery by hand with an uncertain first attempt.
        const string first = "DEMO-LINE-001";
        await Applied(first, "release", new { evidenceId = "DEMO-ELIGIBILITY" }, "Released");
        await Next(first, "Released", "submit");
        await Applied(first, "submit", new
        {
            evidenceId = "DEMO-ELIGIBILITY", approvalId = "DEMO-SUBMISSION-APPROVAL"
        }, "Submitted");
        await Next(first, "Submitted", "record_delivery");
        object Transfer(string action, string attempt, string? destination = null, string? reason = null) =>
            new { transferAction = action, attemptId = attempt, destination, reason };
        await Applied(first, "transfer", Transfer("send", "A1", "Synthetic portal"), "Submitted");
        CheckRefused(await Act(first, "transfer", Transfer("send", "A2", "Synthetic portal")),
            "billing_attempt_unresolved", "A second delivery started while the first was open.");
        await Applied(first, "transfer", Transfer("uncertain", "A1", reason: "Portal timed out"), "Submitted");
        await Next(first, "Submitted", "resolve_delivery");
        CheckRefused(await Act(first, "transfer", Transfer("send", "A2", "Synthetic portal")),
            "billing_attempt_unresolved", "An uncertain delivery was repeated.");
        await Applied(first, "transfer", Transfer("rejected", "A1", reason: "Payer has no record"), "Submitted");
        await Next(first, "Submitted", "deliver_again");
        await Applied(first, "transfer", Transfer("send", "A2", "Synthetic portal"), "Submitted");
        await Applied(first, "transfer", Transfer("received", "A2", reason: "RECEIPT-A2"), "Submitted");
        await Next(first, "Submitted", "await_remittance");
        Check(await Count(admin, "SELECT count(*) FROM revenue_unit_consumption WHERE line_id='DEMO-LINE-001'") == 1,
            "A repeated delivery consumed units again.");
        Console.WriteLine("M14_SUBMISSION_DELIVERY_PASS");

        // Overpayment, reversal and reconciliation. The biller's own person cannot approve.
        int Current() => Revision(first).GetAwaiter().GetResult() is var r ? int.Parse(r) : 0;
        BillingReviewBody Payment(string id, decimal amount) => new("payment", service, "Synthetic advice",
            LineId: first, ExternalId: id, Amount: amount);
        var paid = await Decide(CaseId, Current(), Payment("M14-REMIT-1", 40.00m));
        await Next(first, "Submitted", "post_payment");
        await Applied(first, "post_payment", new { evidenceId = paid }, "RemittanceRecorded");
        await RefusedDecision("billing_reference_used", Current(), Payment("M14-REMIT-1", 1m));
        await RefusedDecision("billing_line_changed", Current() - 1, Payment("M14-REMIT-2", 1m));
        await RefusedDecision("billing_time_too_early", Current(), Payment("M14-REMIT-2", 1m) with
            { OccurredAt = DateTimeOffset.Parse("2026-10-28T00:00:00Z") });
        await Applied(first, "reconcile", new { }, "ReconciliationReview");
        await Next(first, "ReconciliationReview", "await_decision");
        Check((await Act(first, "reconcile", new { })).Status == HttpStatusCode.Conflict,
            "An open difference was reconciled.");
        BillingReviewBody Reversal(string id, decimal amount) => new("reversal", service, "Synthetic notice",
            "Synthetic overpayment", LineId: first, ExternalId: id, Amount: amount);
        await RefusedDecision("billing_reversal_too_large", Current(), Reversal("M14-REV-1", 40.01m));
        var reversed = await Decide(CaseId, Current(), Reversal("M14-REV-1", 1.82m));
        await Applied(first, "reverse", new { evidenceId = reversed }, "ReconciliationReview");
        await Next(first, "ReconciliationReview", "reconcile");
        await Applied(first, "reconcile", new { }, "Reconciled");
        var detail = await SliceReadAsync(send, Line(first));
        Check(detail.GetProperty("difference").GetDecimal() == 0m &&
            detail.GetProperty("line").GetProperty("paidAmount").GetDecimal() == 40m &&
            detail.GetProperty("reversedAmount").GetDecimal() == 1.82m &&
            detail.GetProperty("transfers").GetArrayLength() == 2 &&
            detail.GetProperty("history").GetArrayLength() == detail.GetProperty("line").GetProperty("revision").GetInt32() &&
            (detail.GetProperty("auditExport") is { ValueKind: JsonValueKind.Null } ||
                !detail.GetProperty("auditExport").GetProperty("includesLastChange").GetBoolean()),
            $"Reconciled line detail is wrong: {detail}");
        Console.WriteLine("M14_REMITTANCE_REVERSAL_PASS");

        // The prepared lines: a full remittance, and an accepted difference.
        async Task<string> Open(string id, string kind) =>
            (await SliceReadAsync(send, Line(id))).GetProperty("registeredEvidence").EnumerateArray()
                .Single(e => e.GetProperty("kind").GetString() == kind).GetProperty("id").GetString()!;
        await Applied("DEMO-LINE-002", "post_payment",
            new { evidenceId = await Open("DEMO-LINE-002", "payment") }, "RemittanceRecorded");
        await Applied("DEMO-LINE-002", "reconcile", new { }, "Reconciled");
        var decision = await Open("DEMO-LINE-003", "adjustment");
        await Applied("DEMO-LINE-003", "close", new { evidenceId = decision }, "Closed");
        await Next("DEMO-LINE-003", "Closed", "none");

        // A signed correction of a paid claim, reviewed after it was recorded.
        await Execute(admin, """
            INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                source_blob_id,bt_effective_at,st_known_at,prev_event_id,created_by,created_at)
            SELECT agency_id,'M14-CORRECTED',case_id,kind,author_id,channel,start_ts,start_ts+interval '2 minutes',
                confirmed_facts,source_blob_id,bt_effective_at,clock_timestamp(),id,author_id,clock_timestamp()
            FROM event WHERE id='DEMO-CALL-PARENT'
            """);
        BillingReviewBody Correction() => new("correction", service, "Synthetic signed correction",
            EventId: "M14-CORRECTED", LineId: first, SignatureVerified: true, OccurredAt: DateTimeOffset.UtcNow);
        await Reject<ArgumentException>(() => Decide(CaseId, Current(), Correction() with { SignatureVerified = false }));
        var signed = await Decide(CaseId, Current(), Correction());
        await Next(first, "Reconciled", "correct");
        CheckRefused(await Act(first, "correct", new { evidenceId = signed, newLineId = "M14-NEW" }),
            "billing_correction_held", "An unconfirmed correction was recorded.");
        await Decide(CaseId, 0, new("activity", service, "Synthetic call log", EventId: "M14-CORRECTED"));
        await RefusedDecision("billing_activity_confirmed", 0,
            new("activity", service, "Synthetic call log", EventId: "M14-CORRECTED"));
        var before = await Scalar(admin, "SELECT jsonb_agg(to_jsonb(r) ORDER BY revision)::text FROM revenue_revision r WHERE line_id='DEMO-LINE-001'");
        var corrected = await Act(first, "correct", new { evidenceId = signed, newLineId = "M14-NEW" });
        Check(corrected.Status == HttpStatusCode.OK &&
            corrected.Body.GetProperty("line").GetProperty("correctedAmount").GetDecimal() == 19.09m &&
            corrected.Body.GetProperty("line").GetProperty("originalPaidAmount").GetDecimal() == 38.18m &&
            Equals(before, await Scalar(admin, "SELECT jsonb_agg(to_jsonb(r) ORDER BY revision)::text FROM revenue_revision r WHERE line_id='DEMO-LINE-001'")),
            $"The correction is wrong: {corrected.Status} {corrected.Body}");
        await Next(first, "Reconciled", "none");
        await Next("M14-NEW", "CorrectionReview", "await_decision");
        var settled = await Decide(CaseId, 1, new("adjustment", service, "Synthetic payer letter",
            "Synthetic: corrected claim settled with the payer.", LineId: "M14-NEW", Disposition: "settled_with_payer"));
        await Applied("M14-NEW", "close", new { evidenceId = settled }, "Closed");
        Console.WriteLine("M14_CORRECTION_CLOSURE_PASS");

        await VerifyM14ReviewAsync(admin, password, send, repository, biller);

        Check(await True(admin, """
            SELECT eisc_verify_audit_chain()
                AND (SELECT count(*) FROM audit_event WHERE action LIKE 'billing_evidence_%' AND purpose='audit')
                    = (SELECT count(*) FROM revenue_evidence WHERE request_hash IS NOT NULL)
            """) && await Count(admin, "SELECT count(*) FROM revenue_evidence") > evidence,
            "Billing decisions were not audited.");

        // The case export carries the billing history of the case.
        var root = Path.Combine(Path.GetTempPath(), "eisc-m14-" + Guid.NewGuid().ToString("N"));
        try
        {
            var blobs = new WindowsFileBlobStore(root);
            var export = await new AuditExportService(Connection("eisc_m2_probe", password), blobs)
                .WriteAsync(new(Agency, "OSC-001", CaseId, "M14-EXPORT", "internal_review",
                    "Synthetic billing lead"), CancellationToken.None);
            var text = string.Concat(Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Select(File.ReadAllText));
            Check(!export.Released && text.Contains("\"DEMO-LINE-003\"", StringComparison.Ordinal) &&
                text.Contains("close:Applied", StringComparison.Ordinal) &&
                !text.Contains("DEMO-LINE-004", StringComparison.Ordinal),
                "The audit export does not match the billing lines of the case.");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        Check((await SliceReadAsync(send, Line(first))).GetProperty("auditExport")
            .GetProperty("includesLastChange").GetBoolean(), "The line does not show its audit export.");
        Console.WriteLine("M14_AUDIT_LINKAGE_PASS");
    }

    private static async Task VerifyM14ReviewAsync(NpgsqlConnection admin, string password,
        SliceSend send, ScopedRevenueRepository repository, string biller)
    {
        const string review = $"/api/workspace/cases/{SupervisedCase}/billing-review";
        const string service = "SVC-DEMO-002-SC", line = "DEMO-LINE-004";
        var billing = new RepositoryIdentity(Agency, biller, "billing");

        Check((await SliceReadAsync(send, BillingRoot + "/reviews")).GetProperty("cases").EnumerateArray()
            .Select(c => c.GetProperty("caseId").GetString()).SequenceEqual([SupervisedCase]),
            "The billing review list is wrong.");
        Check((await send(HttpMethod.Get, $"{SliceCase}/billing-review")).Status == HttpStatusCode.Forbidden,
            "A biller opened the review of their own case.");

        async Task<JsonElement> Activity(string id) =>
            (await SliceReadAsync(send, review)).GetProperty("activities").EnumerateArray()
                .Single(a => a.GetProperty("eventId").GetString() == id);
        async Task<JsonElement> Reviewed() =>
            (await SliceReadAsync(send, review)).GetProperty("lines").EnumerateArray()
                .Single(l => l.GetProperty("line").GetProperty("lineId").GetString() == line);
        Task<(HttpStatusCode Status, JsonElement Body)> Decide(string version, object body) =>
            SliceSaveAsync(send, review + "/decisions", version, body);

        Check((await Activity("DEMO-CALL-1111-A")).GetProperty("confirmedFor").GetArrayLength() == 0,
            "The demo activity is already confirmed.");
        object Confirm(string id) => new { kind = "activity", serviceId = service, eventId = id, reference = "Synthetic log" };
        Check((await Decide("0", Confirm("DEMO-CALL-1111-A"))).Status == HttpStatusCode.OK &&
            (await Activity("DEMO-CALL-1111-A")).GetProperty("confirmedFor").GetArrayLength() == 1,
            "The activity was not confirmed.");
        CheckRefused(await Decide("0", Confirm("DEMO-CALL-1111-A")), "billing_activity_confirmed",
            "An activity was confirmed twice.");
        Check((await Decide("0", new { kind = "activity", serviceId = service, eventId = "DEMO-CALL-1111-A",
                reference = "Synthetic log", units = 99 })).Status == HttpStatusCode.BadRequest,
            "A decision accepted an unknown value.");

        // Two records of the same call count once.
        await Execute(admin, """
            INSERT INTO event(agency_id,id,case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                source_blob_id,bt_effective_at,st_known_at,created_by,created_at)
            SELECT agency_id,'M14-DUPLICATE',case_id,kind,author_id,channel,start_ts,end_ts,confirmed_facts,
                source_blob_id,bt_effective_at,clock_timestamp(),created_by,clock_timestamp()
            FROM event WHERE id='DEMO-CALL-1111-A'
            """);
        object duplicate = new { kind = "duplicate", serviceId = service, eventId = "M14-DUPLICATE",
            canonicalEventId = "DEMO-CALL-1111-A", reference = "Synthetic log" };
        CheckRefused(await Decide("0", duplicate), "billing_activity_unconfirmed", "An unconfirmed duplicate was resolved.");
        Check((await Decide("0", Confirm("M14-DUPLICATE"))).Status == HttpStatusCode.OK &&
            (await Decide("0", duplicate)).Status == HttpStatusCode.OK, "The duplicate was not resolved.");
        var day = await repository.CalculateDayAsync(billing, SupervisedCase, service,
            new DateOnly(2026, 11, 11), Guid.NewGuid().ToString("N"));
        Check(day.Line is { CountedMinutes: 14, Units: 1, HoldReasons.Length: 0 },
            $"The confirmed day was not calculated: {day.Line}");

        // Eligibility needs every check and the current revision.
        object Eligible(bool timing) => new { kind = "eligibility", serviceId = service, lineId = line,
            reference = "Synthetic claim file", duplicateClear = true, timingClear = timing };
        Check((await Reviewed()).GetProperty("decisions").EnumerateArray().Select(x => x.GetString())
                .SequenceEqual(["release_check", "eligibility"]),
            "The review does not offer the right decisions.");
        Check((await Decide("1", Eligible(false))).Status == HttpStatusCode.BadRequest, "An incomplete check was accepted.");
        CheckRefused(await Decide("2", Eligible(true)), "billing_line_changed", "An outdated decision was accepted.");
        var approved = await Decide("1", Eligible(true));
        Check(approved.Status == HttpStatusCode.OK, $"Eligibility was not recorded: {approved.Status} {approved.Body}");
        var evidenceId = approved.Body.GetProperty("evidence")[0].GetProperty("id").GetString();

        // Release needs four separate checks. A failure needs its reason.
        object Checked(string check, string result, string? note = null) => new { kind = "release_check",
            serviceId = service, lineId = line, reference = "Synthetic credential file", note, check, result };
        Check((await Decide("1", Checked("notes", "failed"))).Status == HttpStatusCode.BadRequest &&
            (await Decide("1", Checked("payroll", "passed"))).Status == HttpStatusCode.BadRequest &&
            (await Decide("1", Checked("notes", "unknown"))).Status == HttpStatusCode.BadRequest,
            "An incomplete check was accepted.");
        foreach (var check in new[] { "credentials", "order", "signatures", "notes" })
            Check((await Decide("1", Checked(check, "passed"))).Status == HttpStatusCode.OK, $"The {check} check was refused.");
        Check((await Reviewed()).GetProperty("checks").GetArrayLength() == 4, "The review does not show the checks.");
        var validated = await repository.ExecuteStableAsync(billing, new(SupervisedCase, service, line,
            "validate", 1, Guid.NewGuid().ToString("N"), EvidenceId: evidenceId));
        Check(validated.Line.State == "Validated" &&
            (await Reviewed()).GetProperty("line").GetProperty("revision").GetInt32() == 2,
            "The biller could not use the review.");

        // The web service has only the checked function.
        Check(await True(admin, """
            SELECT NOT has_table_privilege('eisc_runtime','revenue_evidence','INSERT,UPDATE,DELETE')
                AND has_function_privilege('eisc_runtime',
                    'eisc_billing_review_record(text,text,text,text,text,jsonb,text,text)','EXECUTE')
            """), "Billing evidence privileges are wrong.");
        await using var runtime = new NpgsqlConnection(Connection("eisc_m2_probe", password));
        await runtime.OpenAsync();
        async Task Direct(string state, string actor, string entry, string caseId = SupervisedCase,
            string serviceId = service, string agency = Agency)
        {
            try
            {
                await Scalar(runtime, "SELECT set_config('eisc.agency_id',@agency,false)", ("agency", agency));
                await Scalar(runtime, """
                    SELECT eisc_billing_review_record(@actor,@case,@service,@id,@hash,CAST(@entries AS jsonb),'Direct',NULL)::text
                    """, ("actor", actor), ("case", caseId), ("service", serviceId),
                    ("id", Guid.NewGuid().ToString("N")), ("hash", new string('a', 64)), ("entries", entry));
            }
            catch (PostgresException e) when (e.SqlState == state) { return; }
            throw new InvalidOperationException($"The database accepted a decision it should refuse: {actor} {entry}");
        }
        const string payment = """[{"kind":"payment","eventId":null,"lineId":"DEMO-LINE-004","payload":{"lineId":"DEMO-LINE-004","amount":1}}]""";
        await Direct("42501", biller, payment);
        await Direct("42501", "DEMO-REVIEWER", payment);
        await Direct("42501", "OSC-001", payment, CaseId, "SVC-DEMO-SC");
        await Direct("42501", "OSC-001", payment, agency: "AGY-OTHER");
        await Direct("42501", "OSC-001", payment.Replace("LINE-004", "LINE-001"));
        await Direct("22023", "OSC-001", payment.Replace("\"payment\"", "\"opening_balance\""));
        await Direct("22023", "OSC-001", """[{"kind":"payment","eventId":null,"lineId":"DEMO-LINE-004","payload":{"lineId":"DEMO-LINE-001"}}]""");
        await Direct("23514", "OSC-001", """[{"kind":"interval","eventId":"DEMO-CALL-1111-A","lineId":null,"payload":{"start":"2026-11-11T15:00:00Z","end":"2026-11-11T17:00:00Z"}}]""");
        Console.WriteLine("M14_SUPERVISOR_REVIEW_PASS");
    }
}
