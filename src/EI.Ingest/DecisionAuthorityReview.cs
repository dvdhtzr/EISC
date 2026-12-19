using System.Security.Cryptography;
using System.Text.Json;
using EI.Blobs;
using Npgsql;
using NpgsqlTypes;

namespace EI.Ingest;

public sealed record DecisionAuthorityDecision(string Relationship,string Decision,
    DateTimeOffset EffectiveFrom,DateTimeOffset? EffectiveTo,string Finding);

public sealed partial class PacketDocumentClient
{
    public async Task<string> ReviewDecisionAuthorityAsync(string caseId,string personId,string serviceId,
        string purpose,string id,int expectedVersion,string originalPath,string inspectionPath,
        Func<string,string,DecisionAuthorityDecision> review,CancellationToken ct=default)
    {
        RequireId(id);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedVersion);
        ArgumentNullException.ThrowIfNull(review);
        async Task<string> ReadTargetAsync() => (await ScalarAsync("""
            SELECT public.eisc_decision_review_source(@case_id,@person,@service,@purpose)::text
            """,ct,Text("case_id",caseId),Text("person",personId),Text("service",serviceId),Text("purpose",purpose)))
            as string ?? throw new InvalidOperationException("Review target unavailable.");
        var target=await ReadTargetAsync();
        using var parsed=JsonDocument.Parse(target);
        var facts=parsed.RootElement.GetProperty("target");
        if (facts.GetProperty("caseId").GetString()!=caseId || facts.GetProperty("personId").GetString()!=personId ||
            facts.GetProperty("serviceId").GetString()!=serviceId || facts.GetProperty("purpose").GetString()!=purpose)
            throw new InvalidDataException("Review target mismatch.");
        var targetHash=parsed.RootElement.GetProperty("targetHash").GetString()!;
        var bytes=await ReadLocalFileAsync(originalPath,ct);
        try
        {
            var media=DetectMedia(bytes);
            var address=LocalBlobStore.Describe("originals",bytes);
            await WriteProtectedAsync(inspectionPath,bytes,ct);
            var decision=review(target,address.Sha256);
            if (decision.Decision is not ("authorized" or "hold" or "revoked") ||
                decision.Finding.Trim().Length is <12 or >500)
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
            var result=await ScalarAsync("""
                SELECT public.eisc_decision_review_decide(@case_id,@person,@service,@purpose,@id,@expected,
                    @target_hash,@hash,@length,@media,@relationship,@decision,@effective_from,@effective_to,@finding)
                """,ct,Text("case_id",caseId),Text("person",personId),Text("service",serviceId),Text("purpose",purpose),Text("id",id),
                new NpgsqlParameter("expected",NpgsqlDbType.Integer) { Value=expectedVersion },Text("target_hash",targetHash),
                Text("hash",stored.Sha256),new NpgsqlParameter("length",NpgsqlDbType.Bigint) { Value=stored.LengthBytes },Text("media",media),
                Text("relationship",decision.Relationship),Text("decision",decision.Decision),
                new NpgsqlParameter("effective_from",NpgsqlDbType.TimestampTz) { Value=decision.EffectiveFrom.ToUniversalTime() },
                new NpgsqlParameter("effective_to",NpgsqlDbType.TimestampTz) { Value=(object?)decision.EffectiveTo?.ToUniversalTime() ?? DBNull.Value },
                Text("finding",decision.Finding.Trim()));
            if (result is not string retained || retained!=id) throw new InvalidOperationException("Review not confirmed.");
            return retained;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
