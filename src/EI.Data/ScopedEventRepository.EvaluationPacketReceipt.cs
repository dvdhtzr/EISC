using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed partial class ScopedEventRepository
{
    private sealed record EvaluationPacketReceipt(
        string ReceiptKind, string ReportDocumentId, string TeamDocumentId,
        string ReportHash, string ExternalReceiptReference,
        string ExternalReceiptHash, string ReviewerId, string Finding,
        DateTimeOffset KnownAt);

    private static async Task<EvaluationPacketReceipt?> ReadEvaluationPacketReceiptAsync(
        EiscDbContext db, RepositoryIdentity identity, string caseId,
        DateTimeOffset now, CancellationToken ct)
    {
        var json = await db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object(
                'ReceiptKind',r.receipt_kind,'ReportDocumentId',r.report_document_id,
                'TeamDocumentId',r.team_document_id,'ReportHash',r.report_hash,
                'ExternalReceiptReference',r.external_receipt_reference,
                'ExternalReceiptHash',r.external_receipt_hash,'ReviewerId',r.reviewer_id,
                'Finding',r.finding,'KnownAt',r.created_at)::text AS "Value"
            FROM evaluation_packet_receipt r
            JOIN mde_packet_intake p ON p.agency_id=r.agency_id AND p.id=r.report_document_id
            JOIN blob b ON b.agency_id=p.agency_id AND b.id=p.blob_id
            WHERE r.agency_id={identity.AgencyId} AND r.case_id={caseId}
              AND r.created_at<={now} AND b.hash=r.report_hash AND b.superseded_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM mde_packet_intake successor
                WHERE successor.agency_id=p.agency_id AND successor.previous_id=p.id
                  AND successor.created_at<={now})
            ORDER BY r.created_at DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

        return json is null
            ? null
            : JsonSerializer.Deserialize<EvaluationPacketReceipt>(json)
                ?? throw new InvalidOperationException("Invalid evaluation packet receipt.");
    }
}
