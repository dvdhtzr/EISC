using EI.Data.Records;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record StaffingReplacementProjection(
    bool Required,bool SearchOpen,
    string? Reason,string? SourceEventId,
    DateTimeOffset? KnownAt,
    StaffingDisruptionDisposition[] Disruptions);

public sealed partial class ScopedEventRepository
{
    private static async Task<string?> ReadVerifiedFirstVisitIdAsync(
        EiscDbContext db,ServiceRow service,
        DateTimeOffset now,CancellationToken ct)
    {
        var confirmations=await db.Database.SqlQuery<string>($"""
            SELECT r.event_id AS "Value"
            FROM task_close_receipt r
            JOIN task t
              ON t.agency_id=r.agency_id AND t.id=r.task_id
            WHERE t.case_id={service.CaseId}
              AND t.service_id={service.Id}
              AND t.kind='confirm_first_visit'
              AND r.stage_evidence_id IS NOT NULL
              AND r.created_at<={now}
            """).ToArrayAsync(ct);

        if (confirmations.Length>1)
            throw new InvalidOperationException(
                "Ambiguous first-visit confirmation.");

        var id=confirmations.SingleOrDefault();

        if (id is null && service.FirstVisitOn is not null)
            id=service.FirstVisitEvidenceEventId;

        if (id is null)
            return null;

        return await db.Events
            .FromSqlInterpolated(
                $"SELECT * FROM effective_as_of({service.CaseId}, {now})")
            .AsNoTracking().AnyAsync(e =>
                e.Id==id && e.Kind=="first_visit",ct)
            ? id : null;
    }

    private static async Task<StaffingReplacementProjection>
        ReadStaffingReplacementAsync(
            EiscDbContext db,string caseId,string serviceId,
            StaffingDeliveryResult[] history,
            bool requiresReview,
            StaffingEvidenceFinding[] evidence,
            DateTimeOffset now,CancellationToken ct)
    {
        var facts=history.Select(item=>
            new StaffingContinuityFact(
                item.Version,item.OfferRevision,item.ProviderId,
                item.SourceEventId,item.Report.State,
                item.Report.ReportedAt,item.KnownAt,
                item.ReplacesDisruptionEventId)).ToArray();

        StaffingScheduleRequirement? need=null;
        FamilyStaffingPreferences? preferences=null;

        var selected=new Dictionary<int,ReportedStaffingOffer>();
        var disrupted=new Dictionary<int,ReportedStaffingOffer>();

        var businessDate=DateOnly.FromDateTime(now.UtcDateTime);

        // Only linked replacement candidates require the
        // additional capacity read. Ordinary history and
        // service-level resumption avoid this extra work.
        if (!requiresReview &&
            facts.Any(r=>r.ReplacesDisruptionEventId is not null))
        {
            var service=await db.Services.AsNoTracking()
                .SingleAsync(s=>s.Id==serviceId &&
                    s.CaseId==caseId,ct);

            var zone=TimeZoneInfo.FindSystemTimeZoneById(
                await db.Agencies.AsNoTracking()
                    .Select(a=>a.IanaTz).SingleAsync(ct));

            businessDate=DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(now,zone).DateTime);

            var caseOpen=await db.Cases.AsNoTracking()
                .AnyAsync(c=>c.Id==caseId && c.Status=="open",ct);

            var planning=await ReadStaffingPlanningAsync(
                db,service,caseOpen,businessDate,now,ct);

            var staffing=await ReadStaffingHistoryAsync(
                db,caseId,serviceId,ct);

            var reports=await ReadStaffingReportsAsync(
                db,service,planning,staffing,now,ct);

            need=new StaffingScheduleRequirement(
                caseId,serviceId,
                planning.AuthorizationId ?? "",
                planning.AuthorizationVersion ?? 0,
                planning.CurrentWeeklyVisits ?? 0,
                service.DurationMinutes,
                service.Mode,service.Location,
                planning.CanPrepareStaffing &&
                    !staffing.RequiresReview &&
                    !reports.PreferenceRequiresReview,
                planning.AuthorizationStartOn ?? default,
                planning.AuthorizationEndOn ?? default);

            preferences=reports.PreferenceRequiresReview
                ? null : reports.Preference?.Preferences;

            selected=reports.Offers
                .Where(o=>o.Current &&
                    o.Response=="selected" &&
                    o.Match.MatchingVisits is > 0)
                .ToDictionary(o=>o.Revision,o=>o.Offer);

            foreach (var revision in facts
                .Where(r=>r.OfferRevision>0 &&
                    StaffingReplacementRules.IsDisruption(r.State))
                .Select(r=>r.OfferRevision).Distinct())
            {
                var original=await ReadStructuredOfferAsync(
                    db,caseId,serviceId,revision,ct);

                if (original is not null &&
                    await StaffingSourceCurrentAsync(
                        db,caseId,original.SourceEventId,now,ct))
                    disrupted.Add(revision,original);
            }
        }

        var dispositions=StaffingReplacementRules.Reconcile(
            facts,evidence,requiresReview,need,preferences,
            selected,disrupted,businessDate,now);

        var pending=dispositions.Where(d=>!d.Resolved)
            .OrderByDescending(d=>d.Version).ToArray();

        var disruption=pending.FirstOrDefault();

        if (disruption is null)
            return new(false,false,
                requiresReview ? "delivery_source_review_required" : null,
                null,null,dispositions);

        var opened = !requiresReview &&
            await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (
                    SELECT 1 FROM staffing_action
                    WHERE case_id={caseId}
                      AND service_id={serviceId}
                      AND operation='open_replacement_search'
                      AND created_at>{disruption.KnownAt}
                      AND created_at<={now}
                ) AS "Value"
                """).SingleAsync(ct);

        return new(true,opened,disruption.State,
            disruption.SourceEventId,disruption.KnownAt,
            dispositions);
    }
}
