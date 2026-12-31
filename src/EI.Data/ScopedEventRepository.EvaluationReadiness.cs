using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private sealed record ApplicabilityRecord(
        int Version,
        string Decision,
        string ChecklistId,
        string ChecklistBlobId,
        string ReviewerId,
        string Reason,
        DateTimeOffset KnownAt,
        bool ReviewerCurrentlyEligible);

    private sealed record ConditionalPacketItem(
        string Id,
        string Label,
        string Kind,
        string Status,
        int Version,
        string? Decision,
        string? ChecklistId,
        string? ReviewerId,
        string? Reason,
        DateTimeOffset? KnownAt,
        string[] SourceBlobIds);

    private static async Task<ConditionalPacketItem[]>
        ReadConditionalPacketAsync(
            EiscDbContext db,
            RepositoryIdentity identity,
            string caseId,
            DateTimeOffset now,
            bool consentAccess,
            string[] checklistSources,
            CancellationToken ct)
    {
        var definitions = new[]
        {
            (Id:"07",Label:"Telehealth consent",
                Kind:"mde_telehealth_consent",Restricted:true),
            (Id:"08",Label:"Delay documentation",
                Kind:"mde_delay_documentation",Restricted:false),
            (Id:"09",Label:"Outside evaluation",
                Kind:"mde_outside_evaluation",Restricted:false),
            (Id:"10",Label:"Family-directed assessment",
                Kind:"mde_family_assessment",Restricted:true)
        };

        var result = new List<ConditionalPacketItem>();

        foreach (var item in definitions)
        {
            if (item.Restricted && !consentAccess)
            {
                result.Add(new ConditionalPacketItem(
                    item.Id,item.Label,item.Kind,"restricted",
                    0,null,null,null,null,null,[]));

                continue;
            }

            var json = await db.Database.SqlQuery<string>(
                $"""
                SELECT jsonb_build_object(
                    'Version',d.version,
                    'Decision',d.decision,
                    'ChecklistId',d.checklist_id,
                    'ChecklistBlobId',p.blob_id,
                    'ReviewerId',d.reviewer_id,
                    'Reason',d.reason,
                    'KnownAt',d.created_at,
                    'ReviewerCurrentlyEligible',
                        EXISTS (
                            SELECT 1
                            FROM user_account u
                            JOIN assignment a
                              ON a.agency_id=u.agency_id
                             AND a.agency_user_id=u.id
                            WHERE u.agency_id=d.agency_id
                              AND u.id=d.reviewer_id
                              AND u.id<>{identity.ActorId}
                              AND u.id<>p.submitted_by
                              AND u.disabled_at IS NULL
                              AND u.argon2_hash IS NOT NULL
                              AND u.totp_secret IS NOT NULL
                              AND 'supervisor'=ANY(u.roles)
                              AND a.case_id=d.case_id
                              AND a.role='supervisor'
                              AND a.scope='documents_review'
                              AND a.created_at<={now}
                              AND a."start"<={now}
                              AND (a."end" IS NULL OR a."end">{now})
                              AND (
                                  NOT {item.Restricted}
                                  OR EXISTS (
                                      SELECT 1 FROM assignment s
                                      WHERE s.agency_id=d.agency_id
                                        AND s.case_id=d.case_id
                                        AND s.agency_user_id=u.id
                                        AND s.role='supervisor'
                                        AND s.scope='consents'
                                        AND s.created_at<={now}
                                        AND s."start"<={now}
                                        AND (s."end" IS NULL
                                            OR s."end">{now})
                                  )
                              )
                        )
                )::text AS "Value"
                FROM mde_packet_applicability d
                JOIN mde_packet_intake p
                  ON p.agency_id=d.agency_id
                 AND p.id=d.checklist_id
                WHERE d.case_id={caseId}
                  AND d.kind={item.Kind}
                  AND d.created_at<={now}
                ORDER BY d.version DESC
                LIMIT 1
                """).SingleOrDefaultAsync(ct);

            var recorded = json is null
                ? null
                : JsonSerializer.Deserialize<ApplicabilityRecord>(json)
                  ?? throw new InvalidOperationException(
                      "Invalid applicability record.");

            var sources = await ReadStageEvidenceAsync(
                db,identity,caseId,item.Kind,now,null,ct);

            var currentDecision = recorded is not null &&
                recorded.ReviewerCurrentlyEligible &&
                checklistSources.Length==1 &&
                checklistSources[0]==recorded.ChecklistBlobId;

            string status;

            if (recorded is null)
            {
                status = "applicability_unknown";
            }
            else if (!currentDecision)
            {
                status = "applicability_review_required";
            }
            else if (recorded.Decision=="required")
            {
                status = sources.Length switch
                {
                    0 => "not_verified",
                    1 => "verified",
                    _ => "review_required"
                };
            }
            else if (recorded.Decision=="not_applicable")
            {
                // Do not ignore a current document that conflicts
                // with an explicit non-applicability determination,
                // unless a supervisor rejected it.
                var conflictingDocument =
                    await db.Database.SqlQuery<bool>(
                        $"""
                        SELECT EXISTS (
                            SELECT 1 FROM mde_packet_intake p
                            WHERE p.case_id={caseId}
                              AND p.kind={item.Kind}
                              AND p.created_at<={now}
                              AND NOT EXISTS (
                                  SELECT 1
                                  FROM mde_packet_intake s
                                  WHERE s.agency_id=p.agency_id
                                    AND s.previous_id=p.id
                                    AND s.created_at<={now}
                              )
                              AND NOT EXISTS (
                                  SELECT 1
                                  FROM mde_packet_review r
                                  WHERE r.agency_id=p.agency_id
                                    AND r.intake_id=p.id
                                    AND r.decision='rejected'
                                    AND r.created_at<={now}
                              )
                        ) AS "Value"
                        """).SingleAsync(ct);

                status = sources.Length==0 && !conflictingDocument
                    ? "not_applicable"
                    : "review_required";
            }
            else
            {
                throw new InvalidOperationException(
                    "Unknown applicability decision.");
            }

            result.Add(new ConditionalPacketItem(
                item.Id,item.Label,item.Kind,status,
                recorded?.Version ?? 0,
                recorded?.Decision,
                recorded?.ChecklistId,
                recorded?.ReviewerId,
                recorded?.Reason,
                recorded?.KnownAt,
                sources.Order(StringComparer.Ordinal).ToArray()));
        }

        return result.ToArray();
    }
}
