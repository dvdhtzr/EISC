using System.Security.Cryptography;
using System.Text.Json;
using EI.Blobs;
using Npgsql;
using NpgsqlTypes;

namespace EI.Ingest;

// A verified decision is an independent human attestation of a source receipt.
// It is not a signature created by EISC or a cryptographic signature validator.
public sealed record PaponeSigningDecision(
    string Decision, string Finding, string? ReceiptNoteHash=null,
    string? SignerId=null, DateTimeOffset? SignedAt=null,
    string? SigningSystem=null, string? ReceiptReference=null,
    string? PolicyId=null, int? PolicyVersion=null);

public sealed partial class PacketDocumentClient
{
    public async Task<string> ReviewPaponeSigningAsync(
        string caseId,string targetEventId,string id,int expectedVersion,
        string originalPath,string inspectionPath,
        Func<string,string,PaponeSigningDecision> review,CancellationToken ct=default)
    {
        RequireId(id);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedVersion);
        ArgumentNullException.ThrowIfNull(review);

        async Task<string> ReadTargetAsync()
        {
            var value=await ScalarAsync("""
                SELECT public.eisc_papone_signing_source(@case_id,@target)::text
                """,ct,Text("case_id",caseId),Text("target",targetEventId));
            return value as string ?? throw new InvalidOperationException("Review target unavailable.");
        }

        var target=await ReadTargetAsync();
        using var document=JsonDocument.Parse(target);
        var root=document.RootElement;
        var facts=root.GetProperty("target");
        if (facts.GetProperty("caseId").GetString()!=caseId ||
            facts.GetProperty("targetEventId").GetString()!=targetEventId)
            throw new InvalidDataException("Review target identity mismatch.");
        var targetHash=root.GetProperty("targetHash").GetString()!;
        var bytes=await ReadLocalFileAsync(originalPath,ct);
        try
        {
            var media=DetectMedia(bytes);
            var address=LocalBlobStore.Describe("originals",bytes);
            await WriteProtectedAsync(inspectionPath,bytes,ct);
            var decision=review(target,address.Sha256);
            if (decision.Decision is not ("verified" or "rejected") ||
                decision.Finding.Trim().Length is < 12 or > 500)
                throw new ArgumentException("Explicit review and finding required.");
            if (decision.Decision=="verified" && decision.ReceiptNoteHash!=targetHash)
                throw new InvalidDataException("Receipt note digest does not match.");
            var inspected=await ReadLocalFileAsync(inspectionPath,ct);
            try
            {
                if (!bytes.AsSpan().SequenceEqual(inspected))
                    throw new InvalidDataException("Inspected source bytes changed.");
            }
            finally { CryptographicOperations.ZeroMemory(inspected); }

            using var current=JsonDocument.Parse(await ReadTargetAsync());
            if (current.RootElement.GetProperty("targetHash").GetString()!=targetHash)
                throw new InvalidOperationException("Review target changed.");
            var stored=await _store.PutAsync("originals",bytes,media,ct);
            if (stored!=address) throw new InvalidDataException("Stored original identity changed.");

            var result=await ScalarAsync("""
                SELECT public.eisc_papone_signing_decide(@case_id,@target,@id,@expected,
                    @target_hash,@hash,@length,@media,@decision,@finding,@receipt_hash,
                    @signer,@signed,@system,@receipt,@policy,@policy_version)
                """,ct,Text("case_id",caseId),Text("target",targetEventId),Text("id",id),
                new NpgsqlParameter("expected",NpgsqlDbType.Integer) { Value=expectedVersion },
                Text("target_hash",targetHash),Text("hash",stored.Sha256),
                new NpgsqlParameter("length",NpgsqlDbType.Bigint) { Value=stored.LengthBytes },
                Text("media",media),Text("decision",decision.Decision),Text("finding",decision.Finding.Trim()),
                Text("receipt_hash",decision.ReceiptNoteHash),Text("signer",decision.SignerId),
                new NpgsqlParameter("signed",NpgsqlDbType.TimestampTz) { Value=(object?)decision.SignedAt?.ToUniversalTime() ?? DBNull.Value },
                Text("system",decision.SigningSystem),Text("receipt",decision.ReceiptReference),
                Text("policy",decision.PolicyId),
                new NpgsqlParameter("policy_version",NpgsqlDbType.Integer) { Value=(object?)decision.PolicyVersion ?? DBNull.Value });
            if (result is not string retained || retained!=id)
                throw new InvalidOperationException("Independent review not confirmed.");
            return retained;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
