using System.Text.Json;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private static async Task<StaffingEvidenceFinding[]>
        ReadStaffingEvidenceAsync(
            EiscDbContext db,string caseId,string serviceId,
            DateTimeOffset now,CancellationToken ct)
    {
        var rows=await db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object(
                'TargetEventId',r.target_event_id,
                'Kind',r.kind,
                'Version',r.version,
                'ReviewId',r.id,
                'KnownAt',r.created_at,
                'Status',CASE
                    WHEN b.bucket<>'originals'
                      OR b.superseded_at IS NOT NULL
                      OR b.hash<>r.source_hash
                      OR u.disabled_at IS NOT NULL
                      OR u.argon2_hash IS NULL
                      OR u.totp_secret IS NULL
                      OR NOT ('supervisor'=ANY(u.roles))
                      OR e.author_id=r.reviewer_id
                      OR EXISTS (
                          SELECT 1 FROM event successor
                          WHERE successor.agency_id=e.agency_id
                            AND successor.case_id=e.case_id
                            AND successor.prev_event_id=e.id
                            AND successor.st_known_at<={now})
                      OR NOT EXISTS (
                          SELECT 1 FROM assignment a
                          WHERE a.agency_id=r.agency_id
                            AND a.case_id=r.case_id
                            AND a.agency_user_id=r.reviewer_id
                            AND a.role='supervisor'
                            AND a.scope='documents_review'
                            AND a.created_at<={now}
                            AND a."start"<={now}
                            AND (a."end" IS NULL OR a."end">{now}))
                      OR (r.kind<>'delivery' AND NOT EXISTS (
                          SELECT 1 FROM assignment a
                          WHERE a.agency_id=r.agency_id
                            AND a.case_id=r.case_id
                            AND a.agency_user_id=r.reviewer_id
                            AND a.role='supervisor'
                            AND a.scope='consents'
                            AND a.created_at<={now}
                            AND a."start"<={now}
                            AND (a."end" IS NULL OR a."end">{now})))
                    THEN 'review_required'
                    ELSE r.decision
                END
            )::text AS "Value"
            FROM staffing_report_review r
            JOIN blob b
              ON b.agency_id=r.agency_id AND b.id=r.blob_id
            JOIN user_account u
              ON u.agency_id=r.agency_id AND u.id=r.reviewer_id
            JOIN event e
              ON e.agency_id=r.agency_id
             AND e.case_id=r.case_id AND e.id=r.target_event_id
            WHERE r.case_id={caseId} AND r.service_id={serviceId}
              AND r.created_at<={now}
            ORDER BY r.target_event_id,r.kind,r.version DESC
            """).ToArrayAsync(ct);

        return rows.Select(row =>
            JsonSerializer.Deserialize<StaffingEvidenceFinding>(row)
                ?? throw new InvalidOperationException(
                    "Invalid staffing review history."))
            .ToArray();
    }
}
