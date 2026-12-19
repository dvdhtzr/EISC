using System.Text.Json;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record StaffingOutreachCommand(
    string CaseId,string ServiceId,string IdempotencyKey,
    int ExpectedVersion,StaffingOutreachBody Body);

public sealed record StaffingOutreachResult(
    int Version,
    string PlanId,int PlanVersion,
    string? AuthorizationId,int? AuthorizationVersion,
    int SearchRevision,
    string OwnerId,
    string SourceEventId,
    DateTimeOffset KnownAt,
    StaffingOutreachBody Report,
    bool CapacityLeadOnly);

public sealed record StaffingOutreachProjection(
    int Version,
    bool SourceReviewRequired,
    string GenericInquiry,
    bool IdentifyingDisclosureAllowed,
    StaffingOutreachResult[] History);

public sealed partial class ScopedEventRepository
{
    private static async Task<StaffingOutreachProjection>
        ReadStaffingOutreachAsync(
            EiscDbContext db,string caseId,string serviceId,
            DateTimeOffset now,CancellationToken ct)
    {
        var rows=await db.Database.SqlQuery<string>($"""
            SELECT result_json::text AS "Value"
            FROM staffing_outreach
            WHERE case_id={caseId} AND service_id={serviceId}
              AND created_at<={now}
            ORDER BY version DESC
            """).ToArrayAsync(ct);

        var history=rows.Select(row =>
            JsonSerializer.Deserialize<StaffingOutreachResult>(row)
                ?? throw new InvalidOperationException(
                    "Invalid outreach history.")).ToArray();

        var review=false;

        foreach (var item in history)
        {
            if (!await StaffingSourceCurrentAsync(
                db,caseId,item.SourceEventId,now,ct))
            {
                review=true;
                break;
            }
        }

        return new(
            history.FirstOrDefault()?.Version ?? 0,
            review,
            StaffingOutreachRules.GenericInquiry,
            false,
            history);
    }

    public async Task<StaffingOutreachResult>
        RecordStaffingOutreachAsync(
            RepositoryIdentity identity,
            StaffingOutreachCommand command,
            CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Body);

        var body=command.Body;

        if (!StaffingText(command.IdempotencyKey,200) ||
            command.ExpectedVersion<0)
            throw new ArgumentException(
                "Valid outreach request required.");

        await using var db=Open(identity);
        await using var tx=await db.Database.BeginTransactionAsync(ct);

        var now=await InitializeAsync(db,ct);

        await AuthorizeAsync(db,identity,command.CaseId,now,ct);

        if (!await HasDocumentScopeAsync(
                db,identity,command.CaseId,"staffing",now,ct))
            throw new UnauthorizedAccessException(
                "Staffing outreach scope required.");

        var service=await db.Services.AsNoTracking()
            .SingleOrDefaultAsync(s =>
                s.Id==command.ServiceId &&
                s.CaseId==command.CaseId &&
                s.Discipline!="service_coordination" &&
                s.CreatedAt<=now,ct)
            ?? throw new UnauthorizedAccessException(
                "Outreach service access denied.");

        var receipt=Hash(new {
            operation="staffing_outreach_v1",
            identity.AgencyId,identity.ActorId,
            command.IdempotencyKey
        });

        var request=Hash(new {identity,command});

        var previousHash=await db.Database.SqlQuery<string>($"""
            SELECT request_hash AS "Value"
            FROM staffing_outreach
            WHERE id={receipt}
            """).SingleOrDefaultAsync(ct);

        if (previousHash is not null)
        {
            if (previousHash!=request)
                throw new InvalidOperationException(
                    "Conflicting outreach request.");

            var retained=await db.Database.SqlQuery<string>($"""
                SELECT result_json::text AS "Value"
                FROM staffing_outreach
                WHERE id={receipt}
                """).SingleAsync(ct);

            AddAudit(db,identity,"staffing_outreach_replay",
                "service",service.Id,request,now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return JsonSerializer.Deserialize<StaffingOutreachResult>(
                retained) ?? throw new InvalidOperationException(
                    "Invalid outreach receipt.");
        }

        StaffingOutreachRules.Validate(body,now);

        if (!await db.People.AsNoTracking().AnyAsync(p =>
            p.Id==body.RecipientId &&
            p.Kind=="staff" &&
            p.VerifiedIdentity &&
            p.CreatedAt<=now,ct))
            throw new UnauthorizedAccessException(
                "Verified staff recipient required.");

        var caseOpen=await db.Cases.AsNoTracking().AnyAsync(c =>
            c.Id==command.CaseId && c.Status=="open",ct);

        var zone=TimeZoneInfo.FindSystemTimeZoneById(
            await db.Agencies.AsNoTracking()
                .Select(a=>a.IanaTz).SingleAsync(ct));

        var date=DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(now,zone).DateTime);

        var planning=await ReadStaffingPlanningAsync(
            db,service,caseOpen,date,now,ct);

        var staffing=await ReadStaffingHistoryAsync(
            db,command.CaseId,service.Id,ct);

        var delivery=await ReadStaffingDeliveryAsync(
            db,command.CaseId,service.Id,now,ct);

        var history=await ReadStaffingOutreachAsync(
            db,command.CaseId,service.Id,now,ct);

        var firstVisit=await ReadVerifiedFirstVisitIdAsync(
            db,service,now,ct);

        if (!StaffingOutreachRules.CanRecord(
                caseOpen,planning.CanPrepareStaffing,
                staffing.Latest is not null,
                firstVisit is not null,
                delivery.Replacement.SearchOpen,
                staffing.RequiresReview ||
                    delivery.RequiresReview ||
                    history.SourceReviewRequired))
            throw new InvalidOperationException(
                "Current authorized staffing search required.");

        if (history.Version!=command.ExpectedVersion)
            throw new InvalidOperationException(
                "Outreach version changed.");

        if (history.History.FirstOrDefault() is { } previous &&
            body.ReportedAt<previous.Report.ReportedAt)
            throw new InvalidOperationException(
                "Outreach successor predates earlier report.");

        var source=await AddStaffingSourceAsync(
            db,identity,command.CaseId,receipt[..32],
            "staffing_outreach_reported",body.RecipientId,
            [
                new("service:"+service.Id,
                    "Internal outreach report","osc"),
                new("outreach-purpose",
                    "Generic capacity only","osc"),
                new("outreach-outcome",body.Outcome,"osc"),
                new("outreach-internal-facts",body.InternalNote,"osc")
            ],
            body.ReportedAt,now,ct);

        var result=new StaffingOutreachResult(
            checked(history.Version+1),
            service.PlanId,service.PlanVersion,
            service.AuthorizationId,service.AuthorizationVersion,
            staffing.Latest!.Revision,
            identity.ActorId,source.Id,source.StKnownAt,
            body,
            StaffingOutreachRules.IsCapacityLead(body.Outcome));

        var json=JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO staffing_outreach(
                agency_id,id,case_id,service_id,version,
                recipient_id,evidence_event_id,
                request_hash,result_json,created_at)
            VALUES (
                {identity.AgencyId},{receipt},{command.CaseId},
                {service.Id},{result.Version},{body.RecipientId},
                {source.Id},{request},CAST({json} AS jsonb),
                {source.StKnownAt})
            """,ct);

        AddAudit(db,identity,"record_staffing_outreach",
            "service",service.Id,request,source.StKnownAt);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // Documentation only. No network transport, message
        // submission, provider offer, assignment, acceptance,
        // visit confirmation or billing activity.
        return result;
    }
}
