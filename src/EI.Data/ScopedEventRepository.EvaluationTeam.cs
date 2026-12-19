using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private sealed record EvaluationTeam(
        string Status,bool Ready,string[] SourceBlobIds,JsonElement? Review);

    private static async Task<EvaluationTeam> ReadEvaluationTeamAsync(
        EiscDbContext db,RepositoryIdentity identity,string caseId,
        DateTimeOffset now,CancellationToken ct)
    {
        var sources=await ReadStageEvidenceAsync(
            db,identity,caseId,"evaluation_team_plan",now,null,ct);
        if (sources.Length!=1)
            return new(sources.Length==0?"missing_verified_plan":"review_required",
                false,sources,null);

        var json=await db.Database.SqlQuery<string>(
            $"""
            SELECT jsonb_build_object(
                'documentId',t.document_id,'requiredDisciplines',t.required_disciplines,
                'members',t.members,'reviewerId',t.reviewer_id,'finding',t.finding,
                'reviewedAt',t.created_at,
                'currentMembers',NOT EXISTS (
                    SELECT 1 FROM jsonb_each(t.person_bindings) binding
                    WHERE NOT EXISTS (
                        SELECT 1 FROM user_account u
                        JOIN person p ON p.agency_id=u.agency_id AND p.id=u.person_id
                        WHERE u.agency_id=t.agency_id AND u.id=binding.key AND u.person_id=(binding.value->>'personId')
                            AND u.disabled_at IS NULL AND u.argon2_hash IS NOT NULL
                            AND u.totp_secret IS NOT NULL AND 'evaluator'=ANY(u.roles)
                            AND p.verified_identity AND p.kind='staff'
                            AND EXISTS (SELECT 1 FROM assignment a WHERE a.agency_id=t.agency_id
                                AND a.case_id=t.case_id AND a.agency_user_id=u.id AND a.id=(binding.value->>'assignmentId') AND a.role='evaluator'
                                AND a.scope='evaluation' AND a.created_at<={now}
                                AND a."start"<={now} AND (a."end" IS NULL OR a."end">{now}))
                    )
                )
            )::text AS "Value"
            FROM evaluation_team_record t
            JOIN mde_packet_intake p ON p.agency_id=t.agency_id AND p.id=t.document_id
            WHERE t.agency_id={identity.AgencyId} AND t.case_id={caseId}
                AND p.case_id=t.case_id AND p.blob_id={sources[0]}
                AND t.created_at<={now}
            """).SingleOrDefaultAsync(ct);
        if (json is null)
            return new("structured_review_required",false,sources,null);
        using var result=JsonDocument.Parse(json);
        var review=result.RootElement.Clone();
        var current=review.GetProperty("currentMembers").GetBoolean();
        return new(current?"reviewed":"member_review_required",current,sources,review);
    }
}
