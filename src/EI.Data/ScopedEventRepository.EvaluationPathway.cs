using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private sealed record EvaluationPathway(
        string Status, bool MdeCollectionAllowed,
        EvaluationChecklistItem[] ScreeningItems,
        EvaluationChecklistItem DiagnosedConditionEvidence);

    private static async Task<EvaluationPathway> ReadEvaluationPathwayAsync(
        EiscDbContext db, RepositoryIdentity identity, string caseId,
        DateTimeOffset now, bool consentAccess, CancellationToken ct)
    {
        // Only current document lineage contributes. A pending or subsequently
        // invalidated designation cannot select a pathway, and holds the others. A
        // rejected one does neither, so a document filed by mistake can be cleared.
        var kinds = await db.Database.SqlQuery<string>(
            $"""
            SELECT DISTINCT p.kind AS "Value"
            FROM mde_packet_intake p
            WHERE p.agency_id={identity.AgencyId} AND p.case_id={caseId}
              AND p.created_at<={now}
              AND p.kind IN ('mde_submission_checklist','screening_plan',
                             'screening_report','diagnosed_condition_pathway')
              AND NOT EXISTS (
                  SELECT 1 FROM mde_packet_intake successor
                  WHERE successor.agency_id=p.agency_id
                    AND successor.previous_id=p.id
                    AND successor.created_at<={now})
              AND NOT EXISTS (
                  SELECT 1 FROM mde_packet_review r
                  WHERE r.agency_id=p.agency_id AND r.intake_id=p.id
                    AND r.decision='rejected' AND r.created_at<={now})
            """).ToArrayAsync(ct);

        async Task<EvaluationChecklistItem> Item(
            string id,string label,string kind,bool restricted=false)
        {
            if (restricted && !consentAccess)
                return new(id,label,kind,"restricted",[]);
            var sources=await ReadStageEvidenceAsync(
                db,identity,caseId,kind,now,null,ct);
            return new(id,label,kind,sources.Length switch
            {
                0=>"not_verified",1=>"verified",_=>"review_required"
            },sources.Order(StringComparer.Ordinal).ToArray());
        }

        var screening=new[] {
            await Item("S1","Screening pathway plan","screening_plan"),
            await Item("S2","Signed screening consent","screening_consent",true),
            await Item("S3","Screening report","screening_report")
        };
        var diagnosis=await Item("D1","Diagnosed-condition pathway evidence",
            "diagnosed_condition_pathway");
        var mde=await Item("M1","MDE submission checklist","mde_submission_checklist");
        var hasMde=kinds.Contains("mde_submission_checklist") ||
            mde.SourceBlobIds.Length>0;
        var hasScreening=kinds.Contains("screening_plan") ||
            kinds.Contains("screening_report") ||
            screening[0].SourceBlobIds.Length>0 || screening[2].SourceBlobIds.Length>0;
        var hasDiagnosis=kinds.Contains("diagnosed_condition_pathway") ||
            diagnosis.SourceBlobIds.Length>0;
        var count=(hasMde?1:0)+(hasScreening?1:0)+(hasDiagnosis?1:0);

        var status=count>1 ? "conflicting" :
            hasScreening ? (screening[0].Status=="verified" ? "screening" : "review_required") :
            hasDiagnosis ? (diagnosis.Status=="verified" ? "diagnosed_condition" : "review_required") :
            mde.Status=="verified" ? "mde" :
            hasMde ? "mde_review_required" : "undetermined";

        // Legacy MDE collection can continue while its designation is missing,
        // but alternative or conflicting evidence holds new MDE actions.
        return new(status,!hasScreening && !hasDiagnosis,screening,diagnosis);
    }
}
