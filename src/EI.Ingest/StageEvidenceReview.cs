using System.Security.Cryptography;
using System.Text.Json;
using EI.Blobs;
using Npgsql;
using NpgsqlTypes;

namespace EI.Ingest;

public sealed record StageEvidenceDecision(string Decision,string Finding,
    DateTimeOffset? OccurredAt=null,DateTimeOffset? EndedAt=null);

public sealed partial class PacketDocumentClient
{
    /// <summary>The evidence and event identity that a verified review registers.</summary>
    public static string StageEvidenceId(string reviewId) => "stage-review-"+reviewId;

    public async Task<string> ReviewStageEvidenceAsync(string caseId,string kind,string? serviceId,
        string id,int expectedVersion,string originalPath,string inspectionPath,
        Func<string,string,StageEvidenceDecision> review,CancellationToken ct=default)
    {
        RequireId(id);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedVersion);
        ArgumentNullException.ThrowIfNull(review);
        NpgsqlParameter Service() => new("service_id",NpgsqlDbType.Text) { Value=(object?)serviceId ?? DBNull.Value };
        static NpgsqlParameter Time(string name,DateTimeOffset? value) =>
            new(name,NpgsqlDbType.TimestampTz) { Value=value is { } time ? time.ToUniversalTime() : DBNull.Value };
        var target=(await ScalarAsync("SELECT public.eisc_stage_evidence_source(@case_id,@kind,@service_id)::text",ct,
            Text("case_id",caseId),Text("kind",kind),Service())) as string
            ?? throw new InvalidOperationException("Review target unavailable.");
        using var parsed=JsonDocument.Parse(target);
        var facts=parsed.RootElement.GetProperty("target");
        if (facts.GetProperty("caseId").GetString()!=caseId || facts.GetProperty("kind").GetString()!=kind ||
            facts.GetProperty("serviceId").GetString()!=serviceId)
            throw new InvalidDataException("Review target mismatch.");
        var targetHash=parsed.RootElement.GetProperty("targetHash").GetString()!;
        var bytes=await ReadLocalFileAsync(originalPath,ct);
        try
        {
            var media=DetectMedia(bytes);
            var address=LocalBlobStore.Describe("originals",bytes);
            await WriteProtectedAsync(inspectionPath,bytes,ct);
            var decision=review(target,address.Sha256);
            if (decision.Decision is not ("verified" or "rejected") || decision.Finding.Trim().Length is <12 or >500)
                throw new ArgumentException("Explicit independent review required.");
            var inspected=await ReadLocalFileAsync(inspectionPath,ct);
            try
            {
                if (!bytes.AsSpan().SequenceEqual(inspected)) throw new InvalidDataException("Inspected source bytes changed.");
            }
            finally { CryptographicOperations.ZeroMemory(inspected); }
            var stored=await _store.PutAsync("originals",bytes,media,ct);
            if (stored!=address) throw new InvalidOperationException("Stored original identity changed.");
            // The database rejects the decision if the target changed during the review.
            var result=await ScalarAsync("""
                SELECT public.eisc_stage_evidence_decide(@case_id,@kind,@service_id,@id,@expected,
                    @target_hash,@hash,@length,@media,@decision,@finding,@occurred,@ended)
                """,ct,Text("case_id",caseId),Text("kind",kind),Service(),Text("id",id),
                new NpgsqlParameter("expected",NpgsqlDbType.Integer) { Value=expectedVersion },Text("target_hash",targetHash),
                Text("hash",stored.Sha256),new NpgsqlParameter("length",NpgsqlDbType.Bigint) { Value=stored.LengthBytes },Text("media",media),
                Text("decision",decision.Decision),Text("finding",decision.Finding.Trim()),
                Time("occurred",decision.OccurredAt),Time("ended",decision.EndedAt));
            if (result is not string retained || retained!=id) throw new InvalidOperationException("Review not confirmed.");
            return retained;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
