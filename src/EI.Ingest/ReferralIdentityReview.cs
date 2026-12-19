using System.Security.Cryptography;
using System.Text.Json;
using EI.Blobs;
using Npgsql;
using NpgsqlTypes;

namespace EI.Ingest;

public sealed record ReferralIdentityDecision(string Decision,string? EiNumber,
    IReadOnlyDictionary<string,string> DistinctPeers,string Finding);

public sealed partial class PacketDocumentClient
{
    public async Task<string> ReviewReferralIdentityAsync(string evidenceId,string id,int expectedVersion,
        string originalPath,string inspectionPath,Func<string,string,ReferralIdentityDecision> review,
        CancellationToken ct=default)
    {
        RequireId(id);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedVersion);
        ArgumentNullException.ThrowIfNull(review);
        async Task<string> TargetAsync() => (await ScalarAsync("""
            SELECT public.eisc_identity_review_source(@evidence)::text
            """,ct,Text("evidence",evidenceId))) as string ?? throw new InvalidOperationException("Referral unavailable.");
        var target=await TargetAsync();
        using var parsed=JsonDocument.Parse(target);
        var facts=parsed.RootElement.GetProperty("target");
        if (facts.GetProperty("evidenceId").GetString()!=evidenceId)
            throw new InvalidDataException("Review target mismatch.");
        var targetHash=parsed.RootElement.GetProperty("targetHash").GetString()!;
        var referral=await _store.FetchVerifiedAsync(new BlobAddress("originals",
            facts.GetProperty("sourceHash").GetString()!,facts.GetProperty("sourceLength").GetInt64()),ct);
        CryptographicOperations.ZeroMemory(referral);
        async Task RecheckAsync()
        {
            using var current=JsonDocument.Parse(await TargetAsync());
            if (current.RootElement.GetProperty("targetHash").GetString()!=targetHash)
                throw new InvalidOperationException("Review target changed.");
        }
        var bytes=await ReadLocalFileAsync(originalPath,ct);
        try
        {
            var media=DetectMedia(bytes);
            var address=LocalBlobStore.Describe("originals",bytes);
            await RecheckAsync();
            await WriteProtectedAsync(inspectionPath,bytes,ct);
            var decision=review(target,address.Sha256);
            if (decision.Decision is not ("verified" or "hold") || decision.Finding.Trim().Length is <12 or >500)
                throw new ArgumentException("Explicit independent review required.");
            var inspected=await ReadLocalFileAsync(inspectionPath,ct);
            try
            {
                if (!bytes.AsSpan().SequenceEqual(inspected)) throw new InvalidDataException("Inspected source bytes changed.");
            }
            finally { CryptographicOperations.ZeroMemory(inspected); }
            await RecheckAsync();
            var stored=await _store.PutAsync("originals",bytes,media,ct);
            if (stored!=address) throw new InvalidOperationException("Stored original identity changed.");
            var result=await ScalarAsync("""
                SELECT public.eisc_identity_review_decide(@evidence,@id,@expected,@target_hash,
                    @hash,@length,@media,@decision,@number,@peers,@finding)
                """,ct,Text("evidence",evidenceId),Text("id",id),
                new NpgsqlParameter("expected",NpgsqlDbType.Integer) { Value=expectedVersion },Text("target_hash",targetHash),
                Text("hash",stored.Sha256),new NpgsqlParameter("length",NpgsqlDbType.Bigint) { Value=stored.LengthBytes },Text("media",media),
                Text("decision",decision.Decision),Text("number",decision.EiNumber),
                new NpgsqlParameter("peers",NpgsqlDbType.Jsonb) { Value=JsonSerializer.Serialize(decision.DistinctPeers) },
                Text("finding",decision.Finding.Trim()));
            if (result is not string retained || retained!=id) throw new InvalidOperationException("Review not confirmed.");
            return retained;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
