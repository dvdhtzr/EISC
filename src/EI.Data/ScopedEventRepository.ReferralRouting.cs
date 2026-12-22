using System.Text.Json;
using EI.Data.Records;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

// An advisory route, not a statutory task, clinical decision or notification.
public sealed record ReferralRoutingProjection(
    string Status, DateOnly OriginalReferralDate, DateOnly? LateReferralCutoff,
    string? PolicyId, int? PolicyVersion, string? SourceDocumentId,
    string? SourceSection, DateTimeOffset PolicyKnownAt);

public sealed partial class ScopedEventRepository
{
    private static async Task<ReferralRoutingProjection?> ReadReferralRoutingAsync(
        EiscDbContext db, RepositoryIdentity identity, CaseRow row,
        DateTimeOffset now, CancellationToken ct)
    {
        // Only the current primary with both live scopes receives this route.
        // No temporary coverage, emergency access or general supervisor access.
        if (row.Status != "open" || row.AssignedCoordinatorId != identity.ActorId ||
            !await db.Assignments.AsNoTracking().AnyAsync(a =>
                a.CaseId == row.Id && a.AgencyUserId == identity.ActorId &&
                a.Role == "coordinator" && a.Scope == "intake" &&
                a.CreatedAt <= now && a.Start <= now && (a.End == null || a.End > now),ct) ||
            !await db.Assignments.AsNoTracking().AnyAsync(a =>
                a.CaseId == row.Id && a.AgencyUserId == identity.ActorId &&
                a.Role == "coordinator" && a.Scope == "events" &&
                a.CreatedAt <= now && a.Start <= now && (a.End == null || a.End > now),ct))
            return null;

        ReferralRoutingProjection Hold(string reason) =>
            new(reason,row.ReferralDate,null,null,null,null,null,row.CreatedAt);

        var birth = await db.People.AsNoTracking().Where(p =>
            p.Id == row.ChildId && p.Kind == "child" && p.VerifiedIdentity &&
            p.CreatedAt <= now).Select(p => p.BirthDate).SingleOrDefaultAsync(ct);
        if (birth is not DateOnly birthDate || birthDate > row.ReferralDate)
            return Hold("identity_review_required");

        // For an independently admitted case, a later identity-review
        // successor must not silently substitute the recorded birth date.
        var identityChanged = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM referral_admission_receipt r
                JOIN referral_admission_evidence e
                  ON e.agency_id=r.agency_id AND e.id=r.evidence_id
                WHERE e.case_id={row.Id} AND (
                    NOT EXISTS (SELECT 1 FROM referral_identity_review q
                        WHERE q.agency_id=r.agency_id AND q.evidence_id=r.evidence_id
                          AND q.version=r.identity_review_version
                          AND q.decision='verified' AND q.reviewed_birth_date={birthDate})
                    OR EXISTS (SELECT 1 FROM referral_identity_review q
                        WHERE q.agency_id=r.agency_id AND q.evidence_id=r.evidence_id
                          AND q.version>r.identity_review_version AND q.created_at<={now})
                )
            ) AS "Value"
            """).SingleAsync(ct);
        if (identityChanged)
            return Hold("identity_review_required");

        // The original referral date and knowledge time are immutable inputs.
        // No later policy version can silently reclassify the referral.
        if (row.CreatedAt > now)
            return Hold("policy_review_required");
        PolicyRule policy;
        try
        {
            policy = await LoadStagePolicyAsync(db,"transition",row.ReferralDate,row.CreatedAt,ct);
        }
        catch (InvalidOperationException ex) when (
            ex.Message == "Exactly one applicable policy identity required.")
        {
            return Hold("policy_review_required");
        }

        catch (Exception ex) when (ex is ArgumentException or JsonException or FormatException)
        {
            return Hold("policy_review_required");
        }

        try
        {
            var record = new CaseRecord(row.Id,row.ChildId,row.EiNumber,
                row.ReferralDate,row.AssignedCoordinatorId,row.Status,
                new RecordStamp(row.AgencyId,row.CreatedAt,row.CreatedBy));
            var schedule = TransitionRules.Schedule(record,birthDate,row.ReferralDate,policy);
            var status = row.ReferralDate >= birthDate.AddYears(3)
                ? "age_boundary_review_required"
                : schedule.LateReferral ? "late_referral_review_required"
                : schedule.LateEligibility ? "late_eligibility_review_required" : "ordinary_referral";
            return new(status,row.ReferralDate,schedule.LateReferralCutoff,
                schedule.PolicyId,schedule.PolicyVersion,schedule.SourceDocumentId,
                schedule.SourceSection,row.CreatedAt);
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or
            InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            // Invalid cutoff or missing/ambiguous eligibility bands cannot
            // grant an ordinary-route determination or a deadline exception.
            return new("policy_review_required",row.ReferralDate,null,
                policy.Id,policy.Version,policy.SourceDocumentId,policy.Section,row.CreatedAt);
        }
    }
}
