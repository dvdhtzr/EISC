using System.Security.Cryptography;
using System.Text.Json;
using EI.Blobs;
using Npgsql;
using NpgsqlTypes;

namespace EI.Ingest;

public sealed partial class PacketDocumentClient
{
    public async Task<string> ReviewIntakeMilestoneAsync(string caseId,string taskId,string eventId,
        string id,int expectedVersion,string originalPath,string inspectionPath,
        Func<string,string,(string Decision,string Finding)> review,CancellationToken ct=default, bool reconciliation=false)
    {
        RequireId(id);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedVersion);
        ArgumentNullException.ThrowIfNull(review);
        async Task<string> ReadTargetAsync() => (await ScalarAsync(reconciliation
            ? "SELECT public.eisc_intake_reconciliation_source(@case_id,@task_id,@event_id)::text"
            : "SELECT public.eisc_intake_review_source(@case_id,@task_id,@event_id)::text",ct,Text("case_id",caseId),Text("task_id",taskId),Text("event_id",eventId))) as string
            ?? throw new InvalidOperationException("Review target unavailable.");
        var target=await ReadTargetAsync();
        using var parsed=JsonDocument.Parse(target);
        var facts=parsed.RootElement.GetProperty("target");
        if (facts.GetProperty("caseId").GetString()!=caseId || facts.GetProperty("taskId").GetString()!=taskId ||
            facts.GetProperty("eventId").GetString()!=eventId)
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
            using var current=JsonDocument.Parse(await ReadTargetAsync());
            if (current.RootElement.GetProperty("targetHash").GetString()!=targetHash)
                throw new InvalidOperationException("Review target changed.");
            var stored=await _store.PutAsync("originals",bytes,media,ct);
            if (stored!=address) throw new InvalidOperationException("Stored original identity changed.");
            var result=await ScalarAsync(reconciliation ? """
                SELECT public.eisc_intake_reconciliation_decide(@case_id,@task_id,@event_id,@id,@expected,
                    @target_hash,@hash,@length,@media,@decision,@finding)
                """ : """
                SELECT public.eisc_intake_review_decide(@case_id,@task_id,@event_id,@id,@expected,
                    @target_hash,@hash,@length,@media,@decision,@finding)
                """,ct,Text("case_id",caseId),Text("task_id",taskId),Text("event_id",eventId),Text("id",id),
                new NpgsqlParameter("expected",NpgsqlDbType.Integer) { Value=expectedVersion },Text("target_hash",targetHash),
                Text("hash",stored.Sha256),new NpgsqlParameter("length",NpgsqlDbType.Bigint) { Value=stored.LengthBytes },Text("media",media),
                Text("decision",decision.Decision),Text("finding",decision.Finding.Trim()));
            if (result is not string retained || retained!=id) throw new InvalidOperationException("Review not confirmed.");
            return retained;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
