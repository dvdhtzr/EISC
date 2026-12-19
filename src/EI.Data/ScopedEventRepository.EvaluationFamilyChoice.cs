using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private sealed record EvaluationFamilyChoice(
        string Status,bool Ready,string? Choice,string? Finding,
        string? DocumentId,string? ReviewerId,string[] SourceBlobIds);

    private static async Task<EvaluationFamilyChoice> ReadEvaluationFamilyChoiceAsync(
        EiscDbContext db,RepositoryIdentity identity,string caseId,
        DateTimeOffset now,ConditionalPacketItem familyItem,bool consentAccess,
        CancellationToken ct)
    {
        if (!consentAccess)
            return new("restricted",false,null,null,null,null,[]);
        if (familyItem.Status is not "verified")
            return new(familyItem.SourceBlobIds.Length==0 ? "not_required" : "not_recorded",
                familyItem.SourceBlobIds.Length==0,null,null,null,null,familyItem.SourceBlobIds);
        var json=await db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object('choice',c.choice,'finding',c.finding,
                'documentId',c.document_id,'reviewerId',c.reviewer_id,
                'knownAt',c.created_at)::text AS "Value"
            FROM evaluation_family_choice c
            JOIN mde_packet_intake p ON p.agency_id=c.agency_id AND p.id=c.document_id
            WHERE c.agency_id={identity.AgencyId} AND c.case_id={caseId}
              AND p.blob_id=ANY({familyItem.SourceBlobIds})
              AND c.created_at<={now}
            """).SingleOrDefaultAsync(ct);
        if (json is null)
            return new("not_recorded",false,null,null,null,null,familyItem.SourceBlobIds);
        using var doc=JsonDocument.Parse(json);
        var root=doc.RootElement;
        return new("recorded",true,root.GetProperty("choice").GetString(),
            root.GetProperty("finding").GetString(),root.GetProperty("documentId").GetString(),
            root.GetProperty("reviewerId").GetString(),familyItem.SourceBlobIds);
    }
}
