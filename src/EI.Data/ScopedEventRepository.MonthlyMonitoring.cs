using System.Text.Json;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record MonthlyMonitoringCommand(
    string CaseId,
    string IdempotencyKey,
    int ExpectedVersion,
    MonthlyMonitoringBody Body);

public sealed partial class ScopedEventRepository
{
    private static async Task<MonitoringRosterSelection>
        ReadMonitoringRosterAsync(
            EiscDbContext db,string caseId,
            DateOnly businessDate,DateTimeOffset now,
            CancellationToken ct)
    {
        var services=await db.Services.AsNoTracking()
            .Where(service=>
                service.CaseId==caseId &&
                service.CreatedAt<=now &&
                service.Discipline!="service_coordination")
            .OrderBy(service=>service.Id)
            .ToArrayAsync(ct);

        var plans=await db.Plans.AsNoTracking()
            .Where(p=>
                p.CaseId==caseId &&
                p.CreatedAt<=now &&
                p.SignedAt<=now &&
                p.EffectiveFrom<=businessDate &&
                (p.EffectiveTo==null ||
                 p.EffectiveTo>=businessDate))
            .Select(p=>new MonitoringPlanIdentity(
                p.Id,p.Version))
            .ToArrayAsync(ct);

        var selection=MonthlyMonitoringRules.SelectRoster(
            plans,services.Select(service=>
                new MonitoringServiceBinding(
                    service.Id,service.PlanId,service.PlanVersion,
                    service.AuthorizationId,service.AuthorizationVersion)));

        if (selection.Status!="current_plan")
            return selection;

        var caseOpen=await db.Cases.AsNoTracking()
            .AnyAsync(c=>c.Id==caseId && c.Status=="open",ct);

        var bindings=new List<MonitoringServiceBinding>();

        foreach (var binding in selection.Roster)
        {
            var service=services.Single(s=>s.Id==binding.ServiceId);

            var planning=await ReadStaffingPlanningAsync(
                db,service,caseOpen,businessDate,now,ct);

            bindings.Add(binding with {
                AuthorizationId=planning.AuthorizationId,
                AuthorizationVersion=planning.AuthorizationVersion
            });
        }

        return selection with { Roster=bindings.ToArray() };
    }

    private static async Task<MonthlyMonitoringProjection>
        ReadMonthlyMonitoringAsync(
            EiscDbContext db,string caseId,
            DateOnly businessDate,DateTimeOffset now,
            CancellationToken ct)
    {
        var rows=await db.Database.SqlQuery<string>($"""
            SELECT result_json::text AS "Value"
            FROM monthly_monitoring
            WHERE case_id={caseId} AND created_at<={now}
            ORDER BY version DESC
            """).ToArrayAsync(ct);

        var history=rows.Select(row=>
            JsonSerializer.Deserialize<MonthlyMonitoringResult>(row)
                ?? throw new InvalidOperationException(
                    "Invalid monthly monitoring history.")).ToArray();

        var sourceReview=false;

        foreach (var report in history)
        {
            if (!await StaffingSourceCurrentAsync(
                db,caseId,report.SourceEventId,now,ct))
            {
                sourceReview=true;
                break;
            }
        }

        var selection=await ReadMonitoringRosterAsync(
            db,caseId,businessDate,now,ct);

        return MonthlyMonitoringRules.Project(
            history,selection.Roster,businessDate,
            sourceReview,selection.Status);
    }

    public async Task<MonthlyMonitoringResult>
        RecordMonthlyMonitoringAsync(
            RepositoryIdentity identity,
            MonthlyMonitoringCommand command,
            CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var body=command.Body;
        ArgumentNullException.ThrowIfNull(body);

        if (!StaffingText(command.IdempotencyKey,200) ||
            command.ExpectedVersion<0)
            throw new ArgumentException(
                "Valid monitoring request required.");

        await using var db=Open(identity);
        await using var tx=await db.Database.BeginTransactionAsync(ct);

        var now=await InitializeAsync(db,ct);

        await AuthorizeAsync(db,identity,command.CaseId,now,ct);

        if (!await HasDocumentScopeAsync(
            db,identity,command.CaseId,"staffing",now,ct))
            throw new UnauthorizedAccessException(
                "Monthly service monitoring scope required.");

        var receipt=Hash(new {
            operation="monthly_monitoring_v1",
            identity.AgencyId,identity.ActorId,
            command.IdempotencyKey
        });

        var request=Hash(new {identity,command});

        var retainedHash=await db.Database.SqlQuery<string>($"""
            SELECT request_hash AS "Value"
            FROM monthly_monitoring
            WHERE id={receipt}
            """).SingleOrDefaultAsync(ct);

        if (retainedHash is not null)
        {
            if (retainedHash!=request)
                throw new InvalidOperationException(
                    "Conflicting monthly monitoring request.");

            var retained=await db.Database.SqlQuery<string>($"""
                SELECT result_json::text AS "Value"
                FROM monthly_monitoring
                WHERE id={receipt}
                """).SingleAsync(ct);

            AddAudit(db,identity,"monthly_monitoring_replay",
                "case",command.CaseId,request,now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return JsonSerializer
                .Deserialize<MonthlyMonitoringResult>(retained)
                ?? throw new InvalidOperationException(
                    "Invalid retained monitoring result.");
        }

        if (!await db.Cases.AnyAsync(c=>
            c.Id==command.CaseId && c.Status=="open",ct))
            throw new InvalidOperationException("Open case required.");

        var zone=TimeZoneInfo.FindSystemTimeZoneById(
            await db.Agencies.AsNoTracking()
                .Select(a=>a.IanaTz).SingleAsync(ct));

        var occurrence=DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(body.ReportedAt,zone).DateTime);

        var today=DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(now,zone).DateTime);

        var selection=await ReadMonitoringRosterAsync(
            db,command.CaseId,today,now,ct);

        var roster=selection.Roster;

        MonthlyMonitoringRules.Validate(
            body,roster,occurrence,now);

        var prior=await ReadMonthlyMonitoringAsync(
            db,command.CaseId,today,now,ct);

        if (prior.Version!=command.ExpectedVersion ||
            prior.SourceReviewRequired)
            throw new InvalidOperationException(
                "Monitoring version or source requires review.");

        if (prior.History.FirstOrDefault() is { } previous &&
            body.ReportedAt<previous.Report.ReportedAt)
            throw new InvalidOperationException(
                "Monitoring successor predates earlier report.");

        if (body.ContactOutcome=="conversation")
            await RequireFamilySpeakerAsync(
                db,command.CaseId,body.ParticipantId!,now,ct);

        var version=checked(prior.Version+1);

        var concerns=MonthlyMonitoringRules.AdvanceConcerns(
            prior.OpenConcerns,body,version);

        // Structured monitoring documentation is not itself
        // a billable live contact or a verified direct visit.
        var source=await AddStaffingSourceAsync(
            db,identity,command.CaseId,receipt[..32],
            "monthly_monitoring_"+body.ContactOutcome,
            body.ParticipantId,
            [
                new("monitoring-contact-outcome",
                    body.ContactOutcome,"osc"),
                new("monitoring-contact-facts",
                    body.ContactFacts,"osc"),
                new("next-monitoring-contact",
                    body.NextContactOn.ToString("yyyy-MM-dd")+
                        " - "+body.NextContactBasis,"osc")
            ],
            body.ReportedAt,now,ct);

        var result=new MonthlyMonitoringResult(
            version,MonthlyMonitoringRules.Month(occurrence),
            identity.ActorId,source.Id,source.StKnownAt,
            roster,body,concerns);

        var json=JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO monthly_monitoring(
                agency_id,id,case_id,version,report_month,
                contact_outcome,evidence_event_id,
                request_hash,result_json,created_at)
            VALUES (
                {identity.AgencyId},{receipt},{command.CaseId},
                {version},{result.ReportMonth},
                {body.ContactOutcome},{source.Id},
                {request},CAST({json} AS jsonb),{source.StKnownAt})
            """,ct);

        AddAudit(db,identity,"record_monthly_monitoring",
            "case",command.CaseId,request,source.StKnownAt);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // No automatic task closure, authorization change,
        // first-visit verification or financial activity.
        return result;
    }
}
