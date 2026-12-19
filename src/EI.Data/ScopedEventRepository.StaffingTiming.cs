using System.Text.Json;
using System.Text.Json.Serialization;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StaffingTimingBody(
    StaffingTimingAnchors Anchors,
    string SourceReference,
    string Note,
    DateTimeOffset ReportedAt);

public sealed record StaffingTimingCommand(
    string CaseId,string ServiceId,string IdempotencyKey,
    int ExpectedVersion,StaffingTimingBody Body);

public sealed record StaffingTimingResult(
    int Version,
    string PlanId,int PlanVersion,
    string? AuthorizationId,int? AuthorizationVersion,
    StaffingTimingAnchors Anchors,
    StaffingTimingCalculation Calculation,
    string SourceReference,
    string SourceEventId,
    DateTimeOffset ReportedAt,
    DateTimeOffset KnownAt);

public sealed record StaffingTimingProjection(
    int Version,bool SourceReviewRequired,
    StaffingTimingResult? Original,
    StaffingTimingResult[] History,
    StaffingEvidenceFinding[] Evidence,
    StaffingTimingReview? CurrentReview,
    StaffingTimingReview? OriginalReview);

public sealed partial class ScopedEventRepository
{
    private static async Task<PolicyRule?> TryLoadTimingPolicyAsync(
        EiscDbContext db,string activity,DateOnly? anchor,
        DateTimeOffset now,CancellationToken ct)
    {
        if (anchor is not DateOnly date)
            return null;

        try
        {
            return await LoadStagePolicyAsync(
                db,activity,date,now,ct);
        }
        catch (InvalidOperationException failure)
            when (failure.Message==
                "Exactly one applicable policy identity required.")
        {
            // Missing or ambiguous policy is explicit.
            // No implicit fallback policy.
            return null;
        }
    }

    private static async Task<StaffingTimingProjection>
        ReadStaffingTimingAsync(
            EiscDbContext db,string caseId,string serviceId,
            DateTimeOffset now,CancellationToken ct)
    {
        var rows=await db.Database.SqlQuery<string>($"""
            SELECT result_json::text AS "Value"
            FROM staffing_timing_report
            WHERE case_id={caseId} AND service_id={serviceId}
              AND created_at<={now}
            ORDER BY version DESC
            """).ToArrayAsync(ct);

        var history=rows.Select(row =>
            JsonSerializer.Deserialize<StaffingTimingResult>(row)
                ?? throw new InvalidOperationException(
                    "Invalid timing report history.")).ToArray();

        var sourceReview=false;

        foreach (var item in history)
        {
            if (!await StaffingSourceCurrentAsync(
                db,caseId,item.SourceEventId,now,ct))
            {
                sourceReview=true;
                break;
            }
        }

        var evidence=await ReadStaffingEvidenceAsync(
            db,caseId,serviceId,now,ct);

        var latest=history.FirstOrDefault();

        var currentReview=latest is null ? null :
            StaffingEvidenceRules.AssessTiming(
                latest.SourceEventId,latest.Anchors,
                latest.Calculation,sourceReview,evidence);

        var original=history.LastOrDefault();

        var originalReview=original is null ? null :
            StaffingEvidenceRules.AssessTiming(
                original.SourceEventId,original.Anchors,
                original.Calculation,sourceReview,evidence);

        return new(
            latest?.Version ?? 0,
            sourceReview,
            original,
            history,
            evidence.Where(item=>item.Kind!="delivery").ToArray(),
            currentReview,
            originalReview);
    }

    public async Task<StaffingTimingResult>
        RecordStaffingTimingAsync(
            RepositoryIdentity identity,
            StaffingTimingCommand command,
            CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var body=command.Body;
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(body.Anchors);

        if (!StaffingText(command.IdempotencyKey,200) ||
            command.ExpectedVersion<0 ||
            !StaffingText(body.SourceReference,500) ||
            (body.Anchors.LaterProjectionReference is string reference &&
             !StaffingText(reference,500)))
            throw new ArgumentException(
                "Explicit timing evidence reference required.");

        await using var db=Open(identity);
        await using var tx=await db.Database.BeginTransactionAsync(ct);

        var now=await InitializeAsync(db,ct);

        await AuthorizeAsync(db,identity,command.CaseId,now,ct);

        if (!await HasDocumentScopeAsync(
                db,identity,command.CaseId,"staffing",now,ct))
            throw new UnauthorizedAccessException(
                "Staffing timing scope required.");

        var service=await db.Services.AsNoTracking()
            .SingleOrDefaultAsync(s =>
                s.Id==command.ServiceId &&
                s.CaseId==command.CaseId &&
                s.Discipline!="service_coordination" &&
                s.CreatedAt<=now,ct)
            ?? throw new UnauthorizedAccessException(
                "Timing service access denied.");

        var receipt=Hash(new {
            operation="staffing_timing_v1",
            identity.AgencyId,identity.ActorId,
            command.IdempotencyKey
        });

        var request=Hash(new { identity,command });

        var previousHash=await db.Database.SqlQuery<string>($"""
            SELECT request_hash AS "Value"
            FROM staffing_timing_report
            WHERE id={receipt}
            """).SingleOrDefaultAsync(ct);

        if (previousHash is not null)
        {
            if (previousHash!=request)
                throw new InvalidOperationException(
                    "Conflicting timing report request.");

            var retained=await db.Database.SqlQuery<string>($"""
                SELECT result_json::text AS "Value"
                FROM staffing_timing_report
                WHERE id={receipt}
                """).SingleAsync(ct);

            AddAudit(db,identity,"staffing_timing_replay",
                "service",service.Id,request,now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return JsonSerializer.Deserialize<StaffingTimingResult>(
                retained) ?? throw new InvalidOperationException(
                    "Invalid retained timing report.");
        }

        RequireStaffingReport(body.Note,body.ReportedAt,now);

        if (!await db.Cases.AnyAsync(c =>
            c.Id==command.CaseId && c.Status=="open",ct))
            throw new InvalidOperationException("Open case required.");

        var history=await ReadStaffingTimingAsync(
            db,command.CaseId,service.Id,now,ct);

        if (history.Version!=command.ExpectedVersion ||
            history.SourceReviewRequired)
            throw new InvalidOperationException(
                "Timing report version or source requires review.");

        if (history.History.FirstOrDefault() is { } previous &&
            body.ReportedAt<previous.ReportedAt)
            throw new InvalidOperationException(
                "Timing successor predates the previous report.");

        var zone=TimeZoneInfo.FindSystemTimeZoneById(
            await db.Agencies.AsNoTracking()
                .Select(a=>a.IanaTz).SingleAsync(ct));

        var occurrence=DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(
                body.ReportedAt,zone).DateTime);

        StaffingTimingRules.Validate(body.Anchors,occurrence);

        var original=await db.Authorizations.AsNoTracking()
            .SingleOrDefaultAsync(a =>
                a.ServiceId==service.Id &&
                a.Id==service.AuthorizationId &&
                a.Version==service.AuthorizationVersion &&
                a.CreatedAt<=now,ct);

        var nyc=await TryLoadTimingPolicyAsync(
            db,"nyc_service_start",
            body.Anchors.ParentSignatureOn,now,ct);

        var state=await TryLoadTimingPolicyAsync(
            db,"state_service_start",
            body.Anchors.ProjectedInitiationOn,now,ct);

        var calculation=StaffingTimingRules.Calculate(
            body.Anchors,original?.StartDate,
            nyc,state,occurrence);

        var source=await AddStaffingSourceAsync(
            db,identity,command.CaseId,receipt[..32],
            "staffing_timing_reported",null,
            [
                new("service:"+service.Id,
                    "Service-specific timing report","osc"),
                new("reported-source-reference",
                    body.SourceReference,"osc"),
                new("reported-timing-facts",body.Note,"osc")
            ],
            body.ReportedAt,now,ct);

        var result=new StaffingTimingResult(
            checked(history.Version+1),
            service.PlanId,service.PlanVersion,
            service.AuthorizationId,service.AuthorizationVersion,
            body.Anchors,calculation,body.SourceReference,
            source.Id,body.ReportedAt,source.StKnownAt);

        var json=JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO staffing_timing_report(
                agency_id,id,case_id,service_id,version,
                evidence_event_id,request_hash,result_json,created_at)
            VALUES (
                {identity.AgencyId},{receipt},{command.CaseId},
                {service.Id},{result.Version},{source.Id},
                {request},CAST({json} AS jsonb),{source.StKnownAt})
            """,ct);

        AddAudit(db,identity,"record_staffing_timing",
            "service",service.Id,request,source.StKnownAt);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // Neither timing capture nor provisional calculation
        // changes a task, service, consent or authorization.
        return result;
    }
}
