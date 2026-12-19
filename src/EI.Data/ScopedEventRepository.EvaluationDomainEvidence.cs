using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private static readonly string[] EvaluationDomains =
        ["physical", "cognitive", "communication", "social-emotional", "adaptive"];

    private sealed record EvaluationDomainReview(
        string Domain, string Disposition, string? Finding,
        string? ReportDocumentId, string? ReportHash, string? ReviewerId,
        DateTimeOffset? KnownAt);

    private static async Task<EvaluationDomainReview[]> ReadEvaluationDomainEvidenceAsync(
        EiscDbContext db, RepositoryIdentity identity, string caseId,
        DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object(
                'Domain',e.domain,'Disposition',e.disposition,
                'Finding',e.finding,'ReportDocumentId',e.report_document_id,
                'ReportHash',e.report_hash,'ReviewerId',e.reviewer_id,
                'KnownAt',e.created_at)::text AS "Value"
            FROM evaluation_domain_evidence e
            JOIN mde_packet_intake p ON p.agency_id=e.agency_id AND p.id=e.report_document_id
            JOIN blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
            WHERE e.agency_id={identity.AgencyId} AND e.case_id={caseId}
              AND e.created_at<={now} AND p.kind='mde_report'
              AND b.hash=e.report_hash AND b.superseded_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM mde_packet_intake successor
                WHERE successor.agency_id=p.agency_id AND successor.previous_id=p.id
                  AND successor.created_at<={now})
            ORDER BY e.domain
            """).ToListAsync(ct);

        var current = rows.Select(json => JsonSerializer.Deserialize<EvaluationDomainReview>(json)
            ?? throw new InvalidOperationException("Invalid evaluation domain evidence.")).ToDictionary(
                x => x.Domain, StringComparer.Ordinal);

        return EvaluationDomains.Select(domain => current.TryGetValue(domain, out var review)
            ? review
            : new EvaluationDomainReview(domain, "not_assessed", null, null, null, null, null)).ToArray();
    }
}
