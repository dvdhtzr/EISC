using Npgsql;

namespace EI.Ingest;

/// <summary>
/// Offline operator client for R3.6. It records explicit evidence and
/// decisions only; it never creates service, billing, submission, eligibility,
/// or clinical authority.
/// </summary>
public sealed class IfspReviewClient(string connectionString)
{
    private static NpgsqlParameter Text(object value) =>
        new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text, Value = value };

    private static NpgsqlParameter OptionalText(string? value) =>
        Text((object?)value ?? DBNull.Value);

    public async Task<string> RecordAmendmentAsync(
        string actorId, string caseId, string amendmentId,
        string planId, int planVersion, string requestKind,
        string disposition, string reason, string rightsFollowUp,
        string? externalReceiptReference, string? evidenceHash,
        string? successorPlanId, int? successorPlanVersion,
        string requestHash, CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT eisc_record_ifsp_amendment(
                $1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14)
            """, db);
        command.Parameters.AddRange(new NpgsqlParameter[] {
            Text(actorId), Text(caseId), Text(amendmentId), Text(planId),
            new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer, Value = planVersion },
            Text(requestKind), Text(disposition), Text(reason), Text(rightsFollowUp),
            OptionalText(externalReceiptReference), OptionalText(evidenceHash),
            OptionalText(successorPlanId),
            new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer, Value = (object?)successorPlanVersion ?? DBNull.Value },
            Text(requestHash)});
        return (string)(await command.ExecuteScalarAsync(ct)
            ?? throw new InvalidOperationException("Amendment receipt was not returned."));
    }

    public async Task<string> RecordReviewAsync(
        string actorId, string caseId, string reviewId,
        string planId, int planVersion, string reviewKind,
        DateOnly dueOn, string state, string? holdReason,
        string? evidenceHash, string? completedBy, DateTimeOffset? completedAt,
        string requestHash, CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT eisc_record_recurring_review(
                $1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13)
            """, db);
        command.Parameters.AddRange(new NpgsqlParameter[] {
            Text(actorId), Text(caseId), Text(reviewId), Text(planId),
            new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Integer, Value = planVersion },
            Text(reviewKind),
            new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Date, Value = dueOn },
            Text(state), OptionalText(holdReason), OptionalText(evidenceHash),
            OptionalText(completedBy),
            new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.TimestampTz, Value = (object?)completedAt ?? DBNull.Value },
            Text(requestHash)});
        return (string)(await command.ExecuteScalarAsync(ct)
            ?? throw new InvalidOperationException("Review receipt was not returned."));
    }

    public async Task<string> RecordTransitionEvidenceAsync(
        string actorId, string caseId, string evidenceId, string transitionId,
        string kind, string status, string evidenceJson, string requestHash,
        CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT eisc_record_transition_closure_evidence(
                $1,$2,$3,$4,$5,$6,$7::jsonb,$8)
            """, db);
        command.Parameters.AddRange(new NpgsqlParameter[] {
            Text(actorId), Text(caseId), Text(evidenceId), Text(transitionId),
            Text(kind), Text(status), Text(evidenceJson), Text(requestHash)});
        return (string)(await command.ExecuteScalarAsync(ct)
            ?? throw new InvalidOperationException("Transition evidence receipt was not returned."));
    }

    public async Task<string> ReadTransitionReadinessAsync(
        string actorId, string caseId, string transitionId,
        CancellationToken ct = default)
    {
        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var command = new NpgsqlCommand("""
            SELECT eisc_read_transition_readiness($1,$2,$3)::text
            """, db);
        command.Parameters.AddRange(new NpgsqlParameter[] {
            Text(actorId), Text(caseId), Text(transitionId) });
        return (string)(await command.ExecuteScalarAsync(ct)
            ?? throw new InvalidOperationException("Transition readiness projection was not returned."));
    }
}
