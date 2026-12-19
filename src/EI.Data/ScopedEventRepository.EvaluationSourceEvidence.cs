using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private static readonly string[] EvaluationSourceKinds =
        ["family_report", "direct_observation", "measurement", "qualified_interpretation"];

    private sealed record EvaluationSourceReview(
        string SourceKind, string Disposition, string Finding,
        JsonElement Detail, string? ReportDocumentId, string? ReportHash,
        string? ReviewerId, DateTimeOffset? KnownAt);

    private static JsonElement EmptyEvaluationSourceDetail()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private static async Task<EvaluationSourceReview[]> ReadEvaluationSourceEvidenceAsync(
        EiscDbContext db, RepositoryIdentity identity, string caseId,
        DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object(
                'SourceKind',e.source_kind,'Disposition',e.disposition,
                'Finding',e.finding,'Detail',e.detail,
                'ReportDocumentId',e.report_document_id,'ReportHash',e.report_hash,
                'ReviewerId',e.reviewer_id,'KnownAt',e.created_at)::text AS "Value"
            FROM evaluation_source_evidence e
            JOIN mde_packet_intake p ON p.agency_id=e.agency_id AND p.id=e.report_document_id
            JOIN blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
            WHERE e.agency_id={identity.AgencyId} AND e.case_id={caseId}
              AND e.created_at<={now} AND p.kind='mde_report'
              AND b.hash=e.report_hash AND b.superseded_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM mde_packet_intake successor
                WHERE successor.agency_id=p.agency_id AND successor.previous_id=p.id
                  AND successor.created_at<={now})
            ORDER BY e.source_kind
            """).ToListAsync(ct);

        var current = rows.Select(json => JsonSerializer.Deserialize<EvaluationSourceReview>(json)
            ?? throw new InvalidOperationException("Invalid evaluation source evidence."))
            .ToDictionary(x => x.SourceKind, StringComparer.Ordinal);

        var emptyDetail = EmptyEvaluationSourceDetail();

        return EvaluationSourceKinds.Select(kind => current.TryGetValue(kind, out var review)
            ? review
            : new EvaluationSourceReview(kind, "not_assessed", "", emptyDetail, null, null, null, null))
            .ToArray();
    }
}
