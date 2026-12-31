using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record QueueAttention(
    string CaseId,
    string? ServiceId,
    string Kind,
    string Priority,
    DateOnly? DueOn,
    string? RecordedOwnerId,
    string? ReviewOwnerId,
    string? ReviewRoutingStatus);

public sealed partial class ScopedEventRepository
{
    private static async Task<QueueAttention[]>
        ReadCoordinationAttentionAsync(
            EiscDbContext db,
            RepositoryIdentity identity,
            QueueCase[] cases,
            string timezone,
            DateTimeOffset now,
            CancellationToken ct)
    {
        var zone=TimeZoneInfo.FindSystemTimeZoneById(timezone);

        var today=DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(now,zone).DateTime);

        var items=new List<QueueAttention>();

        void Add(
            string caseId,string? serviceId,
            IEnumerable<CoordinationAttention> attention,
            string[] documentReviewers,
            string[] timingReviewers)
        {
            foreach (var a in attention)
            {
                string[]? reviewers=a.Kind switch
                {
                    "timing_policy_review" or
                    "timing_evidence_review"=>timingReviewers,

                    "replacement_review" or
                    "replacement_followup" or
                    "delivery_source_review" or
                    "staffing_source_review" or
                    "service_authority_review" or
                    "monitoring_source_review" or
                    "monitoring_roster_review"=>documentReviewers,

                    _=>null
                };

                items.Add(new QueueAttention(
                    caseId,serviceId,a.Kind,a.Priority,
                    a.DueOn,a.RecordedOwnerId,
                    reviewers?.Length==1 ? reviewers[0] : null,
                    reviewers is null ? null :
                        reviewers.Length==1
                            ? "eligible_supervisor_identified"
                            : reviewers.Length==0
                                ? "supervisor_scope_missing"
                                : "supervisor_selection_required"));
            }
        }

        var scopedIds = cases.Where(c => c.Status == "open").Select(c => c.CaseId).ToArray();
        var intakeCases = await db.Cases.AsNoTracking().Where(c =>
            scopedIds.Contains(c.Id) && c.AssignedCoordinatorId == identity.ActorId &&
            db.Assignments.Any(a => a.CaseId == c.Id && a.AgencyUserId == identity.ActorId &&
                a.Role == "coordinator" && a.Scope == "intake" && a.CreatedAt <= now &&
                a.Start <= now && (a.End == null || a.End > now))).ToArrayAsync(ct);
        var intakeById = intakeCases.ToDictionary(c => c.Id,StringComparer.Ordinal);

        foreach (var record in cases.Where(c=>c.Status=="open"))
        {
            if (intakeById.TryGetValue(record.CaseId,out var caseRow))
            {
                var referralRoute = await ReadReferralRoutingAsync(db,identity,caseRow,now,ct);
                if (referralRoute is { Status: not "ordinary_referral" })
                    items.Add(new QueueAttention(record.CaseId,null,referralRoute.Status,
                        "review",null,identity.ActorId,null,null));
            }

            if (!await HasDocumentScopeAsync(
                db,identity,record.CaseId,"staffing",now,ct))
                continue;

            var documentReviewers=await db.Assignments.AsNoTracking()
                .Where(a=>
                    a.CaseId==record.CaseId &&
                    a.Role=="supervisor" &&
                    a.Scope=="documents_review" &&
                    a.CreatedAt<=now &&
                    a.Start<=now &&
                    (a.End==null || a.End>now) &&
                    db.UserAccounts.Any(u=>
                        u.Id==a.AgencyUserId &&
                        u.DisabledAt==null &&
                        u.Argon2Hash!=null &&
                        u.TotpSecret!=null &&
                        u.Roles.Contains("supervisor")))
                .Select(a=>a.AgencyUserId)
                .Distinct().ToArrayAsync(ct);

            var timingReviewers=await db.Assignments.AsNoTracking()
                .Where(a=>
                    a.CaseId==record.CaseId &&
                    a.Role=="supervisor" &&
                    a.Scope=="consents" &&
                    a.CreatedAt<=now &&
                    a.Start<=now &&
                    (a.End==null || a.End>now) &&
                    documentReviewers.Contains(a.AgencyUserId))
                .Select(a=>a.AgencyUserId)
                .Distinct().ToArrayAsync(ct);

            var monitoring=await ReadMonthlyMonitoringAsync(
                db,record.CaseId,today,now,ct);

            Add(record.CaseId,null,
                CoordinationAttentionRules.Monthly(
                    monitoring,today),
                documentReviewers,timingReviewers);

            var roster=monitoring.CurrentRoster
                .Select(s=>s.ServiceId)
                .ToHashSet(StringComparer.Ordinal);

            var services=await db.Services.AsNoTracking()
                .Where(s=>
                    s.CaseId==record.CaseId &&
                    s.CreatedAt<=now &&
                    s.Discipline!="service_coordination")
                .OrderBy(s=>s.Id)
                .ToArrayAsync(ct);

            foreach (var service in services)
            {
                var delivery=await ReadStaffingDeliveryAsync(
                    db,record.CaseId,service.Id,now,ct);

                var appointmentElapsed=delivery.History
                    .GroupBy(r=>r.OfferRevision)
                    .Select(g=>g.MaxBy(r=>r.Version)!)
                    .Any(r=>
                        r.Report.State=="start_planned" &&
                        r.Report.PlannedStart is DateTimeOffset start &&
                        start<=now);

                var current=roster.Contains(service.Id);

                var authorityStatus="historical";
                var staffingReview=false;
                var timingStatus="historical";

                if (current)
                {
                    var planning=await ReadStaffingPlanningAsync(
                        db,service,true,today,now,ct);

                    var staffing=await ReadStaffingHistoryAsync(
                        db,record.CaseId,service.Id,ct);

                    var reports=await ReadStaffingReportsAsync(
                        db,service,planning,staffing,now,ct);

                    var timing=await ReadStaffingTimingAsync(
                        db,record.CaseId,service.Id,now,ct);

                    authorityStatus=planning.Status;

                    staffingReview=staffing.RequiresReview ||
                        reports.PreferenceRequiresReview;

                    timingStatus=timing.CurrentReview?.Status ??
                        "timing_report_missing";

                    if (timingStatus=="ordinary_evidence_reviewed" &&
                        timing.OriginalReview is { } originalReview &&
                        originalReview.Status!="ordinary_evidence_reviewed")
                        timingStatus=originalReview.Status;
                }

                Add(record.CaseId,service.Id,
                    CoordinationAttentionRules.Service(
                        current,authorityStatus,staffingReview,
                        delivery.RequiresReview,
                        delivery.Replacement.Required,
                        delivery.Replacement.SearchOpen,
                        appointmentElapsed,timingStatus),
                    documentReviewers,timingReviewers);
            }
        }

        var scoped = scopedIds.ToHashSet(StringComparer.Ordinal);
        foreach (var change in await ReadPlanChangeAttentionAsync(db, identity, ct))
            if (scoped.Contains(change.CaseId))
                items.Add(new QueueAttention(change.CaseId, change.ServiceId, change.Kind, "review", change.DueOn, identity.ActorId, null, null));
        foreach (var follow in await ReadFollowUpAttentionAsync(db, identity, ct))
            if (scoped.Contains(follow.CaseId))
                items.Add(new QueueAttention(follow.CaseId, follow.ServiceId, follow.Kind, follow.Priority, follow.DueOn, identity.ActorId, null, null));

        return items
            .OrderBy(a=>a.Priority switch
            {
                "overdue"=>0,
                "due_today"=>1,
                "review"=>2,
                _=>3
            })
            .ThenBy(a=>a.DueOn)
            .ThenBy(a=>a.CaseId,StringComparer.Ordinal)
            .ThenBy(a=>a.ServiceId,StringComparer.Ordinal)
            .ThenBy(a=>a.Kind,StringComparer.Ordinal)
            .ToArray();
    }
}
