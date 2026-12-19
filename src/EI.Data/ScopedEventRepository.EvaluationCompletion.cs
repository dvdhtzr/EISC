using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record EvaluationCompletionCommand(
    string CaseId,
    string IdempotencyKey,
    int ExpectedVersion,
    string SourceBlobId);

public sealed record EvaluationCompletionResult(
    string Id,
    string CaseId,
    string AssignmentId,
    int AssignmentVersion,
    string OwnerId,
    string SourceBlobId,
    DateTimeOffset KnownAt);

public sealed partial class ScopedEventRepository
{
    private static async Task<EvaluationCompletionResult?>
        ReadEvaluationCompletionAsync(
            EiscDbContext db,
            string caseId,
            string? receiptId,
            string? assignmentId,
            string? sourceBlobId,
            CancellationToken ct)
    {
        var json = await db.Database.SqlQuery<string>(
            $"""
            SELECT jsonb_build_object(
                'Id',c.id,
                'CaseId',a.case_id,
                'AssignmentId',a.id,
                'AssignmentVersion',a.version,
                'OwnerId',a.owner_id,
                'SourceBlobId',c.source_blob_id,
                'KnownAt',c.created_at
            )::text AS "Value"
            FROM evaluation_followup_completion c
            JOIN evaluation_followup_assignment a
              ON a.agency_id=c.agency_id
             AND a.id=c.assignment_id
            WHERE a.case_id={caseId}
              AND (
                  ({receiptId ?? ""}<>'' AND c.id={receiptId ?? ""})
                  OR
                  ({receiptId ?? ""}=''
                   AND c.assignment_id={assignmentId ?? ""}
                   AND c.source_blob_id={sourceBlobId ?? ""})
              )
            """).SingleOrDefaultAsync(ct);

        return json is null
            ? null
            : JsonSerializer.Deserialize<EvaluationCompletionResult>(json)
              ?? throw new InvalidOperationException(
                  "Invalid evaluation completion record.");
    }

    public async Task<EvaluationCompletionResult>
        CompleteEvaluationFollowupAsync(
            RepositoryIdentity identity,
            EvaluationCompletionCommand command,
            CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.CaseId);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.IdempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.SourceBlobId);

        if (command.ExpectedVersion<1 ||
            command.IdempotencyKey.Length>200 ||
            command.SourceBlobId.Length>200 ||
            command.IdempotencyKey.Any(char.IsControl) ||
            command.SourceBlobId.Any(char.IsControl))
            throw new ArgumentException(
                "Invalid evaluation completion request.");

        await using var db = Open(identity,"evaluation");
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db,ct);

        var eligible = await ReadEligibleEvaluationOwnersAsync(
            db,identity.AgencyId,command.CaseId,now,ct);

        if (!eligible.Contains(identity.ActorId,StringComparer.Ordinal))
            throw new UnauthorizedAccessException(
                "Current evaluation assignment required.");

        var receiptId = Hash(new
        {
            Operation = "complete_evaluation_followup_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new { identity,command });

        var previousHash = await db.Database.SqlQuery<string>(
            $"""
            SELECT request_hash AS "Value"
            FROM evaluation_followup_completion
            WHERE id={receiptId}
            """).SingleOrDefaultAsync(ct);

        if (previousHash is not null)
        {
            if (previousHash!=requestHash)
                throw new InvalidOperationException(
                    "Conflicting completion request.");

            var retained = await ReadEvaluationCompletionAsync(
                db,command.CaseId,receiptId,null,null,ct)
                ?? throw new InvalidOperationException(
                    "Completion receipt unavailable.");

            AddAudit(db,identity,"evaluation_completion_replay",
                "case",command.CaseId,requestHash,now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return retained;
        }

        var pathway = await ReadEvaluationPathwayAsync(
            db,identity,command.CaseId,now,false,ct);
        if (!pathway.MdeCollectionAllowed)
            throw new InvalidOperationException(
                "Evaluation pathway requires review before MDE follow-up.");

        var row = await db.Cases.AsNoTracking()
            .SingleAsync(c => c.Id==command.CaseId,ct);

        if (row.Status!="open")
            throw new InvalidOperationException(
                "Closed case does not accept completion.");

        var responsibility = await ReadEvaluationAssignmentAsync(
            db,command.CaseId,null,ct)
            ?? throw new InvalidOperationException(
                "Evaluation responsibility required.");

        if (responsibility.OwnerId!=identity.ActorId)
            throw new UnauthorizedAccessException(
                "Current responsible evaluator required.");

        if (responsibility.Version!=command.ExpectedVersion)
            throw new InvalidOperationException(
                "Responsibility version changed.");

        var evidence = await ReadStageEvidenceAsync(
            db,identity,command.CaseId,
            "signed_health_evidence",now,null,ct);

        if (evidence.Length!=1 || evidence[0]!=command.SourceBlobId)
            throw new InvalidOperationException(
                "Exact independently verified health source required.");

        if (await ReadEvaluationCompletionAsync(
                db,command.CaseId,null,
                responsibility.Id,command.SourceBlobId,ct) is not null)
            throw new InvalidOperationException(
                "This responsibility and source are already completed.");

        var result = new EvaluationCompletionResult(
            receiptId,command.CaseId,responsibility.Id,
            responsibility.Version,identity.ActorId,
            command.SourceBlobId,now);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO evaluation_followup_completion(
                agency_id,id,assignment_id,source_blob_id,
                request_hash,created_at)
            VALUES(
                {identity.AgencyId},{result.Id},
                {result.AssignmentId},{result.SourceBlobId},
                {requestHash},{now})
            """,ct);

        AddAudit(db,identity,"evaluation_followup_completed",
            "case",command.CaseId,requestHash,now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }
}
