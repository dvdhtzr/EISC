using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record EvaluationAssignmentCommand(
    string CaseId,
    string IdempotencyKey,
    int ExpectedVersion);

public sealed record EvaluationAssignmentResult(
    string Id,
    string CaseId,
    int Version,
    string OwnerId,
    string? LegacyTaskId,
    DateOnly PacketDueDate,
    string DeadlineBasis,
    DateTimeOffset KnownAt);

public sealed partial class ScopedEventRepository
{
    private static async Task<EvaluationAssignmentResult?>
        ReadEvaluationAssignmentAsync(
            EiscDbContext db,
            string caseId,
            string? receiptId,
            CancellationToken ct)
    {
        var json = await db.Database.SqlQuery<string>(
            $"""
            SELECT jsonb_build_object(
                'Id',id,
                'CaseId',case_id,
                'Version',version,
                'OwnerId',owner_id,
                'LegacyTaskId',legacy_task_id,
                'PacketDueDate',packet_due_date,
                'DeadlineBasis',deadline_basis,
                'KnownAt',created_at
            )::text AS "Value"
            FROM evaluation_followup_assignment
            WHERE case_id={caseId}
              AND (
                  {receiptId ?? ""}=''
                  OR id={receiptId ?? ""}
              )
            ORDER BY version DESC
            LIMIT 1
            """).SingleOrDefaultAsync(ct);

        return json is null
            ? null
            : JsonSerializer.Deserialize<EvaluationAssignmentResult>(
                json)
              ?? throw new InvalidOperationException(
                  "Invalid evaluation responsibility record.");
    }

    // An evaluator may explicitly accept responsibility only
    // for their own current, independently assigned case.
    // A live owner cannot be displaced by another evaluator.
    public async Task<EvaluationAssignmentResult>
        ClaimEvaluationFollowupAsync(
            RepositoryIdentity identity,
            EvaluationAssignmentCommand command,
            CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.CaseId);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.IdempotencyKey);

        if (command.IdempotencyKey.Length > 200 ||
            command.IdempotencyKey.Any(char.IsControl) ||
            command.ExpectedVersion < 0)
            throw new ArgumentException(
                "Invalid evaluation responsibility request.");

        await using var db = Open(identity,"evaluation");

        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        // InitializeAsync obtains the existing agency history lock.
        var now = await InitializeAsync(db,ct);

        var eligible = await ReadEligibleEvaluationOwnersAsync(
            db,identity.AgencyId,command.CaseId,now,ct);

        if (!eligible.Contains(
                identity.ActorId,StringComparer.Ordinal))
            throw new UnauthorizedAccessException(
                "Current evaluation assignment required.");

        var receiptId = Hash(new
        {
            Operation = "claim_evaluation_followup_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new
        {
            identity,
            command
        });

        var previousHash = await db.Database.SqlQuery<string>(
            $"""
            SELECT request_hash AS "Value"
            FROM evaluation_followup_assignment
            WHERE id={receiptId}
            """).SingleOrDefaultAsync(ct);

        if (previousHash is not null)
        {
            if (previousHash != requestHash)
                throw new InvalidOperationException(
                    "Conflicting responsibility request.");

            var retained = await ReadEvaluationAssignmentAsync(
                db,command.CaseId,receiptId,ct)
                ?? throw new InvalidOperationException(
                    "Responsibility receipt unavailable.");

            AddAudit(
                db,identity,
                "evaluation_assignment_replay",
                "case",command.CaseId,
                requestHash,now);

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
                "Closed case does not accept responsibility.");

        var current = await ReadEvaluationAssignmentAsync(
            db,command.CaseId,null,ct);

        if (command.ExpectedVersion!=(current?.Version ?? 0))
            throw new InvalidOperationException(
                "Responsibility version changed.");

        if (current is not null &&
            eligible.Contains(
                current.OwnerId,StringComparer.Ordinal))
            throw new InvalidOperationException(
                "A current evaluator already owns this work.");

        var evidence = await ReadStageEvidenceAsync(
            db,identity,command.CaseId,
            "signed_health_evidence",now,null,ct);

        if (evidence.Length==1 &&
            (current is null ||
             await ReadEvaluationCompletionAsync(
                db,command.CaseId,null,current.Id,evidence[0],ct)
                is not null))
            throw new InvalidOperationException(
                "No unresolved evaluation responsibility.");

        string? legacyTaskId;
        DateOnly packetDueDate;
        string deadlineBasis;

        if (current is null)
        {
            var legacy = await db.Tasks.AsNoTracking()
                .Where(t =>
                    t.CaseId==command.CaseId &&
                    t.Kind=="obtain_signed_health_evidence" &&
                    t.OwnerId==row.AssignedCoordinatorId &&
                    t.Status=="open")
                .Select(t => t.Id)
                .ToArrayAsync(ct);

            if (legacy.Length>1)
                throw new InvalidOperationException(
                    "Multiple legacy tasks require review.");

            legacyTaskId = legacy.SingleOrDefault();

            var deadline =
                await ReadEvaluationPacketDeadlineAsync(
                    db,row,now,ct)
                ?? throw new InvalidOperationException(
                    "Applicable packet deadline unavailable.");

            packetDueDate = deadline.Due;

            deadlineBasis =
                $"policy:{deadline.PolicyId}:" +
                $"{deadline.PolicyVersion}:" +
                $"anchor:{deadline.Anchor:yyyy-MM-dd}:" +
                $"due:{deadline.Due:yyyy-MM-dd}";
        }
        else
        {
            // A successor retains the original packet clock
            // and the exact historical task reference.
            legacyTaskId = current.LegacyTaskId;
            packetDueDate = current.PacketDueDate;
            deadlineBasis = current.DeadlineBasis;
        }

        var result = new EvaluationAssignmentResult(
            receiptId,
            command.CaseId,
            checked(command.ExpectedVersion+1),
            identity.ActorId,
            legacyTaskId,
            packetDueDate,
            deadlineBasis,
            now);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO evaluation_followup_assignment (
                agency_id,id,case_id,version,owner_id,
                legacy_task_id,packet_due_date,deadline_basis,
                request_hash,created_at
            )
            VALUES (
                {identity.AgencyId},{result.Id},{result.CaseId},
                {result.Version},{result.OwnerId},
                NULLIF({result.LegacyTaskId ?? ""},''),
                {result.PacketDueDate},{result.DeadlineBasis},
                {requestHash},{now}
            )
            """,ct);

        AddAudit(
            db,identity,
            "evaluation_assignment_claim",
            "case",command.CaseId,
            requestHash,now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }
}
