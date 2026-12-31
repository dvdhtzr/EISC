using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private sealed record EvaluationConclusion(
        string? Outcome, string Disposition, string Finding, string ReportDocumentId,
        string TeamDocumentId, string ReportHash, string ReviewerId,
        DateTimeOffset KnownAt);

    private static async Task<EvaluationConclusion?> ReadEvaluationConclusionAsync(
        EiscDbContext db, RepositoryIdentity identity, string caseId,
        DateTimeOffset now, CancellationToken ct)
    {
        var json = await db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object(
                'Outcome',c.outcome,'Disposition',c.disposition,'Finding',c.finding,
                'ReportDocumentId',c.report_document_id,'TeamDocumentId',c.team_document_id,
                'ReportHash',c.report_hash,'ReviewerId',c.reviewer_id,
                'KnownAt',c.created_at)::text AS "Value"
            FROM evaluation_team_conclusion c
            JOIN mde_packet_intake p ON p.agency_id=c.agency_id AND p.id=c.report_document_id
            JOIN blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
            WHERE c.agency_id={identity.AgencyId} AND c.case_id={caseId}
              AND c.created_at<={now} AND b.hash=c.report_hash AND b.superseded_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM mde_packet_intake successor
                WHERE successor.agency_id=p.agency_id AND successor.previous_id=p.id
                  AND successor.created_at<={now})
            ORDER BY c.created_at DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

        return json is null
            ? null
            : JsonSerializer.Deserialize<EvaluationConclusion>(json)
                ?? throw new InvalidOperationException("Invalid evaluation conclusion.");
    }
}
