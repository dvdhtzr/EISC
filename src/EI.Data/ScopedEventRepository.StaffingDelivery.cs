using System.Text.Json;
using System.Text.Json.Serialization;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StaffingDeliveryBody(
    string Operation,int OfferRevision,string ParticipantId,
    string Note,DateTimeOffset ReportedAt,
    DateTimeOffset? PlannedStart,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    string? ReplacesDisruptionEventId=null);

public sealed record StaffingDeliveryCommand(
    string CaseId,string ServiceId,string IdempotencyKey,
    int ExpectedVersion,StaffingDeliveryBody Body);

public sealed record StaffingDeliveryResult(
    int Version,int OfferRevision,string ProviderId,
    string? PractitionerId,string ParticipantId,
    string SourceEventId,DateTimeOffset KnownAt,
    StaffingDeliveryState Report,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    string? ReplacesDisruptionEventId=null);

public sealed record StaffingDeliveryProjection(
    int Version,bool RequiresReview,
    StaffingDeliveryResult[] History,
    StaffingReplacementProjection Replacement,
    StaffingEvidenceFinding[] Evidence);

public sealed partial class ScopedEventRepository
{
    private static async Task<StaffingDeliveryProjection>
        ReadStaffingDeliveryAsync(
            EiscDbContext db,string caseId,string serviceId,
            DateTimeOffset now,CancellationToken ct)
    {
        var json=await db.Database.SqlQuery<string>($"""
            SELECT result_json::text AS "Value"
            FROM staffing_delivery_report
            WHERE case_id={caseId} AND service_id={serviceId}
              AND created_at<={now}
            ORDER BY version DESC
            """).ToArrayAsync(ct);

        var history=json.Select(value =>
            JsonSerializer.Deserialize<StaffingDeliveryResult>(value)
                ?? throw new InvalidOperationException(
                    "Invalid delivery report history.")).ToArray();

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

        var evidence=(await ReadStaffingEvidenceAsync(
            db,caseId,serviceId,now,ct))
            .Where(item=>item.Kind=="delivery").ToArray();

        var replacement=await ReadStaffingReplacementAsync(
            db,caseId,serviceId,history,review,evidence,now,ct);

        return new(history.FirstOrDefault()?.Version ?? 0,
            review,history,replacement,evidence);
    }

    public async Task<StaffingDeliveryResult>
        RecordStaffingDeliveryAsync(
            RepositoryIdentity identity,
            StaffingDeliveryCommand command,
            CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(command);

        var body=command.Body;
        ArgumentNullException.ThrowIfNull(body);

        if (!StaffingText(command.IdempotencyKey,200) ||
            command.ExpectedVersion<0 ||
            body.OfferRevision<0 ||
            !StaffingText(body.ParticipantId,200))
            throw new ArgumentException(
                "Valid delivery request identity required.");

        await using var db=Open(identity);
        await using var tx=await db.Database.BeginTransactionAsync(ct);

        var now=await InitializeAsync(db,ct);

        await AuthorizeAsync(db,identity,command.CaseId,now,ct);

        if (!await HasDocumentScopeAsync(
                db,identity,command.CaseId,"staffing",now,ct))
            throw new UnauthorizedAccessException(
                "Staffing scope required.");

        var service=await db.Services.AsNoTracking()
            .SingleOrDefaultAsync(s =>
                s.Id==command.ServiceId &&
                s.CaseId==command.CaseId &&
                s.Discipline!="service_coordination" &&
                s.CreatedAt<=now,ct)
            ?? throw new UnauthorizedAccessException(
                "Delivery service access denied.");

        var receipt=Hash(new {
            operation="staffing_delivery_v1",
            identity.AgencyId,identity.ActorId,
            command.IdempotencyKey
        });

        var request=Hash(new { identity,command });

        // Exact replay precedes new-state and version checks.
        // Live authorization still precedes replay.
        var previousHash=await db.Database.SqlQuery<string>($"""
            SELECT request_hash AS "Value"
            FROM staffing_delivery_report
            WHERE id={receipt}
            """).SingleOrDefaultAsync(ct);

        if (previousHash is not null)
        {
            if (previousHash!=request)
                throw new InvalidOperationException(
                    "Conflicting delivery report request.");

            var retained=await db.Database.SqlQuery<string>($"""
                SELECT result_json::text AS "Value"
                FROM staffing_delivery_report
                WHERE id={receipt}
                """).SingleAsync(ct);

            AddAudit(db,identity,"staffing_delivery_replay",
                "service",service.Id,request,now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return JsonSerializer.Deserialize<StaffingDeliveryResult>(
                retained) ?? throw new InvalidOperationException(
                    "Invalid delivery receipt.");
        }

        RequireStaffingReport(body.Note,body.ReportedAt,now);

        if (!await db.Cases.AnyAsync(c =>
            c.Id==command.CaseId && c.Status=="open",ct))
            throw new InvalidOperationException("Open case required.");

        var history=await ReadStaffingDeliveryAsync(
            db,command.CaseId,service.Id,now,ct);

        if (history.RequiresReview ||
            history.Version!=command.ExpectedVersion)
            throw new InvalidOperationException(
                "Delivery history or version requires review.");

        var prior=history.History.FirstOrDefault(
            r => r.OfferRevision==body.OfferRevision);

        var serviceLevel=body.OfferRevision==0;
        string? originalFirstVisitId=null;

        ReportedStaffingOffer? offer=null;

        if (serviceLevel)
        {
            if (body.Operation is not (
                "interruption" or "provider_departure" or
                "reported_resume"))
                throw new ArgumentException(
                    "A service-level continuity operation is required.");

            originalFirstVisitId=await ReadVerifiedFirstVisitIdAsync(
                db,service,now,ct)
                ?? throw new InvalidOperationException(
                    "Verified historical first visit required.");

            // Legacy service records do not establish the
            // identity of the provider. Preserve that uncertainty.
            await RequireFamilySpeakerAsync(
                db,command.CaseId,body.ParticipantId,now,ct);
        }
        else
        {
            if (body.Operation is "interruption" or "reported_resume")
                throw new ArgumentException(
                    "Service-level continuity report required.");

            offer=await ReadStructuredOfferAsync(
                db,command.CaseId,service.Id,body.OfferRevision,ct)
                ?? throw new InvalidOperationException(
                    "Exact delivery offer required.");

            if (body.Operation=="provider_departure" && prior is null)
                throw new InvalidOperationException(
                    "An existing provider commitment is required.");
        }

        var providerId=offer?.ProviderId ?? "";

        if (body.ReplacesDisruptionEventId is string replaces)
        {
            var disruption=history.Replacement.Disruptions
                .SingleOrDefault(d=>d.SourceEventId==replaces);

            if (!StaffingText(replaces,200) ||
                body.Operation!="reported_start" ||
                offer is null ||
                disruption is null ||
                disruption.Resolved ||
                disruption.OfferRevision==0 ||
                disruption.OfferRevision==body.OfferRevision ||
                body.ReportedAt<disruption.ReportedAt ||
                !history.History.Any(item=>
                    item.OfferRevision==body.OfferRevision &&
                    item.Report.State=="provider_commitment_reported" &&
                    item.Version>disruption.Version))
                throw new InvalidOperationException(
                    "Exact unresolved provider disruption and subsequent replacement commitment required.");
        }

        var next=StaffingDeliveryRules.Advance(
            prior?.Report,body.Operation,
            body.ReportedAt,body.PlannedStart,now);

        // Commitment and planning are prospective operations.
        // They require current authority, current preference
        // evidence and a compatible family-selected offer.
        if (offer is not null && body.Operation is ("provider_commitment" or "plan_start"))
        {
            var zone=TimeZoneInfo.FindSystemTimeZoneById(
                await db.Agencies.AsNoTracking()
                    .Select(a => a.IanaTz).SingleAsync(ct));

            var date=DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(now,zone).DateTime);

            var planning=await ReadStaffingPlanningAsync(
                db,service,true,date,now,ct);

            var staffingHistory=await ReadStaffingHistoryAsync(
                db,command.CaseId,service.Id,ct);

            var reports=await ReadStaffingReportsAsync(
                db,service,planning,staffingHistory,now,ct);

            var selected=reports.Offers.SingleOrDefault(
                item => item.Revision==body.OfferRevision);

            if (!planning.CanPrepareStaffing ||
                staffingHistory.RequiresReview ||
                reports.PreferenceRequiresReview ||
                reports.Preference is null ||
                selected is null || !selected.Current ||
                selected.Response!="selected" ||
                selected.Match.MatchingVisits is not > 0)
                throw new InvalidOperationException(
                    "Current compatible family-selected offer required.");

            if (body.ParticipantId!=offer.ProviderId)
                throw new UnauthorizedAccessException(
                    "The exact reporting provider is required.");

            if (body.Operation=="provider_commitment" &&
                history.History.GroupBy(item=>item.OfferRevision)
                    .Select(g=>g.MaxBy(item=>item.Version)!)
                    .Any(item =>
                        item.ProviderId==providerId &&
                        item.OfferRevision!=body.OfferRevision &&
                        item.Report.State!="provider_departure_reported"))
                throw new InvalidOperationException(
                    "Existing provider commitment requires resolution.");

            if (body.Operation=="plan_start")
            {
                var start=TimeZoneInfo.ConvertTime(
                    next.PlannedStart!.Value,zone);

                var need=new StaffingScheduleRequirement(
                    service.CaseId,service.Id,
                    planning.AuthorizationId ?? "",
                    planning.AuthorizationVersion ?? 0,
                    planning.CurrentWeeklyVisits ?? 0,
                    service.DurationMinutes,service.Mode,service.Location,
                    planning.CanPrepareStaffing,
                    planning.AuthorizationStartOn ?? default,
                    planning.AuthorizationEndOn ?? default);

                if (!StaffingDeliveryRules.MatchesPlannedAppointment(
                    need,reports.Preference.Preferences,offer,
                    DateOnly.FromDateTime(start.DateTime),
                    TimeOnly.FromDateTime(start.DateTime),now))
                    throw new InvalidOperationException(
                        "Planned visit does not match the reported schedule.");

                if (history.History.GroupBy(r=>r.OfferRevision)
                    .Select(g=>g.MaxBy(r=>r.Version)!)
                    .Any(r=>r.OfferRevision!=body.OfferRevision &&
                        r.Report.State=="start_planned" &&
                        r.Report.PlannedStart is DateTimeOffset other &&
                        next.PlannedStart.Value<other.AddMinutes(
                            service.DurationMinutes) &&
                        other<next.PlannedStart.Value.AddMinutes(
                            service.DurationMinutes)))
                    throw new InvalidOperationException(
                        "Competing planned first-visit appointments.");
            }
        }
        else if (!serviceLevel && body.ParticipantId!=providerId)
        {
            // A missed-start or actual-start report may also
            // originate from a verified case-linked family speaker.
            // It does not confer clinical or legal authority.
            await RequireFamilySpeakerAsync(
                db,command.CaseId,body.ParticipantId,now,ct);
        }

        if (!serviceLevel && body.ParticipantId==providerId &&
            !await db.People.AsNoTracking().AnyAsync(p =>
                p.Id==body.ParticipantId &&
                p.Kind=="staff" && p.VerifiedIdentity,ct))
            throw new UnauthorizedAccessException(
                "Verified provider identity required.");

        var source=await AddStaffingSourceAsync(
            db,identity,command.CaseId,receipt[..32],
            "staffing_delivery_"+body.Operation,
            body.ParticipantId,
            [
                new("service:"+service.Id,
                    "Service-specific delivery report","osc"),
                new(serviceLevel
                        ? "provider-identity-unresolved"
                        : "provider:"+providerId,
                    serviceLevel
                        ? "Service-level report; provider not established"
                        : "Exact reporting provider","osc"),
                new("continuity-anchor",
                    originalFirstVisitId ??
                        "offer:"+body.OfferRevision,"osc"),
                new("reported-delivery-facts",body.Note,
                    !serviceLevel && body.ParticipantId==providerId
                        ? "staffer" : "parent")
            ],
            body.ReportedAt,now,ct);

        var result=new StaffingDeliveryResult(
            checked(history.Version+1),body.OfferRevision,
            providerId,offer?.PractitionerId,
            body.ParticipantId,source.Id,source.StKnownAt,next,
            body.ReplacesDisruptionEventId);

        var json=JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO staffing_delivery_report(
                agency_id,id,case_id,service_id,version,
                offer_revision,provider_id,operation,
                evidence_event_id,request_hash,result_json,created_at)
            VALUES (
                {identity.AgencyId},{receipt},{command.CaseId},
                {service.Id},{result.Version},
                NULLIF({body.OfferRevision},0),
                NULLIF({providerId},''),{body.Operation},{source.Id},
                {request},CAST({json} AS jsonb),{source.StKnownAt})
            """,ct);

        AddAudit(db,identity,"record_staffing_delivery",
            "service",service.Id,request,source.StKnownAt);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // No update to task, service, plan, authorization,
        // case_stage_evidence or any financial record.
        return result;
    }
}
