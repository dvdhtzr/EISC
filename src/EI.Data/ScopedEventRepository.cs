using System.Text.Json;
using EI.Data.Records;
using EI.Domain;
using EI.Shared;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Data;

// This identity must originate from a trusted authentication
// boundary. It is not a client-supplied authorization token.
public sealed record RepositoryIdentity(
    string AgencyId,
    string ActorId,
    string Purpose);

public sealed record AppendEventRequest(
    string CaseId,
    string Kind,
    string? ParticipantId,
    string Channel,
    DateTimeOffset? Start,
    DateTimeOffset? End,
    ConfirmedFact[] Facts,
    string? SourceBlobId,
    DateTimeOffset BusinessEffectiveAt,
    string? PreviousEventId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition =
        System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    PaponeContent? Papone = null);

public sealed record EventWriteResult(
    CaseEvent Event,
    bool Replayed);

// The coordinator explicitly records the deadline and the
// confirmed fact containing the commitment.
// No free-text inference establishes an authoritative date.
public sealed record FollowupCommitment(
    string FactId,
    DateTimeOffset DueAt);

public sealed record EventFollowupResult(
    CaseEvent Event,
    string DerivedTaskId,
    bool Replayed);

public sealed partial class ScopedEventRepository
{
    private readonly DbContextOptions<EiscDbContext> _options;
    private readonly string _agencyId;

    public ScopedEventRepository(
        string connectionString,
        string agencyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agencyId);

        var settings = new NpgsqlConnectionStringBuilder(
            connectionString);

        // Only the internal Compose database and explicit
        // loopback test endpoints are supported.
        if (settings.Host is not (
            "db" or "localhost" or "127.0.0.1"))
            throw new ArgumentException(
                "Only the local EISC database is permitted.",
                nameof(connectionString));

        settings.IncludeErrorDetail = false;
        settings.Enlist = false;
        settings.NoResetOnClose = false;

        _agencyId = agencyId;

        _options =
            new DbContextOptionsBuilder<EiscDbContext>()
                .UseNpgsql(settings.ConnectionString)
                .Options;
    }

    private EiscDbContext Open(RepositoryIdentity identity, string requiredPurpose = "coordination")
    {
        ArgumentNullException.ThrowIfNull(identity);

        if (!StringComparer.Ordinal.Equals(
                identity.AgencyId, _agencyId) ||
            identity.Purpose != requiredPurpose ||
            string.IsNullOrWhiteSpace(identity.ActorId))
            throw new UnauthorizedAccessException(
                "Repository access denied.");

        return new EiscDbContext(_options, _agencyId);
    }

    private async Task<DateTimeOffset> InitializeAsync(
        EiscDbContext db,
        CancellationToken ct)
    {
        // Verify that the connection is not using the migration
        // owner, a superuser or a BYPASSRLS principal.
        var permitted = await db.Database.SqlQueryRaw<bool>(
            """
            SELECT (
                NOT r.rolsuper
                AND NOT r.rolbypassrls
                AND NOT r.rolcreaterole
                AND NOT r.rolcreatedb
                AND pg_has_role(
                    current_user, 'eisc_runtime', 'MEMBER')
                AND NOT EXISTS (
                    SELECT 1
                    FROM pg_class c
                    JOIN pg_namespace n
                        ON n.oid = c.relnamespace
                    WHERE n.nspname = 'public'
                      AND c.relname IN (
                          'agency','person','case','event',
                          'audit_event','event_request','task','task_close_receipt','plan','consent','case_document_evidence','case_document_receipt','case_stage_evidence','mde_packet_intake','mde_packet_review','service','policy_rule','staffing_action','stage_task_request','assignment','referral_admission_evidence','referral_admission_receipt','review_transition_action','authorization','authorization_change_approval','authorization_change_receipt','case_completion_action','workflow_job','workflow_attempt','workflow_result','administrative_boundary_receipt','browser_mutation_pending','emergency_access_grant','evaluation_followup_assignment','evaluation_followup_completion','mde_packet_applicability','staffing_preference','staffing_delivery_report','staffing_timing_report','staffing_report_review','monthly_monitoring','staffing_outreach','papone_signing_review','referral_identity_review','decision_authority_review','referral_exception_report','referral_exception_review','coordinator_temporary_coverage','coordinator_temporary_coverage_revocation','coordinator_delegated_work','coordinator_delegated_work_handoff','coordinator_delegated_followup','coordinator_delegated_followup_reconciliation','coordinator_permanent_reassignment','evaluation_packet_receipt','transition_closure_evidence')
                      AND pg_has_role(
                          current_user, c.relowner, 'MEMBER')
                )
            ) AS "Value"
            FROM pg_roles r
            WHERE r.rolname = current_user
            """).SingleAsync(ct);

        if (!permitted)
            throw new UnauthorizedAccessException(
                "Database principal is not a runtime principal.");

        var domainTableOwnedByRuntime = await db.Database.SqlQueryRaw<bool>(
            "SELECT NOT EXISTS (" +
            "SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace " +
            "WHERE n.nspname='public' AND c.relname IN ('evaluation_domain_evidence','evaluation_source_evidence','evaluation_team_conclusion','ifsp_amendment','recurring_review','transition_closure_evidence','audit_export_receipt') " +
            "AND pg_has_role(current_user,c.relowner,'MEMBER')) AS \"Value\"")
            .SingleAsync(ct);

        if (!domainTableOwnedByRuntime)
            throw new UnauthorizedAccessException(
                "Database principal is not a runtime principal.");

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT set_config('eisc.agency_id', {_agencyId}, true)",
            ct);

        // Reads and appends share the same agency history lock.
        // This prevents a read from observing a partial correction.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"eisc:history:" + _agencyId}, 0))",
            ct);

        return await db.Database.SqlQueryRaw<DateTimeOffset>(
            """SELECT clock_timestamp() AS "Value" """)
            .SingleAsync(ct);
    }

    private static async Task AuthorizeAsync(
        EiscDbContext db,
        RepositoryIdentity identity,
        string caseId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);

        // M2 deliberately grants only the coordinator event scope.
        // Other role/record combinations require explicit policies.
        var account = await db.UserAccounts
            .AsNoTracking()
            .AnyAsync(x =>
                x.Id == identity.ActorId &&
                x.DisabledAt == null &&
                x.Argon2Hash != null &&
                x.TotpSecret != null &&
                x.Roles.Contains("coordinator"), ct);

        var assigned = await db.Assignments
            .AsNoTracking()
            .AnyAsync(x =>
                x.CaseId == caseId &&
                x.AgencyUserId == identity.ActorId &&
                x.Role == "coordinator" &&
                x.Scope == "events" &&
                x.Start <= now &&
                (x.End == null || x.End > now), ct);

        if (!account || !assigned)
            throw new UnauthorizedAccessException(
                "Case event access denied.");
    }

    private static string Hash<T>(T value) =>
        ContentHash.Sha256(
            JsonSerializer.SerializeToUtf8Bytes(value));

    private static void AddAudit(
        EiscDbContext db,
        RepositoryIdentity identity,
        string action,
        string targetKind,
        string targetId,
        string requestHash,
        DateTimeOffset now)
    {
        db.AuditEvents.Add(new AuditEventRow
        {
            AgencyId = identity.AgencyId,
            Id = Guid.NewGuid().ToString("N"),
            ActorId = identity.ActorId,
            Purpose = identity.Purpose,
            Action = action,
            TargetKind = targetKind,
            TargetId = targetId,
            RequestHash = requestHash,
            At = now,
            CreatedBy = identity.ActorId,
            CreatedAt = now
        });
    }

    public async Task<IReadOnlyList<CaseEvent>> ReadAsOfAsync(
        RepositoryIdentity identity,
        string caseId,
        DateTimeOffset asOf,
        CancellationToken ct = default)
    {
        await using var db = Open(identity);
        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        await AuthorizeAsync(db, identity, caseId, now, ct);

        asOf = asOf.ToUniversalTime();

        if (asOf > now)
            throw new ArgumentOutOfRangeException(nameof(asOf));

        var rows = await db.Events
            .FromSqlInterpolated(
                $"SELECT * FROM effective_as_of({caseId}, {asOf})")
            .AsNoTracking()
            .OrderBy(x => x.BtEffectiveAt)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);

        if (!await HasDocumentScopeAsync(db,identity,caseId,"intake",now,ct))
            rows.RemoveAll(IsReferralExceptionSource);

        AddAudit(db, identity, "read_as_of", "case",
            caseId, Hash(new { caseId, asOf }), now);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return Array.AsReadOnly(
            rows.Select(EventMapping.ToDomain).ToArray());
    }

    // Preserve the accepted M2 request and receipt contract.
    public Task<EventWriteResult> AppendAsync(
        RepositoryIdentity identity,
        AppendEventRequest request,
        string idempotencyKey,
        string expectedPreviousVersion,
        CancellationToken ct = default) =>
        AppendCoreAsync(
            identity, request, idempotencyKey,
            expectedPreviousVersion, null, ct);

    private static string FollowupTaskId(string eventId) =>
        "followup-" + eventId;

    public async Task<EventFollowupResult> AppendWithFollowupAsync(
        RepositoryIdentity identity,
        AppendEventRequest request,
        FollowupCommitment followup,
        string idempotencyKey,
        string expectedPreviousVersion,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(followup);

        var result = await AppendCoreAsync(
            identity, request, idempotencyKey,
            expectedPreviousVersion, followup, ct);

        return new EventFollowupResult(
            result.Event,
            FollowupTaskId(result.Event.Id),
            result.Replayed);
    }

    private async Task<EventWriteResult> AppendCoreAsync(
        RepositoryIdentity identity,
        AppendEventRequest request,
        string idempotencyKey,
        string expectedPreviousVersion,
        FollowupCommitment? followup,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Facts);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(
            expectedPreviousVersion);

        if (idempotencyKey.Length > 200)
            throw new ArgumentException(
                "Idempotency key is too long.",
                nameof(idempotencyKey));

        // Freeze the input before hashing and persistence.
        request = request with
        {
            Facts = request.Facts.ToArray()
        };

        if (followup is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(
                followup.FactId);

            var eligibleFollowupSource =
                request.Kind == "service_coordination" ||
                (request.Kind == "staffing_call" &&
                    request.Channel == "live_phone") ||
                (request.Kind == "voicemail" &&
                    request.Channel == "voicemail") ||
                (request.Kind == "contact_attempt" &&
                    request.Channel == "phone_attempt");

            if (!eligibleFollowupSource ||
                request.PreviousEventId is not null)
                throw new ArgumentException(
                    "A new coordination contact or attempt is required.");

            if (followup.DueAt <
                (request.End ?? request.BusinessEffectiveAt))
                throw new ArgumentException(
                    "Follow-up cannot precede the commitment.");

            if (!request.Facts.Any(fact =>
                    fact is not null &&
                    fact.Id == followup.FactId &&
                    (fact.AttributedTo == "osc" ||
                     fact.AttributedTo == identity.ActorId)))
                throw new ArgumentException(
                    "A confirmed coordinator commitment is required.");

            followup = followup with
            {
                DueAt = followup.DueAt.ToUniversalTime()
            };
        }

        await using var db = Open(identity);
        await using var tx =
            await db.Database.BeginTransactionAsync(ct);

        var now = await InitializeAsync(db, ct);

        await AuthorizeAsync(
            db, identity, request.CaseId, now, ct);
        await ValidateIntakeReportAsync(db, identity, request, now, ct);
        await ValidateReferralExceptionSourceAsync(db,identity,request,followup,now,ct);

        var receiptId = Hash(new
        {
            identity.AgencyId,
            identity.ActorId,
            idempotencyKey
        });

        // Keep historical append-only receipts compatible.
        // The new operation binds the structured commitment.
        var requestHash = followup is null
            ? Hash(new
            {
                identity,
                request,
                expectedPreviousVersion
            })
            : Hash(new
            {
                identity,
                request,
                expectedPreviousVersion,
                followup
            });

        var existing = await db.EventRequests
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Id == receiptId, ct);

        if (existing is not null)
        {
            if (existing.RequestHash != requestHash ||
                existing.CaseId != request.CaseId)
                throw new InvalidOperationException(
                    "Conflicting idempotency-key reuse.");

            var previousResult = await db.Events
                .AsNoTracking()
                .SingleAsync(
                    x => x.Id == existing.ResultEventId, ct);

            if (followup is not null)
            {
                var taskId = FollowupTaskId(previousResult.Id);

                var retainedTask = await db.Tasks.AnyAsync(
                    x => x.Id == taskId &&
                         x.CaseId == request.CaseId &&
                         x.OwnerId == identity.ActorId, ct);

                if (!retainedTask)
                    throw new InvalidOperationException(
                        "Committed follow-up task is missing.");
            }

            AddAudit(db, identity, "idempotent_replay", "event",
                previousResult.Id, requestHash, now);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            return new EventWriteResult(
                EventMapping.ToDomain(previousResult), true);
        }

        if (expectedPreviousVersion !=
            (request.PreviousEventId ?? "new"))
            throw new InvalidOperationException(
                "Expected event version does not match.");

        RejectUnlinkedIntervalCorrection(request);
        PaponeNote? priorNote = null;
        if (request.PreviousEventId is { } predecessor)
        {
            var previous = await db.Events.AsNoTracking().SingleOrDefaultAsync(
                x => x.Id == predecessor && x.CaseId == request.CaseId, ct);

            var alreadyCorrected = await db.Events.AnyAsync(
                x => x.PrevEventId == predecessor &&
                     x.CaseId == request.CaseId, ct);

            if (previous is null)
                throw new InvalidOperationException(
                    "The predecessor is not the current version.");

            if (alreadyCorrected)
                throw new OperationConflictException(
                    "contact_already_corrected",
                    "The predecessor is not the current version.");

            priorNote = EventMapping.ToDomain(previous).Papone;
            if (priorNote is not null || request.Papone is not null)
                RequirePaponeCorrection(request, EventMapping.ToDomain(previous), identity);
        }

        if (request.SourceBlobId is { } blobId)
        {
            // Blob ownership alone does not authorize linking
            // a document to a case. Until case-scoped source
            // associations are qualified, only existing sources
            // already bound to this case may be reused.
            var bound = await db.Events.AnyAsync(
                x => x.CaseId == request.CaseId &&
                     x.SourceBlobId == blobId, ct);

            var currentBlob = await db.Blobs.AnyAsync(
                x => x.Id == blobId &&
                     x.SupersededAt == null, ct);

            if (!bound || !currentBlob)
                throw new UnauthorizedAccessException(
                    "Source is not authorized for this case.");
        }

        if (request.PreviousEventId is null &&
            await db.Cases.AnyAsync(
                c => c.Id == request.CaseId &&
                     c.Status == "closed",
                ct))
            throw new OperationConflictException(
                "case_closed",
                "Closed case does not accept new operational events.");

        var note = request.Papone is null ? null :
            await BuildPaponeAsync(db, identity, request, followup, priorNote, now, ct);

        var domain = new CaseEvent(
            Guid.NewGuid().ToString("N"),
            request.CaseId,
            request.Kind,
            identity.ActorId,
            request.ParticipantId,
            request.Channel,
            request.Start,
            request.End,
            request.Facts,
            request.SourceBlobId,
            request.BusinessEffectiveAt,
            now,
            request.PreviousEventId,
            new RecordStamp(
                identity.AgencyId, now, identity.ActorId), note);

        var row = EventMapping.ToRow(domain);

        db.Events.Add(row);

        await db.SaveChangesAsync(ct);

        // The database trigger assigns authoritative known time.
        var persisted = await db.Events
            .AsNoTracking()
            .SingleAsync(x => x.Id == row.Id, ct);

        db.EventRequests.Add(new EventRequestRow
        {
            AgencyId = identity.AgencyId,
            Id = receiptId,
            ActorId = identity.ActorId,
            CaseId = request.CaseId,
            RequestHash = requestHash,
            ResultEventId = persisted.Id,
            CreatedBy = identity.ActorId,
            CreatedAt = persisted.StKnownAt
        });

        AddAudit(
            db, identity,
            request.PreviousEventId == null ? "append" : "correct",
            "event", persisted.Id, requestHash,
            persisted.StKnownAt);

        if (followup is not null)
        {
            var taskId = FollowupTaskId(persisted.Id);

            db.Tasks.Add(new TaskRow
            {
                AgencyId = identity.AgencyId,
                Id = taskId,
                CaseId = request.CaseId,
                Kind = "coordinator_followup",
                OwnerId = identity.ActorId,
                DueAt = followup.DueAt,
                DeadlineBasis =
                    "event_commitment:" +
                    persisted.Id + ":" + followup.FactId,
                Status = "open",
                CreatedBy = identity.ActorId,
                CreatedAt = persisted.StKnownAt
            });

            AddAudit(
                db, identity,
                "derive_followup_task", "task",
                taskId, requestHash,
                persisted.StKnownAt);
        }

        // Event, derived task, audit and receipt commit together.
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new EventWriteResult(
            EventMapping.ToDomain(persisted), false);
    }
}
