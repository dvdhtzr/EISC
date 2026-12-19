using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record IfspAmendmentProjection(
    string Id, string PlanId, int PlanVersion, string RequestKind,
    string Disposition, string Reason, string RightsFollowUp,
    string? SuccessorPlanId, int? SuccessorPlanVersion,
    DateTimeOffset CreatedAt);

public sealed record RecurringReviewProjection(
    string Id, string PlanId, int PlanVersion, string ReviewKind,
    DateOnly DueOn, string State, string? HoldReason,
    DateTimeOffset? CompletedAt, bool Overdue, bool CurrentPlan);

public sealed record IfspReviewProjection(
    string? CurrentPlanId, int CurrentPlanVersion,
    IfspAmendmentProjection[] Amendments,
    RecurringReviewProjection[] Reviews,
    string Readiness, bool AutomaticEffectsDisabled);

public sealed partial class ScopedEventRepository
{
    internal static async Task<IfspReviewProjection> ReadIfspReviewProjectionAsync(
        EiscDbContext db, string caseId, DateTimeOffset now, CancellationToken ct)
    {
        var plan = await db.Plans.AsNoTracking()
            .Where(p => p.CaseId == caseId)
            .OrderByDescending(p => p.Version)
            .Select(p => new { p.Id, p.Version })
            .FirstOrDefaultAsync(ct);

        // The evaluation workspace is also read by earlier authentication
        // qualification phases, before an IFSP plan is necessarily present.
        // Missing plan state is an explicit prerequisite hold, not a server
        // error and never implies review completion or plan authority.
        if (plan is null)
        {
            return new(
                null, 0, [], [],
                "review_or_prerequisite_hold",
                AutomaticEffectsDisabled: true);
        }

        var amendmentJson = await db.Database.SqlQuery<string>($"""
            SELECT coalesce(jsonb_agg(jsonb_build_object(
                'Id',id,'PlanId',current_plan_id,'PlanVersion',current_plan_version,
                'RequestKind',request_kind,'Disposition',disposition,'Reason',reason,
                'RightsFollowUp',rights_follow_up,'SuccessorPlanId',successor_plan_id,
                'SuccessorPlanVersion',successor_plan_version,'CreatedAt',created_at)
                ORDER BY created_at,id),'[]'::jsonb)::text AS "Value"
            FROM ifsp_amendment
            WHERE case_id={caseId} AND created_at <= {now}
            """).SingleAsync(ct);
        var amendments = JsonSerializer.Deserialize<IfspAmendmentProjection[]>(amendmentJson)
            ?? throw new InvalidOperationException("Invalid IFSP amendment history.");

        var reviewJson = await db.Database.SqlQuery<string>($"""
            SELECT coalesce(jsonb_agg(jsonb_build_object(
                'Id',id,'PlanId',plan_id,'PlanVersion',plan_version,
                'ReviewKind',review_kind,'DueOn',due_on,'State',state,
                'HoldReason',hold_reason,'CompletedAt',completed_at,
                'Overdue',(due_on < ({now})::date AND state <> 'completed'),
                'CurrentPlan',(plan_id={plan.Id} AND plan_version={plan.Version}))
                ORDER BY due_on,id),'[]'::jsonb)::text AS "Value"
            FROM recurring_review
            WHERE case_id={caseId} AND created_at <= {now}
            """).SingleAsync(ct);
        var reviews = JsonSerializer.Deserialize<RecurringReviewProjection[]>(reviewJson)
            ?? throw new InvalidOperationException("Invalid recurring review history.");

        var currentAmendment = amendments.LastOrDefault();
        var latestReviews = reviews
            .Where(r => r.CurrentPlan)
            .GroupBy(r => r.ReviewKind, StringComparer.Ordinal)
            .Select(g => g.Last())
            .ToArray();
        var blocked = currentAmendment is { Disposition: not "approved" } ||
            latestReviews.Any(r => r.State == "held" || r.Overdue);

        return new(
            plan.Id, plan.Version, amendments, reviews,
            blocked ? "review_or_prerequisite_hold" : "ready_for_explicit_review",
            AutomaticEffectsDisabled: true);
    }
}
