using EI.Data.Records;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private const string ReferralPolicyMismatch = "Referral deadline policy mismatch.";

    private static async Task<DeadlineResult[]> BuildReferralClockAsync(
        EiscDbContext db, CaseRecord record, DateTimeOffset policyKnownAt,
        CancellationToken ct)
    {
        var snapshot = new CaseSnapshot(record, Array.Empty<CaseEvent>());
        var contact = await LoadStagePolicyAsync(db, "initial_contact",
            record.ReferralDate, policyKnownAt, ct);
        var appointment = await LoadStagePolicyAsync(db, "initial_appointment",
            record.ReferralDate, policyKnownAt, ct);
        var packet = await LoadStagePolicyAsync(db, "mde_packet",
            record.ReferralDate, policyKnownAt, ct);
        var deadlines = CalendarRules.ReferralSchedule(snapshot,
            record.ReferralDate, contact, appointment, packet);
        var day45 = CalendarRules.Evaluate(record.ReferralDate, record.ReferralDate,
            await LoadStagePolicyAsync(db, "referral_day_45",
                record.ReferralDate, policyKnownAt, ct));
        if (day45.Due != ReferralDeadlines.Day45(snapshot))
            throw new InvalidOperationException(ReferralPolicyMismatch);
        return [.. deadlines, day45];
    }

    // A clock created in the admission transaction uses exactly the policies
    // known at admission. Legacy cases retain the existing scheduling behavior.
    private static async Task<DateTimeOffset> ReferralClockKnownAtAsync(
        EiscDbContext db, string caseId, DateTimeOffset caseCreatedAt,
        DateTimeOffset now, CancellationToken ct)
    {
        var admittedWithClock = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM referral_admission_receipt r
                JOIN referral_admission_evidence e
                  ON e.agency_id=r.agency_id AND e.id=r.evidence_id
                WHERE e.case_id={caseId} AND r.created_at={caseCreatedAt}
                  AND (SELECT count(*) FROM task t
                       WHERE t.agency_id=e.agency_id AND t.case_id=e.case_id
                         AND t.created_at=r.created_at AND t.kind IN
                         ('initial_contact','initial_appointment','mde_packet','referral_day_45'))=4
            ) AS "Value"
            """).SingleAsync(ct);
        return admittedWithClock ? caseCreatedAt : now;
    }

    private static string ReferralTaskBasis(DeadlineResult deadline) =>
        $"policy:{deadline.PolicyId}:{deadline.PolicyVersion}:" +
        $"anchor:{deadline.Anchor:yyyy-MM-dd}:due:{deadline.Due:yyyy-MM-dd}";

    private static DateTimeOffset ReferralTaskDue(DeadlineResult deadline, TimeZoneInfo zone) =>
        new(TimeZoneInfo.ConvertTimeToUtc(deadline.Due.ToDateTime(
            new TimeOnly(23,59,59), DateTimeKind.Unspecified), zone));

    private static TaskRow NewReferralTask(RepositoryIdentity identity, string caseId,
        string kind, DeadlineResult deadline, TimeZoneInfo zone, DateTimeOffset now) => new()
    {
        AgencyId=identity.AgencyId,
        Id="stage-" + Hash(new { identity.AgencyId, CaseId=caseId, kind }),
        CaseId=caseId, Kind=kind, OwnerId=identity.ActorId,
        DueAt=ReferralTaskDue(deadline,zone), DeadlineBasis=ReferralTaskBasis(deadline),
        Status="open", CreatedAt=now, CreatedBy=identity.ActorId
    };
}
