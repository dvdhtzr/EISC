using System.Text.Json;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record StageReadCommand(string CaseId);

public sealed record StageReadResult(
    string CaseId,
    string Stage,
    DateTimeOffset KnownAt,
    JsonElement Decision);

public sealed partial class ScopedEventRepository
{
    private static readonly JsonSerializerOptions StageJson =
        new(JsonSerializerDefaults.Web);

    private static async Task<PolicyRule> LoadStagePolicyAsync(
        EiscDbContext db,
        string activity,
        DateOnly policyDate,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var candidates = await db.PolicyRules
            .AsNoTracking()
            .Where(p =>
                p.Activity == activity &&
                p.EffectiveFrom <= policyDate &&
                (p.EffectiveTo == null ||
                 p.EffectiveTo >= policyDate) &&
                p.CreatedAt <= now)
            .ToListAsync(ct);

        var applicable = candidates
            .GroupBy(p => p.Id, StringComparer.Ordinal)
            .Select(g => g.MaxBy(p => p.Version)!)
            .ToArray();

        if (applicable.Length != 1)
            throw new InvalidOperationException(
                "Exactly one applicable policy identity required.");

        var p = applicable[0];

        return new PolicyRule(
            p.Id,
            p.Jurisdiction,
            p.Activity,
            p.SourceDocId,
            p.Section,
            p.EffectiveFrom,
            p.EffectiveTo,
            p.RuleJson,
            p.Version,
            new RecordStamp(
                p.AgencyId,
                p.CreatedAt,
                p.CreatedBy));
    }

    private static async Task<string[]> ReadStageEvidenceAsync(
        EiscDbContext db,
        RepositoryIdentity identity,
        string caseId,
        string kind,
        DateTimeOffset now,
        string? eventId,
        CancellationToken ct)
    {
        // A separately authorized supervisor registers evidence.
        // Neither a coordinator event nor a request body can
        // independently assert clinical signature verification.
        var rows = await db.Database.SqlQuery<string>(
            $"""
            SELECT e.blob_id AS "Value"
            FROM case_stage_evidence e
            JOIN blob b
              ON b.agency_id = e.agency_id
             AND b.id = e.blob_id
            JOIN user_account u
              ON u.agency_id = e.agency_id
             AND u.id = e.reviewer_id
            WHERE e.case_id = {caseId}
              AND e.kind = {kind}
              AND e.created_at <= {now}
              AND b.bucket = 'originals'
              AND b.superseded_at IS NULL
              AND NOT EXISTS (
                  SELECT 1
                  FROM mde_packet_review r
                  JOIN mde_packet_intake successor
                    ON successor.agency_id=r.agency_id
                   AND successor.previous_id=r.intake_id
                  WHERE r.agency_id=e.agency_id
                    AND r.evidence_id=e.id
                    AND successor.created_at<={now}
              )
              AND (
                  {kind} NOT IN (
                      'mde_telehealth_consent',
                      'mde_family_assessment',
                      'screening_consent')
                  OR EXISTS (
                      SELECT 1 FROM assignment a
                      WHERE a.agency_id=e.agency_id
                        AND a.case_id=e.case_id
                        AND a.agency_user_id=u.id
                        AND a.role='supervisor'
                        AND a.scope='consents'
                        AND a.created_at<={now}
                        AND a."start"<={now}
                        AND (a."end" IS NULL OR a."end">{now})
                  )
              )
              AND u.id <> {identity.ActorId}
              AND u.disabled_at IS NULL
              AND u.argon2_hash IS NOT NULL
              AND u.totp_secret IS NOT NULL
              AND 'supervisor' = ANY(u.roles)
              AND (
                  {eventId ?? ""} = ''
                  OR EXISTS (
                      SELECT 1 FROM event v
                      WHERE v.agency_id = e.agency_id
                        AND v.case_id = e.case_id
                        AND v.id = e.event_id
                        AND v.id = {eventId ?? ""}
                        AND v.source_blob_id = e.blob_id
                        AND v.kind = 'written_opt_out'
                  )
              )
              AND EXISTS (
                  SELECT 1 FROM assignment a
                  WHERE a.agency_id = e.agency_id
                    AND a.case_id = e.case_id
                    AND a.agency_user_id = u.id
                    AND a.role = 'supervisor'
                    AND a.scope = 'documents_review'
                    AND a."start" <= {now}
                    AND (
                        a."end" IS NULL
                        OR a."end" > {now})
              )
            """).ToListAsync(ct);

        return rows.Distinct(
            StringComparer.Ordinal).ToArray();
    }

    public async Task<StageReadResult> ReadOperationalStageAsync(
        RepositoryIdentity identity,
        string stage,
        StageReadCommand command,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (stage is not (
            "intake" or
            "evaluation" or
            "staffing" or
            "transition"))
            throw new ArgumentException(
                "Unknown operational stage.");

        await using var db = Open(identity);

        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        await AuthorizeAsync(
            db, identity, command.CaseId, now, ct);

        if (!await HasDocumentScopeAsync(
                db,
                identity,
                command.CaseId,
                stage,
                now,
                ct))
            throw new UnauthorizedAccessException(
                "Explicit workflow-stage assignment required.");

        var row = await db.Cases
            .AsNoTracking()
            .SingleAsync(
                c => c.Id == command.CaseId,
                ct);

        var record = new CaseRecord(
            row.Id,
            row.ChildId,
            row.EiNumber,
            row.ReferralDate,
            row.AssignedCoordinatorId,
            row.Status,
            new RecordStamp(
                row.AgencyId,
                row.CreatedAt,
                row.CreatedBy));

        var agency = await db.Agencies
            .AsNoTracking()
            .SingleAsync(ct);

        var zone = TimeZoneInfo.FindSystemTimeZoneById(
            agency.IanaTz);

        var localDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(now, zone).DateTime);

        object decision;

        switch (stage)
        {
            case "intake":
            {
                var policyKnownAt = await ReferralClockKnownAtAsync(db, record.Id, record.Stamp.CreatedAt, now, ct);
                var clock = await BuildReferralClockAsync(db, record, policyKnownAt, ct);
                var policyDay45 = clock.Single(d => d.Activity == "referral_day_45");
                decision = new
                {
                    referralDate = record.ReferralDate,
                    day45 = policyDay45.Due,
                    day45Policy = policyDay45,
                    deadlines = clock.Where(d => d.Activity != "referral_day_45").ToArray(),
                    intakeActivity = await ReadIntakeActivityAsync(db, record.Id, record.ReferralDate, zone, now, ct)
                };

                break;
            }

            case "evaluation":
            {
                var blobs = await ReadStageEvidenceAsync(
                    db,
                    identity,
                    record.Id,
                    "signed_health_evidence",
                    now,
                    null,
                    ct);

                var evidence = blobs.Select(blob =>
                    new HealthEvidence(
                        identity.AgencyId,
                        record.Id,
                        blob,
                        blob,
                        true,
                        true));

                decision = EvaluationRules.EvaluateHealthEvidence(
                    record,
                    evidence,
                    identity.ActorId);

                break;
            }

            case "staffing":
            {
                var services = await db.Services
                    .AsNoTracking()
                    .Where(s =>
                        s.CaseId == record.Id &&
                        s.CreatedAt <= now &&
                        s.Discipline != "service_coordination")
                    .OrderBy(s => s.Id)
                    .ToListAsync(ct);

                var tasks = await db.Tasks
                    .AsNoTracking()
                    .Where(t =>
                        t.CaseId == record.Id &&
                        t.OwnerId == identity.ActorId &&
                        t.Kind == "confirm_first_visit")
                    .ToListAsync(ct);

                var currentEvents = await db.Events
                    .FromSqlInterpolated(
                        $"SELECT * FROM effective_as_of({record.Id}, {now})")
                    .AsNoTracking()
                    .ToListAsync(ct);

                var items = new List<object>();

                foreach (var service in services)
                {
                    // Specialized confirmations are separate
                    // immutable facts. Never overwrite the
                    // original service or authorization row.
                    var confirmationIds = await db.Database
                        .SqlQuery<string>(
                            $"""
                            SELECT r.event_id AS "Value"
                            FROM task_close_receipt r
                            JOIN task t
                              ON t.agency_id = r.agency_id
                             AND t.id = r.task_id
                            WHERE t.case_id = {record.Id}
                              AND t.service_id = {service.Id}
                              AND t.kind = 'confirm_first_visit'
                              AND r.stage_evidence_id IS NOT NULL
                              AND r.created_at <= {now}
                            """).ToListAsync(ct);

                    if (confirmationIds.Count > 1)
                        throw new InvalidOperationException(
                            "Ambiguous first-visit confirmation.");

                    var confirmationId =
                        confirmationIds.SingleOrDefault();

                    var evidenceId =
                        confirmationId ??
                        service.FirstVisitEvidenceEventId;

                    var evidence = currentEvents
                        .SingleOrDefault(e =>
                            e.Id == evidenceId &&
                            e.Kind == "first_visit");

                    var confirmed =
                        evidence is not null &&
                        (
                            confirmationId is not null ||
                            service.FirstVisitOn is not null
                        );

                    DateOnly? firstVisitOn = null;

                    if (confirmed)
                        firstVisitOn = confirmationId is not null
                            ? DateOnly.FromDateTime(
                                TimeZoneInfo.ConvertTime(
                                    evidence!.BtEffectiveAt,
                                    zone).DateTime)
                            : service.FirstVisitOn;

                    var staffingHistory =
                        await ReadStaffingHistoryAsync(
                            db,
                            record.Id,
                            service.Id,
                            ct);

                    var planning = await ReadStaffingPlanningAsync(
                        db,service,record.Status == "open",
                        localDate,now,ct);

                    var reports=await ReadStaffingReportsAsync(
                        db,service,planning,staffingHistory,now,ct);
                    var delivery=await ReadStaffingDeliveryAsync(
                        db,record.Id,service.Id,now,ct);

                    var originalPlan=await db.Plans.AsNoTracking()
                        .SingleOrDefaultAsync(p =>
                            p.CaseId==record.Id &&
                            p.Id==service.PlanId &&
                            p.Version==service.PlanVersion &&
                            p.CreatedAt<=now,ct);

                    var originalAuthorization=await db.Authorizations
                        .AsNoTracking().SingleOrDefaultAsync(a =>
                            a.ServiceId==service.Id &&
                            a.Id==service.AuthorizationId &&
                            a.Version==service.AuthorizationVersion &&
                            a.CreatedAt<=now,ct);

                    var startTiming=new {
                        originalPlanSignedAt=originalPlan?.SignedAt,
                        originalAuthorizedStartOn=originalAuthorization?.StartDate,
                        originalAuthorizedEndOn=originalAuthorization?.EndDate,
                        policyReviewRequired=true,
                        reason="distinct_start_clock_anchors_require_verification"
                    };

                    items.Add(new
                    {
                        staffingHistory,
                        planning,
                        reports,
                        delivery,
                        outreach=await ReadStaffingOutreachAsync(
                            db,record.Id,service.Id,now,ct),
                        startTiming,
                        timingReports=await ReadStaffingTimingAsync(
                            db,record.Id,service.Id,now,ct),
                        serviceId = service.Id,
                        service.Discipline,
                        service.Frequency,
                        service.DurationMinutes,
                        service.Mode,
                        service.Location,
                        service.PlanId,
                        service.PlanVersion,
                        service.AuthorizationId,
                        service.AuthorizationVersion,
                        firstVisitEvidenceEventId =
                            confirmed ? evidenceId : null,
                        recordedStatus = service.Status,
                        effectiveStatus = confirmed
                            ? "in_progress"
                            : service.Status,
                        firstVisitConfirmed = confirmed,
                        firstVisitOn,
                        needsFirstVisitReview = !confirmed,
                        confirmationRequiresReview =
                            confirmationId is not null &&
                            !confirmed,
                        tasks = tasks
                            .Where(t =>
                                t.ServiceId == service.Id)
                            .OrderBy(t => t.Id)
                            .Select(t => new
                            {
                                t.Id,
                                t.Status,
                                t.DueAt,
                                t.OwnerId,
                                t.DeadlineBasis
                            })
                            .ToArray()
                    });
                }

                decision = new
                {
                    services=items,
                    monitoring=await ReadMonthlyMonitoringAsync(
                        db,record.Id,localDate,now,ct)
                };

                break;
            }

            case "transition":
            {
                var child = await db.People
                    .AsNoTracking()
                    .SingleAsync(
                        p => p.Id == record.ChildId &&
                             p.Kind == "child",
                        ct);

                if (child.BirthDate is not { } birthDate)
                    throw new InvalidOperationException(
                        "Child birth date required.");

                var policy = await LoadStagePolicyAsync(
                    db,
                    "transition",
                    localDate,
                    now,
                    ct);

                var schedule = TransitionRules.Schedule(
                    record,
                    birthDate,
                    localDate,
                    policy);

                // Preserve opt-out safety even when an event
                // has a later correction. Withdrawal requires
                // an independent future authorization workflow.
                var entries = await db.Events
                    .AsNoTracking()
                    .Where(e =>
                        e.CaseId == record.Id &&
                        e.Kind == "written_opt_out" &&
                        e.StKnownAt <= now)
                    .ToListAsync(ct);

                var optOuts = new List<WrittenOptOut>();

                foreach (var entry in entries)
                {
                    var verified = await ReadStageEvidenceAsync(
                        db,
                        identity,
                        record.Id,
                        "written_opt_out",
                        now,
                        entry.Id,
                        ct);

                    optOuts.Add(new WrittenOptOut(
                        identity.AgencyId,
                        record.Id,
                        entry.BtEffectiveAt,
                        entry.SourceBlobId,
                        entry.SourceBlobId is { } blob &&
                        verified.Contains(
                            blob,
                            StringComparer.Ordinal)));
                }

                var tasks = await db.Tasks
                    .AsNoTracking()
                    .Where(t =>
                        t.CaseId == record.Id &&
                        t.OwnerId == identity.ActorId &&
                        t.Status == "open" &&
                        (t.Kind == "cpse_notification" ||
                         t.Kind == "transition_family_planning"))
                    .OrderBy(t => t.Id)
                    .ToListAsync(ct);

                var work = tasks.Select(t =>
                    new TransitionWork(
                        t.Id,
                        t.Kind == "cpse_notification"
                            ? TransitionWorkKind.CpseNotification
                            : TransitionWorkKind.FamilyPlanning));

                var notification =
                    TransitionRules.EvaluateNotification(
                        record,
                        now,
                        optOuts,
                        work);

                decision = new
                {
                    schedule,
                    notification
                };

                break;
            }

            default:
                throw new InvalidOperationException(
                    "Unsupported operational stage.");
        }

        var result = new StageReadResult(
            record.Id,
            stage,
            now,
            JsonSerializer.SerializeToElement(
                decision,
                StageJson));

        AddAudit(
            db,
            identity,
            "evaluate_operational_stage",
            "case",
            record.Id,
            Hash(new { stage, command }),
            now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }
}
