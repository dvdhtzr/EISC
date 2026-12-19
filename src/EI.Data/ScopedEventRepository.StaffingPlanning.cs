using EI.Data.Records;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record StaffingPlanningSnapshot(
    string Status,
    DateOnly BusinessDate,
    int? RecordedWeeklyVisits,
    int? CurrentWeeklyVisits,
    string? AuthorizationId,
    int? AuthorizationVersion,
    DateOnly? AuthorizationStartOn,
    DateOnly? AuthorizationEndOn,
    bool OriginalScheduleStillBound,
    bool CanPrepareStaffing);

public sealed partial class ScopedEventRepository
{
    // Invoked inside the already authorized staffing read
    // transaction, using the same agency history lock and
    // known-time cutoff as the first-visit projection.
    private static async Task<StaffingPlanningSnapshot>
        ReadStaffingPlanningAsync(
            EiscDbContext db,
            ServiceRow service,
            bool caseOpen,
            DateOnly businessDate,
            DateTimeOffset now,
            CancellationToken ct)
    {
        var recordedVisits =
            StaffingScheduleRules.ReadWeeklyVisits(
                service.Frequency);

        var plans = await db.Plans.AsNoTracking()
            .Where(p =>
                p.CaseId == service.CaseId &&
                p.CreatedAt <= now &&
                p.SignedAt <= now &&
                p.EffectiveFrom <= businessDate &&
                (p.EffectiveTo == null ||
                 p.EffectiveTo >= businessDate))
            .ToArrayAsync(ct);

        var currentPlans = plans
            .GroupBy(p => p.Id,StringComparer.Ordinal)
            .Select(g => g.MaxBy(p => p.Version)!)
            .ToArray();

        var planCurrent =
            currentPlans.Length == 1 &&
            currentPlans[0].Id == service.PlanId &&
            currentPlans[0].Version == service.PlanVersion;

        AuthorizationRow? selected = null;

        var ambiguousReplacement = false;
        var originalScheduleStillBound = false;

        if (service.AuthorizationId is not null &&
            service.AuthorizationVersion is int originalVersion)
        {
            var original = await db.Authorizations.AsNoTracking()
                .SingleOrDefaultAsync(a =>
                    a.Id == service.AuthorizationId &&
                    a.ServiceId == service.Id &&
                    a.Version == originalVersion &&
                    a.CreatedAt <= now,ct);

            if (original is not null)
            {
                // Reuse the committed-approval lineage
                // established by M4. Pending parent requests
                // do not alter effective authorization.
                var replacements = await db.Database.SqlQuery<int>(
                    $"""
                    SELECT a.original_version + 1 AS "Value"
                    FROM authorization_change_approval a
                    JOIN authorization_change_receipt r
                      ON r.agency_id = a.agency_id
                     AND r.approval_id = a.id
                    WHERE a.case_id = {service.CaseId}
                      AND a.service_id = {service.Id}
                      AND a.authorization_id = {original.Id}
                      AND a.original_version >= {original.Version}
                      AND a.effective_on <= {businessDate}
                      AND a.approved_at <= {now}
                      AND r.created_at <= {now}
                    """).ToArrayAsync(ct);

                if (replacements.Length == 0)
                {
                    selected = original;
                    originalScheduleStillBound = true;
                }
                else if (replacements.Length == 1 &&
                         replacements[0] == original.Version + 1)
                {
                    selected = await db.Authorizations.AsNoTracking()
                        .SingleOrDefaultAsync(a =>
                            a.Id == original.Id &&
                            a.ServiceId == service.Id &&
                            a.Version == replacements[0] &&
                            a.CreatedAt <= now,ct);

                    // Current authorization may be newer,
                    // but this immutable service schedule
                    // still refers to its original version.
                    originalScheduleStillBound = false;
                }
                else
                {
                    // Do not guess among multiple successor
                    // versions or incomplete authority lineage.
                    ambiguousReplacement = true;
                }
            }
        }

        var current =
            selected is not null &&
            selected.StartDate <= businessDate &&
            selected.EndDate >= businessDate;

        var status = ambiguousReplacement
            ? "authorization_lineage_review_required"
            : StaffingScheduleRules.AuthorityStatus(
                caseOpen,
                selected is not null,
                current,
                planCurrent,
                originalScheduleStillBound,
                recordedVisits,
                service.DurationMinutes);

        var canPrepare = status == "current";

        return new StaffingPlanningSnapshot(
            status,
            businessDate,
            recordedVisits,
            canPrepare ? recordedVisits : null,
            selected?.Id,
            selected?.Version,
            selected?.StartDate,
            selected?.EndDate,
            originalScheduleStillBound,
            canPrepare);
    }
}
