using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private sealed record EvaluationAccess(
        string Status,bool Ready,string[] SourceBlobIds,JsonElement? Review);

    private static async Task<EvaluationAccess> ReadEvaluationAccessAsync(
        EiscDbContext db,RepositoryIdentity identity,string caseId,
        DateTimeOffset now,EvaluationTeam team,CancellationToken ct)
    {
        var sources=await ReadStageEvidenceAsync(
            db,identity,caseId,"evaluation_access_plan",now,null,ct);
        if (sources.Length!=1)
            return new(sources.Length==0?"missing_verified_plan":"review_required",false,sources,null);
        var json=await db.Database.SqlQuery<string>(
            $"""
            SELECT jsonb_build_object('documentId',a.document_id,
                'teamDocumentId',a.team_document_id,'reviewerId',a.reviewer_id,
                'reviewedAt',a.created_at,'plan',a.plan,'finding',a.finding)::text AS "Value"
            FROM evaluation_access_record a
            JOIN mde_packet_intake p ON p.agency_id=a.agency_id AND p.id=a.document_id
            WHERE a.agency_id={identity.AgencyId} AND a.case_id={caseId}
                AND p.case_id=a.case_id AND p.blob_id={sources[0]} AND a.created_at<={now}
            """).SingleOrDefaultAsync(ct);
        if (json is null)
            return new("structured_review_required",false,sources,null);
        using var result=JsonDocument.Parse(json);
        var review=result.RootElement.Clone();
        var plan=review.GetProperty("plan");
        string Value(string key)=>plan.GetProperty(key).GetString() ?? "";
        var preferred=Value("preferredLanguage");
        var evaluation=Value("evaluationLanguage");
        var language=preferred.Length>0 && evaluation.Length>0 && Value("languageReference").Length>0;
        var specialist=Value("specialistStatus") is "confirmed" or "not_required";
        var interpreter=Value("interpreterStatus")=="confirmed" ||
            (Value("interpreterStatus")=="not_required" &&
             string.Equals(preferred,evaluation,StringComparison.OrdinalIgnoreCase));
        var feasibility=Value("feasibilityStatus")=="confirmed";
        var teamCurrent=team.Ready && team.Review is JsonElement current &&
            current.GetProperty("documentId").GetString()==review.GetProperty("teamDocumentId").GetString();
        var ready=teamCurrent && language && specialist && interpreter && feasibility;
        return new(ready?"reviewed":!teamCurrent?"team_review_required":"prerequisites_pending",ready,sources,review);
    }
}
