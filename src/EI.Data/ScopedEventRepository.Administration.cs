using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record AdministrativeBoundaryCommand(
    string Operation,
    string? CaseId,
    string? BundleSha256,
    bool? RequestedAiEnabled,
    string IdempotencyKey,
    string ExpectedVersion);

public sealed record AdministrativeBoundaryResult(
    string RequestId,
    string Operation,
    string Disposition,
    int StatusCode,
    string? CaseId,
    bool? AuditChainValid,
    bool PacketBuilt,
    bool Released,
    bool CorpusInstalled,
    bool AiEnabled,
    DateTimeOffset KnownAt);

public sealed partial class ScopedEventRepository
{
    public async Task<AdministrativeBoundaryResult>
        EvaluateAdministrativeBoundaryAsync(
            RepositoryIdentity identity,
            AdministrativeBoundaryCommand command,
            CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.IdempotencyKey);

        if (command.IdempotencyKey.Length > 200)
            throw new ArgumentException(
                "Invalid administrative request key.");

        if (command.ExpectedVersion != "0")
            throw new InvalidOperationException(
                "M4 boundary version must be zero.");

        var (role, purpose) = command.Operation switch
        {
            "audit_packet" =>
                ("supervisor", "audit"),

            "corpus_import" or "configure_ai" =>
                ("admin", "administration"),

            _ => throw new ArgumentException(
                "Unknown administrative operation.")
        };

        if (identity.AgencyId != _agencyId ||
            identity.Purpose != purpose ||
            string.IsNullOrWhiteSpace(identity.ActorId))
            throw new UnauthorizedAccessException(
                "Administrative purpose denied.");

        if (command.Operation == "audit_packet")
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(
                command.CaseId);

            if (command.BundleSha256 is not null ||
                command.RequestedAiEnabled is not null)
                throw new ArgumentException(
                    "Unexpected audit request fields.");
        }
        else if (command.Operation == "corpus_import")
        {
            if (command.CaseId is not null ||
                command.RequestedAiEnabled is not null ||
                command.BundleSha256 is not { Length: 64 } hash ||
                hash.Any(c =>
                    !(c is >= '0' and <= '9' ||
                      c is >= 'a' and <= 'f')))
                throw new ArgumentException(
                    "Canonical bundle SHA256 required.");
        }
        else if (command.CaseId is not null ||
                 command.BundleSha256 is not null ||
                 command.RequestedAiEnabled is null)
        {
            throw new ArgumentException(
                "Explicit AI state required.");
        }

        await using var db =
            new EiscDbContext(_options, _agencyId);

        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        var active = await db.UserAccounts
            .AsNoTracking()
            .AnyAsync(u =>
                u.Id == identity.ActorId &&
                u.DisabledAt == null &&
                u.Argon2Hash != null &&
                u.TotpSecret != null &&
                u.Roles.Contains(role), ct);

        if (!active)
            throw new UnauthorizedAccessException(
                "Active privileged account required.");

        if (command.Operation == "audit_packet")
        {
            var assigned = await db.Assignments
                .AsNoTracking()
                .AnyAsync(a =>
                    a.CaseId == command.CaseId &&
                    a.AgencyUserId == identity.ActorId &&
                    a.Role == "supervisor" &&
                    a.Scope == "audit_export" &&
                    a.Start <= now &&
                    (a.End == null || a.End > now), ct);

            if (!assigned)
                throw new UnauthorizedAccessException(
                    "Explicit case audit assignment required.");
        }

        var receiptId = Hash(new
        {
            Contract = "administrative_boundary_v1",
            identity.AgencyId,
            identity.ActorId,
            command.IdempotencyKey
        });

        var requestHash = Hash(new { identity, command });

        var previousHash = await db.Database.SqlQuery<string>(
            $"""
            SELECT request_hash AS "Value"
            FROM administrative_boundary_receipt
            WHERE id = {receiptId}
            """).SingleOrDefaultAsync(ct);

        if (previousHash is not null)
        {
            if (previousHash != requestHash)
                throw new InvalidOperationException(
                    "Conflicting administrative request.");

            var json = await db.Database.SqlQuery<string>(
                $"""
                SELECT result_json::text AS "Value"
                FROM administrative_boundary_receipt
                WHERE id = {receiptId}
                """).SingleAsync(ct);

            var retained = JsonSerializer.Deserialize<
                AdministrativeBoundaryResult>(json)
                ?? throw new InvalidOperationException(
                    "Invalid administrative receipt.");

            AddAudit(
                db, identity,
                "administrative_boundary_replay",
                "administrative_request",
                receiptId, requestHash, now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return retained;
        }

        bool? chainValid = null;
        string disposition;
        int statusCode;

        switch (command.Operation)
        {
            case "audit_packet":
                chainValid = await db.Database
                    .SqlQueryRaw<bool>(
                        """
                        SELECT eisc_verify_audit_chain()
                            AS "Value"
                        """).SingleAsync(ct);

                // No packet content, manifest or release
                // is produced during M4.
                disposition = chainValid == true
                    ? "audit_export_deferred_m7"
                    : "audit_integrity_blocked";

                statusCode = chainValid == true ? 501 : 409;
                break;

            case "corpus_import":
                disposition = "corpus_installation_deferred";
                statusCode = 501;
                break;

            default:
                disposition = command.RequestedAiEnabled == true
                    ? "ai_enablement_blocked_m4"
                    : "ai_disabled_confirmed";

                statusCode =
                    command.RequestedAiEnabled == true
                        ? 409 : 200;
                break;
        }

        var result = new AdministrativeBoundaryResult(
            receiptId,
            command.Operation,
            disposition,
            statusCode,
            command.CaseId,
            chainValid,
            PacketBuilt: false,
            Released: false,
            CorpusInstalled: false,
            AiEnabled: false,
            KnownAt: now);

        var resultJson = JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO administrative_boundary_receipt (
                agency_id,id,actor_id,case_id,
                operation,request_hash,result_json,
                created_by,created_at)
            VALUES (
                {identity.AgencyId},{receiptId},
                {identity.ActorId},
                NULLIF({command.CaseId ?? ""},''),
                {command.Operation},{requestHash},
                CAST({resultJson} AS jsonb),
                {identity.ActorId},{now})
            """, ct);

        // Record the boundary decision, not a release
        // or an import that did not actually occur.
        AddAudit(
            db, identity,
            "administrative_boundary_" + disposition,
            command.CaseId is null ? "agency" : "case",
            command.CaseId ?? identity.AgencyId,
            requestHash, now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return result;
    }
}
