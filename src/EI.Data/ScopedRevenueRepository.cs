using System.Security.Cryptography;
using System.Text.Json;
using EI.Data.Records;
using EI.Domain;
using EI.Rules;
using EI.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace EI.Data;

// No caller-provided financial amounts, calculated lines,
// signature-verification flags, or eligibility assertions.
public sealed record RevenueCommand(
    string CaseId,
    string ServiceId,
    string LineId,
    string Operation,
    int ExpectedRevision,
    string IdempotencyKey,
    DateOnly? ServiceDate = null,
    string? PolicyId = null,
    int PolicyVersion = 0,
    string? RateId = null,
    int RateVersion = 0,
    string? EvidenceId = null,
    string? ApprovalId = null,
    string? NewLineId = null,
    string? Reason = null);

public sealed record RevenueView(
    string LineId,
    string CaseId,
    string ServiceId,
    int Revision,
    string State,
    DateOnly ServiceDate,
    decimal ComputedMinutes,
    decimal CountedMinutes,
    int? Units,
    decimal? Amount,
    int TraceCount,
    string[] HoldReasons,
    string? SubmissionId,
    decimal? SubmittedAmount,
    decimal PaidAmount,
    int PaymentCount,
    int? RemainingUnits,
    string? PreviousLineId,
    decimal? CorrectedAmount,
    decimal? CorrectionDifference,
    decimal? OriginalPaidAmount,
    decimal? PaidDifference);

public sealed record RevenueResult(
    RevenueView Line,
    string Outcome,
    string? Reason = null,
    bool Replayed = false);

public sealed partial class ScopedRevenueRepository
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly DbContextOptions<EiscDbContext> _options;
    private readonly string _agencyId;

    public ScopedRevenueRepository(
        string connectionString,
        string agencyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agencyId);

        var settings =
            new NpgsqlConnectionStringBuilder(connectionString);

        if (settings.Host is not (
            "db" or "localhost" or "127.0.0.1"))
            throw new ArgumentException(
                "Only the local EISC database is permitted.");

        settings.IncludeErrorDetail = false;
        settings.Enlist = false;
        settings.NoResetOnClose = false;

        _agencyId = agencyId;

        _options =
            new DbContextOptionsBuilder<EiscDbContext>()
                .UseNpgsql(settings.ConnectionString)
                .Options;
    }

    private sealed record Evidence(
        string Id,
        string Kind,
        string? EventId,
        string BlobId,
        JsonElement Payload,
        DateTimeOffset EffectiveAt,
        DateTimeOffset CreatedAt);

    // Explicit serialization contract for frozen rule inputs.
    // Domain objects are reconstructed through their constructors.
    private sealed record Frozen(
        AgencyRow Agency,
        CaseRow Case,
        ServiceRow Service,
        AuthorizationRow Authorization,
        PolicyRuleRow Policy,
        PolicyRuleRow Rate,
        EventRow[] Events,
        VerifiedIntervalEvidence[] Verification,
        BillingAllocation[] Allocations,
        BillingDuplicateResolution[] Duplicates,
        DateOnly Day,
        DateTimeOffset At,
        string Actor)
    {
        public BillingDayCalculation Calculate()
        {
            var agency = new Agency(
                Agency.Id,
                Agency.Name,
                Agency.IanaTz,
                Stamp(Agency));

            var c = new CaseRecord(
                Case.Id,
                Case.ChildId,
                Case.EiNumber,
                Case.ReferralDate,
                Case.AssignedCoordinatorId,
                Case.Status,
                Stamp(Case));

            return BillingCalculationRules.Calculate(
                agency,
                new CaseSnapshot(
                    c,
                    Events.Select(EventMapping.ToDomain)),
                Day,
                At,
                ToPolicy(Policy),
                ToPolicy(Rate),
                Verification,
                Allocations,
                Duplicates,
                Service.Discipline,
                Service.Discipline + "_billing",
                Service.Discipline + "_rate");
        }

        public RevenueLine Create(string id)
        {
            var service = new ServiceRecord(
                Service.Id,
                Service.PlanId,
                Service.Discipline,
                Service.Frequency,
                Service.DurationMinutes,
                Service.Mode,
                Service.Location,
                Service.AuthorizationId!,
                Stamp(Service));

            return RevenueLine.Create(
                id,
                Calculate(),
                new RevenueServiceBinding(
                    Case.Id,
                    service,
                    Authorization.Version),
                ToAuthorization(Authorization),
                new RecordStamp(
                    Agency.Id,
                    At,
                    Actor));
        }
    }

    // Each persisted revision has the exact executable input.
    // History is replayed through the deterministic rules.
    private sealed record Step(
        string Operation,
        DateTimeOffset At,
        Frozen? Snapshot = null,
        RevenueEligibility? Eligibility = null,
        RevenueSubmissionRequest? Submission = null,
        RevenuePaymentRequest? Payment = null,
        SignedBillingCorrection? Correction = null,
        string? ParentLineId = null,
        int ParentRevision = 0,
        string? Reason = null,
        string? Actor = null,
        RevenueTransferRequest? Transfer = null,
        RevenueReversalRequest? Reversal = null,
        RevenueResolution? Resolution = null);

    private sealed record StoredRevision(
        int Revision,
        string State,
        string Input,
        string Result);

    private sealed record StoredReceipt(
        string CaseId,
        string ServiceId,
        string Hash,
        string Result);

    private sealed record GroupMember(
        string EventId,
        string ChildId,
        string AuthorId,
        DateTimeOffset Start,
        DateTimeOffset End,
        string BlobId,
        JsonElement Payload);

    private static string Json<T>(T value) =>
        JsonSerializer.Serialize(value, JsonOptions);

    private static T Parse<T>(string value) =>
        JsonSerializer.Deserialize<T>(
            value, JsonOptions)
        ?? throw new InvalidOperationException(
            "Persisted revenue data is invalid.");

    private static string Hash<T>(T value) =>
        Convert.ToHexString(
            SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(
                    value, JsonOptions)))
            .ToLowerInvariant();

    private static RecordStamp Stamp(IAgencyRow row) =>
        new(row.AgencyId, row.CreatedAt, row.CreatedBy);

    private static PolicyRule ToPolicy(PolicyRuleRow row) =>
        new(
            row.Id,
            row.Jurisdiction,
            row.Activity,
            row.SourceDocId,
            row.Section,
            row.EffectiveFrom,
            row.EffectiveTo,
            row.RuleJson,
            row.Version,
            Stamp(row));

    private static AuthorizationRecord ToAuthorization(
        AuthorizationRow row) =>
        new(
            row.Id,
            row.ServiceId,
            new DateWindow(row.StartDate, row.EndDate),
            row.BalanceUnits,
            row.Version,
            Stamp(row));

    private static string Text(JsonElement value, string key) =>
        value.GetProperty(key).GetString()
        ?? throw new InvalidOperationException(
            "Evidence field is missing.");

    private static string? OptionalText(
        JsonElement value,
        string key) =>
        value.TryGetProperty(key, out var field)
            ? field.GetString()
            : null;

    private static bool Flag(
        JsonElement value,
        string key) =>
        value.TryGetProperty(key, out var field) &&
        field.ValueKind == JsonValueKind.True;

    private static DateTimeOffset Time(
        NpgsqlDataReader reader,
        int ordinal) =>
        reader.GetFieldValue<DateTimeOffset>(ordinal);

    private sealed class Session(
        EiscDbContext db,
        IDbContextTransaction transaction,
        RepositoryIdentity identity,
        DateTimeOffset now,
        CancellationToken ct)
    {
        public EiscDbContext Db { get; } = db;
        public RepositoryIdentity Identity { get; } = identity;
        public DateTimeOffset Now { get; } = now;
        public CancellationToken Ct { get; } = ct;

        private NpgsqlCommand Command(
            string sql,
            (string Key, object? Value)[] parameters)
        {
            var command = new NpgsqlCommand(
                sql,
                (NpgsqlConnection)Db.Database.GetDbConnection(),
                (NpgsqlTransaction)transaction.GetDbTransaction());

            foreach (var (key, value) in parameters)
            {
                if (value is null)
                {
                    command.Parameters.Add(
                        key, NpgsqlDbType.Unknown).Value =
                        DBNull.Value;
                }
                else
                {
                    command.Parameters.AddWithValue(key, value);
                }
            }

            return command;
        }

        public async Task<int> Execute(
            string sql,
            params (string Key, object? Value)[] parameters)
        {
            await using var command =
                Command(sql, parameters);

            return await command.ExecuteNonQueryAsync(Ct);
        }

        public async Task<object?> Scalar(
            string sql,
            params (string Key, object? Value)[] parameters)
        {
            await using var command =
                Command(sql, parameters);

            var result =
                await command.ExecuteScalarAsync(Ct);

            return result is DBNull ? null : result;
        }

        public async Task<List<T>> Query<T>(
            string sql,
            Func<NpgsqlDataReader, T> map,
            params (string Key, object? Value)[] parameters)
        {
            await using var command =
                Command(sql, parameters);

            await using var reader =
                await command.ExecuteReaderAsync(Ct);

            var rows = new List<T>();

            while (await reader.ReadAsync(Ct))
                rows.Add(map(reader));

            return rows;
        }

        public void Audit(
            string action,
            string target,
            string hash,
            string kind = "revenue_line")
        {
            Db.AuditEvents.Add(new AuditEventRow
            {
                AgencyId = Identity.AgencyId,
                Id = Guid.NewGuid().ToString("N"),
                ActorId = Identity.ActorId,
                Purpose = Identity.Purpose,
                Action = action,
                TargetKind = kind,
                TargetId = target,
                RequestHash = hash,
                At = Now,
                CreatedBy = Identity.ActorId,
                CreatedAt = Now
            });
        }
    }

    private async Task<T> BillingTransaction<T>(
        RepositoryIdentity identity,
        Func<Session, Task<T>> action,
        CancellationToken ct,
        string purpose = "billing",
        string role = "biller")
    {
        ArgumentNullException.ThrowIfNull(identity);

        if (identity.AgencyId != _agencyId ||
            identity.Purpose != purpose ||
            string.IsNullOrWhiteSpace(identity.ActorId))
            throw new UnauthorizedAccessException(
                "Revenue access denied.");


        await using var db =
            new EiscDbContext(_options, _agencyId);

        await using var transaction =
            await db.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.ReadCommitted, ct);

        var permitted =
            await db.Database.SqlQueryRaw<bool>(
                """
                SELECT (
                    NOT r.rolsuper
                    AND NOT r.rolbypassrls
                    AND NOT r.rolcreaterole
                    AND NOT r.rolcreatedb
                    AND pg_has_role(
                        current_user,
                        'eisc_runtime',
                        'MEMBER')
                    AND NOT EXISTS (
                        SELECT 1
                        FROM pg_class c
                        JOIN pg_namespace n
                            ON n.oid = c.relnamespace
                        WHERE n.nspname = 'public'
                          AND c.relkind IN ('r','p')
                          AND pg_has_role(
                              current_user,
                              c.relowner,
                              'MEMBER')
                    )
                ) AS "Value"
                FROM pg_roles r
                WHERE r.rolname = current_user
                """).SingleAsync(ct);

        if (!permitted)
            throw new UnauthorizedAccessException(
                "Database principal is not a runtime principal.");

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT set_config('eisc.agency_id', {_agencyId}, true)",
            ct);

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"eisc:history:" + _agencyId}, 0))",
            ct);

        var now =
            await db.Database.SqlQueryRaw<DateTimeOffset>(
                """SELECT clock_timestamp() AS "Value" """)
                .SingleAsync(ct);

        var account = await db.UserAccounts
            .AsNoTracking()
            .AnyAsync(x =>
                x.Id == identity.ActorId &&
                x.DisabledAt == null &&
                x.Argon2Hash != null &&
                x.TotpSecret != null &&
                x.Roles.Contains(role), ct);

        if (!account)
            throw new UnauthorizedAccessException(
                "Active billing account required.");

        var session = new Session(
            db, transaction, identity, now, ct);

        var result = await action(session);

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        return result;
    }

    private Task<T> Transaction<T>(
        RepositoryIdentity identity,
        string caseId,
        string serviceId,
        Func<Session, Task<T>> action,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceId);

        return BillingTransaction(identity, async s =>
        {
            await RequireBillingScopeAsync(s,caseId,serviceId);
            return await action(s);
        },ct);
    }

    private static async Task RequireBillingScopeAsync(
        Session s,string caseId,string serviceId)
    {
        var db = s.Db;
        var identity = s.Identity;
        var now = s.Now;
        var ct = s.Ct;

        var assigned = await db.Assignments
            .AsNoTracking()
            .AnyAsync(x =>
                x.CaseId == caseId &&
                x.AgencyUserId == identity.ActorId &&
                x.Role == "biller" &&
                x.Scope == "billing" &&
                x.Start <= now &&
                (x.End == null || x.End > now), ct);

        var service = await db.Services
            .AsNoTracking()
            .AnyAsync(x =>
                x.Id == serviceId &&
                x.CaseId == caseId &&
                x.Discipline == "service_coordination", ct);

        if (!assigned || !service)
            throw new UnauthorizedAccessException(
                "Case billing access denied.");
    }

    private static async Task<List<Evidence>> EvidenceFor(
        Session s,
        string caseId,
        string serviceId,
        bool includeOwn = false)
    {
        return await s.Query(
            """
            SELECT e.id,e.kind,e.event_id,coalesce(e.source_blob_id,e.id),
                   e.payload::text,e.effective_at,e.created_at
            FROM revenue_evidence e
            LEFT JOIN blob b
              ON b.agency_id = e.agency_id
             AND b.id = e.source_blob_id
            JOIN user_account u
              ON u.agency_id = e.agency_id
             AND u.id = e.created_by
            WHERE e.case_id = @case
              AND e.service_id = @service
              AND e.created_at <= @now
              AND (e.source_blob_id IS NULL
                   OR (b.created_at <= e.created_at
                       AND b.superseded_at IS NULL
                       AND b.bucket = 'originals'))
              AND u.disabled_at IS NULL
              AND u.argon2_hash IS NOT NULL
              AND u.totp_secret IS NOT NULL
              AND 'supervisor' = ANY(u.roles)
              AND (@own OR u.id <> @actor)
            ORDER BY e.id
            """,
            r => new Evidence(
                r.GetString(0),
                r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.GetString(3),
                Parse<JsonElement>(r.GetString(4)),
                Time(r, 5),
                Time(r, 6)),
            ("case", caseId),
            ("service", serviceId),
            ("now", s.Now),
            ("own", includeOwn),
            ("actor", s.Identity.ActorId));
    }

    private static Evidence RequireEvidence(
        IEnumerable<Evidence> evidence,
        string? id,
        string kind)
    {
        if (string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException(
                "Verified evidence is required.");

        return evidence.SingleOrDefault(e =>
            e.Id == id && e.Kind == kind)
            ?? throw new InvalidOperationException(
                "Applicable verified evidence not found.");
    }

    private static bool Touches(
        EventRow row,
        DateOnly day,
        AgencyTimeProvider time)
    {
        if (row.StartTs is { } start &&
            row.EndTs is { } end &&
            end > start)
        {
            return time.LocalDay(start) <= day &&
                time.LocalDay(end.AddTicks(-1)) >= day;
        }

        return time.LocalDay(
            row.StartTs ??
            row.EndTs ??
            row.BtEffectiveAt) == day;
    }

    private static async Task<bool> AllocationIsSupported(
        Session s,
        CaseRow c,
        EventRow entry,
        Evidence evidence,
        string[] kinds,
        string[] channels,
        int numerator,
        int denominator)
    {
        if (numerator <= 0 ||
            denominator <= 0 ||
            numerator > denominator ||
            entry.StartTs is not { } start ||
            entry.EndTs is not { } end)
            return false;

        var overlaps = await s.Query(
            """
            SELECT e.id
            FROM event e
            WHERE e.case_id <> @case
              AND e.author_id = @author
              AND e.kind = ANY(@kinds)
              AND e.channel = ANY(@channels)
              AND e.start_ts < @end
              AND e.end_ts > @start
              AND e.st_known_at <= @now
              AND NOT EXISTS (
                  SELECT 1
                  FROM event successor
                  WHERE successor.agency_id = e.agency_id
                    AND successor.case_id = e.case_id
                    AND successor.prev_event_id = e.id
                    AND successor.st_known_at <= @now)
            ORDER BY e.id
            """,
            r => r.GetString(0),
            ("case", c.Id),
            ("author", entry.AuthorId),
            ("kinds", kinds),
            ("channels", channels),
            ("start", start),
            ("end", end),
            ("now", s.Now));

        // Full individual allocation must not hide another
        // overlapping billable activity for the same worker.
        if (numerator == denominator)
            return overlaps.Count == 0;

        var groupId = OptionalText(
            evidence.Payload, "groupId");

        // Evidence without an original carries its own ID in place of one.
        var reviewed = evidence.BlobId == evidence.Id;
        var blob = reviewed ? "" : evidence.BlobId;

        if (string.IsNullOrWhiteSpace(groupId) ||
            overlaps.Count == 0)
            return false;

        // Cross-case data is used only to adjudicate the
        // allocation. Other children's identifiers are not
        // included in the returned calculation or receipt.
        var group = await s.Query(
            """
            SELECT e.id,c.child_id,e.author_id,
                   e.start_ts,e.end_ts,
                   coalesce(a.source_blob_id,''),a.payload::text
            FROM revenue_evidence a
            JOIN event e
              ON e.agency_id = a.agency_id
             AND e.case_id = a.case_id
             AND e.id = a.event_id
            JOIN "case" c
              ON c.agency_id = e.agency_id
             AND c.id = e.case_id
            JOIN service svc
              ON svc.agency_id = a.agency_id
             AND svc.case_id = a.case_id
             AND svc.id = a.service_id
            LEFT JOIN blob b
              ON b.agency_id = a.agency_id
             AND b.id = a.source_blob_id
            JOIN user_account u
              ON u.agency_id = a.agency_id
             AND u.id = a.created_by
            WHERE a.kind = 'allocation'
              AND a.payload->>'groupId' = @group
              AND a.created_at <= @now
              -- A split that a supervisor recorded in the browser is one decision, whose
              -- evidence IDs start with its group. An imported split shares one original.
              AND CASE WHEN @reviewed
                  THEN a.source_blob_id IS NULL AND length(@group) = 30 AND starts_with(a.id, @group)
                  ELSE a.source_blob_id = @blob
                      AND b.created_at <= a.created_at
                      AND b.superseded_at IS NULL
                      AND b.bucket = 'originals' END
              AND u.disabled_at IS NULL
              AND u.argon2_hash IS NOT NULL
              AND u.totp_secret IS NOT NULL
              AND 'supervisor' = ANY(u.roles)
              AND u.id <> @actor
              AND svc.discipline = 'service_coordination'
              AND e.kind = ANY(@kinds)
              AND e.channel = ANY(@channels)
              AND e.start_ts IS NOT NULL
              AND e.end_ts IS NOT NULL
              AND e.st_known_at <= @now
              AND NOT EXISTS (
                  SELECT 1
                  FROM event successor
                  WHERE successor.agency_id = e.agency_id
                    AND successor.case_id = e.case_id
                    AND successor.prev_event_id = e.id
                    AND successor.st_known_at <= @now)
            ORDER BY e.id
            """,
            r => new GroupMember(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                Time(r, 3),
                Time(r, 4),
                r.GetString(5),
                Parse<JsonElement>(r.GetString(6))),
            ("group", groupId),
            ("blob", evidence.BlobId),
            ("reviewed", reviewed),
            ("now", s.Now),
            ("actor", s.Identity.ActorId),
            ("kinds", kinds),
            ("channels", channels));

        var expected = overlaps.Append(entry.Id)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        var actual = group.Select(x => x.EventId)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        if (!expected.SequenceEqual(actual) ||
            group.Select(x => x.ChildId)
                .Distinct(StringComparer.Ordinal)
                .Count() != group.Count)
            return false;

        long total = 0;

        foreach (var member in group)
        {
            var n = member.Payload
                .GetProperty("numerator").GetInt32();

            var d = member.Payload
                .GetProperty("denominator").GetInt32();

            if (member.AuthorId != entry.AuthorId ||
                member.Start != start ||
                member.End != end ||
                member.BlobId != blob ||
                d != denominator ||
                n <= 0 ||
                n >= d)
                return false;

            total += n;
        }

        return total == denominator;
    }

    private static async Task<Frozen> Freeze(
        Session s,
        string caseId,
        string serviceId,
        DateOnly day,
        string policyId,
        int policyVersion,
        string rateId,
        int rateVersion)
    {
        var agency = await s.Db.Agencies
            .AsNoTracking()
            .SingleAsync(s.Ct);

        var c = await s.Db.Cases
            .AsNoTracking()
            .SingleAsync(x => x.Id == caseId, s.Ct);

        // The one-case calculation engine cannot safely merge
        // two case histories for the same child. Fail closed.
        if (await s.Db.Cases.AsNoTracking().AnyAsync(x =>
            x.ChildId == c.ChildId && x.Id != c.Id, s.Ct))
            throw new InvalidOperationException(
                "Multiple case histories require billing review.");

        var service = await s.Db.Services
            .AsNoTracking()
            .SingleAsync(x =>
                x.Id == serviceId &&
                x.CaseId == caseId, s.Ct);

        var authorization = await s.Db.Authorizations
            .AsNoTracking()
            .SingleAsync(x =>
                x.Id == service.AuthorizationId &&
                x.Version == service.AuthorizationVersion &&
                x.ServiceId == service.Id, s.Ct);

        var policy = await s.Db.PolicyRules
            .AsNoTracking()
            .SingleAsync(x =>
                x.Id == policyId &&
                x.Version == policyVersion, s.Ct);

        var rate = await s.Db.PolicyRules
            .AsNoTracking()
            .SingleAsync(x =>
                x.Id == rateId &&
                x.Version == rateVersion, s.Ct);

        var events = await s.Db.Events
            .FromSqlInterpolated(
                $"SELECT * FROM effective_as_of({caseId}, {s.Now})")
            .AsNoTracking()
            .OrderBy(x => x.Id)
            .ToArrayAsync(s.Ct);

        var evidence = await EvidenceFor(
            s, caseId, serviceId);

        var time = new AgencyTimeProvider(
            agency.IanaTz);

        var relevant = events.Where(
                e => Touches(e, day, time))
            .ToDictionary(
                e => e.Id, StringComparer.Ordinal);

        var verification =
            new List<VerifiedIntervalEvidence>();

        var allocations =
            new List<BillingAllocation>();

        var duplicates =
            new List<BillingDuplicateResolution>();

        BillingPolicyTerms? terms;

        try
        {
            terms = JsonSerializer.Deserialize<BillingPolicyTerms>(
                policy.RuleJson, JsonOptions);
        }
        catch (JsonException)
        {
            terms = null;
        }

        var kinds = terms?.EligibleKinds ??
            Array.Empty<string>();

        var channels = terms?.EligibleChannels ??
            Array.Empty<string>();

        foreach (var item in evidence)
        {
            if (item.EventId is null ||
                !relevant.TryGetValue(
                    item.EventId, out var entry))
                continue;

            var p = item.Payload;

            switch (item.Kind)
            {
                case "interval":
                    verification.Add(new(
                        agency.Id,
                        c.Id,
                        entry.Id,
                        p.GetProperty("start")
                            .GetDateTimeOffset(),
                        p.GetProperty("end")
                            .GetDateTimeOffset(),
                        item.BlobId,
                        true));
                    break;

                case "allocation":
                    var n = p.GetProperty("numerator")
                        .GetInt32();

                    var d = p.GetProperty("denominator")
                        .GetInt32();

                    var supported =
                        await AllocationIsSupported(
                            s, c, entry, item,
                            kinds, channels, n, d);

                    allocations.Add(new(
                        agency.Id,
                        c.Id,
                        entry.Id,
                        n,
                        d,
                        item.Id,
                        supported));
                    break;

                case "duplicate_resolution":
                    duplicates.Add(new(
                        agency.Id,
                        c.Id,
                        entry.Id,
                        Text(p, "canonicalEventId"),
                        item.Id,
                        true));
                    break;
            }
        }

        return new Frozen(
            agency,
            c,
            service,
            authorization,
            policy,
            rate,
            events,
            verification.ToArray(),
            allocations.ToArray(),
            duplicates.ToArray(),
            day,
            s.Now,
            s.Identity.ActorId);
    }

    private static Task<Frozen> Refresh(
        Session s,
        RevenueLine line) =>
        Freeze(
            s,
            line.Scope.CaseId,
            line.Binding.Service.Id,
            line.Calculation.LocalDay,
            line.Calculation.PolicySnapshot.Id,
            line.Calculation.PolicySnapshot.Version,
            line.Calculation.RateSnapshot.Id,
            line.Calculation.RateSnapshot.Version);

    private static string CalculationFingerprint(
        BillingDayCalculation c)
    {
        var ids = c.Trace
            .Select(t => t.EventId)
            .ToHashSet(StringComparer.Ordinal);

        return Hash(new
        {
            c.AgencyId,
            c.CaseId,
            c.ChildId,
            c.LocalDay,
            c.IanaTimeZone,
            Events = c.SourceSnapshot.Events
                .Where(e => ids.Contains(e.Id))
                .OrderBy(e => e.Id, StringComparer.Ordinal)
                .ToArray(),
            c.PolicySnapshot,
            c.RateSnapshot,
            c.Trace,
            c.Holds,
            c.Verification,
            c.Allocations,
            c.DuplicateResolutions,
            c.CountedMinutes,
            c.ComputedMinutes,
            c.Units,
            c.Amount
        });
    }

    private static async Task<int> Available(
        Session s,
        AuthorizationRecord authorization)
    {
        var ambiguous = await s.Scalar(
            """
            SELECT EXISTS (
                SELECT 1
                FROM billing_line b
                WHERE b.authorization_id = @id
                  AND (
                      b.submission_id IS NOT NULL
                      OR b.paid_amount IS NOT NULL)
            ) OR EXISTS (
                SELECT 1
                FROM revenue_unit_consumption u
                JOIN revenue_line r
                  ON r.agency_id = u.agency_id
                 AND r.id = u.line_id
                WHERE r.authorization_id = @id
                  AND r.authorization_version <> @version
            )
            """,
            ("id", authorization.Id),
            ("version", authorization.Version));

        // Opening balances across historical versions are
        // not inferred. They require separate reconciliation.
        if (ambiguous is true)
            return 0;

        var consumed = Convert.ToInt64(
            await s.Scalar(
                """
                SELECT coalesce(sum(u.units),0)
                FROM revenue_unit_consumption u
                JOIN revenue_line r
                  ON r.agency_id = u.agency_id
                 AND r.id = u.line_id
                WHERE r.authorization_id = @id
                  AND r.authorization_version = @version
                """,
                ("id", authorization.Id),
                ("version", authorization.Version)));

        return checked((int)Math.Max(
            0L, authorization.BalanceUnits - consumed));
    }

    private static async Task<RevenueEligibility> Review(
        Session s,
        RevenueLine line,
        string? evidenceId)
    {
        var current = await Refresh(s, line);
        var calculation = current.Calculate();

        var authorization =
            ToAuthorization(current.Authorization);

        var evidence = await EvidenceFor(
            s,
            line.Scope.CaseId,
            line.Binding.Service.Id);

        var item = evidenceId is null
            ? null
            : RequireEvidence(
                evidence, evidenceId, "eligibility");

        bool valid = false;
        bool credentials = false;
        bool duplicates = false;
        bool timing = false;

        if (item is not null)
        {
            var p = item.Payload;

            var expectedEvents = line.Calculation.Trace
                .Where(t => t.Disposition == "counted")
                .Select(t => t.EventId)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToArray();

            var actualEvents = p.GetProperty("eventIds")
                .EnumerateArray()
                .Select(x => x.GetString()!)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToArray();

            valid =
                Text(p, "lineId") == line.Id &&
                Parse<DateOnly>(
                    p.GetProperty("day").GetRawText()) ==
                        line.Calculation.LocalDay &&
                p.GetProperty("authorizationVersion")
                    .GetInt32() == authorization.Version &&
                item.CreatedAt >= line.Calculation.KnownAsOf &&
                expectedEvents.SequenceEqual(actualEvents) &&
                Flag(p, "approved") &&
                CalculationFingerprint(calculation) ==
                    CalculationFingerprint(line.Calculation);

            credentials = Flag(p, "credentialsVerified");
            duplicates = Flag(p, "duplicateClear");
            timing = Flag(p, "timingClear");

            // Do not silently choose between competing applicable
            // policy or rate versions during release/submission. An older
            // version of the same rule was replaced and does not compete.
            var policy = line.Calculation.PolicySnapshot;
            var rate = line.Calculation.RateSnapshot;
            var day = line.Calculation.LocalDay;

            var competing = await s.Db.PolicyRules
                .AsNoTracking()
                .AnyAsync(x =>
                    x.Jurisdiction == policy.Jurisdiction &&
                    x.CreatedAt <= s.Now &&
                    x.EffectiveFrom <= day &&
                    (x.EffectiveTo == null ||
                     x.EffectiveTo >= day) &&
                    (
                        (x.Activity == policy.Activity &&
                         (x.Id != policy.Id ||
                          x.Version > policy.Version))
                        ||
                        (x.Activity == rate.Activity &&
                         (x.Id != rate.Id ||
                          x.Version > rate.Version))
                    ), s.Ct);

            valid = valid && !competing;
        }

        return new RevenueEligibility(
            line.Scope,
            authorization,
            await Available(s, authorization),
            item?.Id ?? "",
            valid,
            credentials,
            duplicates,
            timing,
            s.Now,
            await AuthorityHolds(s, line),
            [.. CheckHolds(CurrentChecks(evidence, line)), .. await FilingHolds(s, line)]);
    }

    /// <summary>The checks a supervisor records before a line is released.</summary>
    internal static readonly string[] ReleaseCheckKinds = ["credentials", "order", "signatures", "notes"];

    // The newest check of each kind that still fits the line: the same counted
    // activities and authorization, recorded after the calculation.
    private static Dictionary<string, Evidence> CurrentChecks(IEnumerable<Evidence> evidence, RevenueLine line)
    {
        var counted = line.Calculation.Trace
            .Where(t => t.Disposition == "counted")
            .Select(t => t.EventId)
            .Order(StringComparer.Ordinal)
            .ToArray();

        return evidence
            .Where(e => e.Kind == "release_check" &&
                Text(e.Payload, "lineId") == line.Id &&
                e.Payload.GetProperty("authorizationVersion").GetInt32() == line.Authorization.Version &&
                e.CreatedAt >= line.Calculation.KnownAsOf &&
                e.Payload.GetProperty("eventIds").EnumerateArray()
                    .Select(x => x.GetString()!)
                    .Order(StringComparer.Ordinal)
                    .SequenceEqual(counted))
            .GroupBy(e => Text(e.Payload, "check"), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.MaxBy(e => (e.CreatedAt, e.Id))!, StringComparer.Ordinal);
    }

    // A missing check waits for a supervisor. A failed one names what must be fixed.
    private static string[] CheckHolds(Dictionary<string, Evidence> checks) =>
        ReleaseCheckKinds
            .Select(kind => !checks.TryGetValue(kind, out var check) ? $"{kind}_check_required"
                : Text(check.Payload, "result") == "passed" ? null : $"{kind}_check_failed")
            .OfType<string>()
            .ToArray();

    private static async Task<JsonElement> Filing(Session s, RevenueLine line)
    {
        var json = (string)(await s.Scalar(
            "SELECT eisc_billing_line_filing(@line)::text", ("line", line.Id)))!;
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    // The deposits that hold the line's remittances.
    private static async Task<JsonElement> Deposits(Session s, RevenueLine line)
    {
        var json = (string)(await s.Scalar(
            "SELECT eisc_billing_line_deposits(@line)::text", ("line", line.Id)))!;
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    // What the line was expected to bring, what the payer allowed and paid, and what is still outstanding.
    // Allowed is known only when a supervisor entered it with a posted remittance.
    private static object LineMoney(RevenueLine line, IEnumerable<Evidence> evidence)
    {
        var view = View(line);
        var expected = view.SubmittedAmount ?? view.Amount;
        var posted = line.Payments.Select(p => p.EvidenceId).ToHashSet(StringComparer.Ordinal);
        var allowed = evidence
            .Where(e => e.Kind == "payment" && posted.Contains(e.Id) &&
                e.Payload.TryGetProperty("allowed", out var a) && a.ValueKind == JsonValueKind.Number)
            .Select(e => e.Payload.GetProperty("allowed").GetDecimal())
            .ToArray();
        return new
        {
            expected,
            allowed = allowed.Length == 0 ? (decimal?)null : allowed.Sum(),
            paid = line.NetPaidAmount,
            reversed = line.ReversedAmount,
            outstanding = line.Submission is null ? null
                : line.Resolution is not null ? 0m : expected - line.NetPaidAmount,
            adjustment = line.Resolution?.Disposition
        };
    }

    // The payer's decisions on the line and what they allow next.
    private static async Task<JsonElement> Outcomes(Session s, RevenueLine line)
    {
        var json = (string)(await s.Scalar(
            "SELECT eisc_billing_line_outcomes(@line)::text", ("line", line.Id)))!;
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    private static async Task<string[]> FilingHolds(Session s, RevenueLine line) =>
        (await Filing(s, line)).GetProperty("holds")
            .EnumerateArray()
            .Select(h => h.GetString()!)
            .ToArray();

    // The activities that count, or would count once confirmed, name the people
    // who did the work. Excluded work and verified duplicates do not.
    private static string[] WorkEvents(RevenueLine line) =>
        line.Calculation.Trace
            .Where(t => t.Disposition is not ("excluded_activity" or "verified_duplicate"))
            .Select(t => t.EventId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static async Task<JsonElement> Authority(Session s, RevenueLine line)
    {
        var json = (string)(await s.Scalar(
            "SELECT eisc_billing_line_authority(@case,@day,@events)::text",
            ("case", line.Scope.CaseId),
            ("day", line.Calculation.LocalDay),
            ("events", WorkEvents(line))))!;

        return JsonDocument.Parse(json).RootElement.Clone();
    }

    private static async Task<string[]> AuthorityHolds(Session s, RevenueLine line) =>
        (await Authority(s, line)).GetProperty("holds")
            .EnumerateArray()
            .Select(h => h.GetString()!)
            .ToArray();

    private static RevenueView View(RevenueLine line) =>
        new(
            line.Id,
            line.Scope.CaseId,
            line.Binding.Service.Id,
            line.Revision,
            line.State.ToString(),
            line.Calculation.LocalDay,
            line.Calculation.ComputedMinutes,
            line.Calculation.CountedMinutes,
            line.Calculation.Units,
            line.Calculation.Amount,
            line.Calculation.Trace.Count,
            line.HoldReasons.ToArray(),
            line.Submission?.Request.SubmissionId,
            line.Submission?.Amount,
            line.PaidAmount,
            line.Payments.Count,
            line.Submission?.ProposedRemainingUnits,
            line.PreviousLineId,
            line.Correction?.CorrectedAmount,
            line.Correction?.SubmittedDifference,
            line.Correction?.OriginalPaidAmount,
            line.Correction?.PaidDifference);

    private static async Task<RevenueLine> Load(
        Session s,
        string caseId,
        string serviceId,
        string lineId,
        int maximumRevision = int.MaxValue,
        int depth = 0)
    {
        if (depth > 64)
            throw new InvalidOperationException(
                "Revenue correction lineage is invalid.");

        var exists = await s.Scalar(
            """
            SELECT EXISTS (
                SELECT 1 FROM revenue_line
                WHERE id = @id
                  AND case_id = @case
                  AND service_id = @service)
            """,
            ("id", lineId),
            ("case", caseId),
            ("service", serviceId));

        if (exists is not true)
            throw new UnauthorizedAccessException(
                "Revenue line not available.");

        var rows = await s.Query(
            """
            SELECT revision,state,
                   input_json::text,result_json::text
            FROM revenue_revision
            WHERE line_id = @id
              AND revision <= @maximum
            ORDER BY revision
            """,
            r => new StoredRevision(
                r.GetInt32(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3)),
            ("id", lineId),
            ("maximum", maximumRevision));

        RevenueLine? line = null;

        foreach (var row in rows)
        {
            var step = Parse<Step>(row.Input);

            if (row.Revision != (line?.Revision ?? 0) + 1)
                throw new InvalidOperationException(
                    "Revenue history has a revision gap.");

            if (step.Operation == "create")
            {
                if (line is not null)
                    throw new InvalidOperationException(
                        "Repeated revenue creation.");

                line = step.Snapshot!.Create(lineId);
            }
            else if (step.Operation == "correct")
            {
                if (line is not null)
                    throw new InvalidOperationException(
                        "Invalid correction history.");

                var parent = await Load(
                    s,
                    caseId,
                    serviceId,
                    step.ParentLineId!,
                    step.ParentRevision,
                    depth + 1);

                line = parent.CreateCorrection(
                    lineId,
                    step.Snapshot!.Calculate(),
                    step.Correction!,
                    new RecordStamp(
                        s.Identity.AgencyId,
                        step.At,
                        step.Actor!));
            }
            else
            {
                if (line is null)
                    throw new InvalidOperationException(
                        "Initial revenue revision missing.");

                line = step.Operation switch
                {
                    "refresh" => line.RefreshCalculation(
                        step.Snapshot!.Calculate(),
                        step.At),

                    "validate" => line.Validate(
                        step.Eligibility!),

                    "hold" => line.Hold(
                        step.Reason!, step.At),

                    "release" => line.Release(
                        step.Eligibility!),

                    "submit" => line.Submit(
                        step.Submission!,
                        step.Eligibility!),

                    "post_payment" => ReplayPayment(
                        line, step.Payment!),

                    "reconcile" => line.Reconcile(
                        step.At),

                    "transfer" => line.RecordTransfer(
                        step.Transfer!),

                    "reverse" => line.Reverse(
                        step.Reversal!),

                    "close" => line.Close(
                        step.Resolution!),

                    _ => throw new InvalidOperationException(
                        "Unknown persisted revenue operation.")
                };
            }

            // Independently recompute the stored result.
            // The saved result is not accepted as executable state.
            if (line.Revision != row.Revision ||
                line.State.ToString() != row.State ||
                Json(View(line)) !=
                    Json(Parse<RevenueView>(row.Result)))
                throw new InvalidOperationException(
                    "Revenue history reconstruction mismatch.");
        }

        if (line is null ||
            (maximumRevision != int.MaxValue &&
             line.Revision != maximumRevision))
            throw new InvalidOperationException(
                "Requested revenue revision is missing.");

        return line;
    }

    private static RevenueLine ReplayPayment(
        RevenueLine line,
        RevenuePaymentRequest request)
    {
        var result = line.PostPayment(request);

        if (result.Outcome != PaymentOutcome.Applied)
            throw new InvalidOperationException(
                "Persisted payment cannot be replayed.");

        return result.Line;
    }

    private static async Task PersistLine(
        Session s,
        RevenueLine line)
    {
        var c = line.Calculation;

        await s.Execute(
            """
            INSERT INTO revenue_line
                (agency_id,id,case_id,child_id,service_id,
                 authorization_id,authorization_version,
                 service_date,policy_id,policy_version,
                 rate_id,rate_version,previous_line_id,
                 created_at,created_by)
            VALUES
                (@agency,@id,@case,@child,@service,
                 @authorization,@authorizationVersion,
                 @day,@policy,@policyVersion,
                 @rate,@rateVersion,@previous,
                 @now,@actor)
            """,
            ("agency", s.Identity.AgencyId),
            ("id", line.Id),
            ("case", c.CaseId),
            ("child", c.ChildId),
            ("service", line.Binding.Service.Id),
            ("authorization", line.Authorization.Id),
            ("authorizationVersion",
                line.Authorization.Version),
            ("day", c.LocalDay),
            ("policy", c.PolicySnapshot.Id),
            ("policyVersion", c.PolicySnapshot.Version),
            ("rate", c.RateSnapshot.Id),
            ("rateVersion", c.RateSnapshot.Version),
            ("previous", line.PreviousLineId),
            ("now", s.Now),
            ("actor", s.Identity.ActorId));
    }

    private static async Task PersistRevision(
        Session s,
        RevenueLine line,
        Step step)
    {
        await s.Execute(
            """
            INSERT INTO revenue_revision
                (agency_id,line_id,revision,state,operation,
                 units,amount,paid_amount,
                 input_json,result_json,
                 effective_at,created_at,created_by)
            VALUES
                (@agency,@line,@revision,@state,@operation,
                 @units,@amount,@paid,
                 CAST(@input AS jsonb),
                 CAST(@result AS jsonb),
                 @effective,@now,@actor)
            """,
            ("agency", s.Identity.AgencyId),
            ("line", line.Id),
            ("revision", line.Revision),
            ("state", line.State.ToString()),
            ("operation", step.Operation),
            ("units", line.Calculation.Units),
            ("amount", line.Calculation.Amount),
            ("paid", line.PaidAmount),
            ("input", Json(step)),
            ("result", Json(View(line))),
            ("effective",
                step.Payment?.EffectiveAt ??
                step.Correction?.SignedAt ??
                step.Reversal?.EffectiveAt ??
                step.At),
            ("now", s.Now),
            ("actor", s.Identity.ActorId));

        if (step.Operation == "submit" &&
            line.State == RevenueState.Submitted)
        {
            await s.Execute(
                """
                INSERT INTO revenue_unit_consumption
                    (agency_id,line_id,revision,units,
                     created_at,created_by)
                VALUES
                    (@agency,@line,@revision,@units,
                     @now,@actor)
                """,
                ("agency", s.Identity.AgencyId),
                ("line", line.Id),
                ("revision", line.Revision),
                ("units", line.Submission!.Units),
                ("now", s.Now),
                ("actor", s.Identity.ActorId));

            // What was submitted keeps the entity, route and people it was submitted with.
            await s.Execute(
                "SELECT eisc_billing_submission_authority(@actor,@line,@revision,@events)",
                ("actor", s.Identity.ActorId),
                ("line", line.Id),
                ("revision", line.Revision),
                ("events", WorkEvents(line)));
        }

        if (step.Operation == "post_payment")
        {
            var payment = step.Payment!;

            await s.Execute(
                """
                INSERT INTO revenue_payment
                    (agency_id,remittance_id,case_id,
                     service_id,line_id,revision,
                     submission_id,evidence_id,amount,
                     effective_at,created_at,created_by)
                VALUES
                    (@agency,@remittance,@case,
                     @service,@line,@revision,
                     @submission,@evidence,@amount,
                     @effective,@now,@actor)
                """,
                ("agency", s.Identity.AgencyId),
                ("remittance", payment.RemittanceId),
                ("case", line.Scope.CaseId),
                ("service", line.Binding.Service.Id),
                ("line", line.Id),
                ("revision", line.Revision),
                ("submission", payment.SubmissionId),
                ("evidence", payment.EvidenceId),
                ("amount", payment.Amount),
                ("effective", payment.EffectiveAt),
                ("now", s.Now),
                ("actor", s.Identity.ActorId));
        }
    }

    private static async Task Receipt(
        Session s,
        RevenueCommand command,
        string requestHash,
        RevenueResult result)
    {
        var id = Hash(new
        {
            s.Identity.AgencyId,
            s.Identity.ActorId,
            command.IdempotencyKey
        });

        await s.Execute(
            """
            INSERT INTO revenue_request
                (agency_id,id,actor_id,case_id,
                 service_id,line_id,result_revision,
                 idempotency_key,request_hash,
                 outcome,result_json,created_at,created_by)
            VALUES
                (@agency,@id,@actor,@case,
                 @service,@line,@revision,
                 @key,@hash,
                 @outcome,CAST(@result AS jsonb),
                 @now,@actor)
            """,
            ("agency", s.Identity.AgencyId),
            ("id", id),
            ("actor", s.Identity.ActorId),
            ("case", command.CaseId),
            ("service", command.ServiceId),
            ("line", result.Line.LineId),
            ("revision", result.Line.Revision),
            ("key", command.IdempotencyKey),
            ("hash", requestHash),
            ("outcome", result.Outcome),
            ("result", Json(result)),
            ("now", s.Now));

        s.Audit(
            command.Operation + ":" + result.Outcome,
            result.Line.LineId,
            requestHash);
    }

    public Task<RevenueView> ReadAsync(
        RepositoryIdentity identity,
        string caseId,
        string serviceId,
        string lineId,
        int? revision = null,
        CancellationToken ct = default) =>
        Transaction(
            identity,
            caseId,
            serviceId,
            async s =>
            {
                var line = await Load(
                    s,
                    caseId,
                    serviceId,
                    lineId,
                    revision ?? int.MaxValue);

                s.Audit(
                    "revenue_read",
                    line.Id,
                    Hash(new { lineId, revision }));

                return View(line);
            },
            ct);

    public Task<RevenueResult> ExecuteAsync(
        RepositoryIdentity identity,
        RevenueCommand command,
        CancellationToken ct = default) =>
        ExecuteCoreAsync(identity, command, false, ct);

    // Public API callers need the original outcome retained in
    // the committed receipt, not a replacement Replay outcome.
    public Task<RevenueResult> ExecuteStableAsync(
        RepositoryIdentity identity,
        RevenueCommand command,
        CancellationToken ct = default) =>
        ExecuteCoreAsync(identity, command, true, ct);

    private Task<RevenueResult> ExecuteCoreAsync(
        RepositoryIdentity identity,
        RevenueCommand command,
        bool stableReplay,
        CancellationToken ct,
        RevenueTransferEntry? transfer = null)
    {
        ArgumentNullException.ThrowIfNull(command);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.LineId);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            command.IdempotencyKey);

        if (command.IdempotencyKey.Length > 200 ||
            command.ExpectedRevision < 0)
            throw new ArgumentException(
                "Invalid revenue command identity.");

        return Transaction(
            identity,
            command.CaseId,
            command.ServiceId,
            s => Apply(s, command, stableReplay, transfer),
            ct);
    }

    private static async Task<RevenueResult> Apply(
        Session s,
        RevenueCommand command,
        bool stableReplay,
        RevenueTransferEntry? transfer)
    {
        var requestHash = transfer is null
            ? Hash(new { s.Identity, command })
            : Hash(new { s.Identity, command, transfer });

        var receipts = await s.Query(
            """
            SELECT case_id,service_id,request_hash,
                   result_json::text
            FROM revenue_request
            WHERE actor_id = @actor
              AND idempotency_key = @key
            """,
            r => new StoredReceipt(
                r.GetString(0),
                r.GetString(1),
                r.GetString(2),
                r.GetString(3)),
            ("actor", s.Identity.ActorId),
            ("key", command.IdempotencyKey));

        if (receipts.Count != 0)
        {
            var existing = receipts.Single();

            if (existing.CaseId != command.CaseId ||
                existing.ServiceId != command.ServiceId)
                throw new InvalidOperationException(
                    "Conflicting request identity.");

            var previous =
                Parse<RevenueResult>(existing.Result);

            if (existing.Hash != requestHash)
            {
                s.Audit(
                    "revenue_request_conflict",
                    command.LineId,
                    requestHash);

                return previous with
                {
                    Outcome = "ReviewRequired",
                    Reason = "conflicting_request_retransmission",
                    Replayed = false
                };
            }

            s.Audit(
                "revenue_request_replay",
                previous.Line.LineId,
                requestHash);

            return previous with
            {
                Outcome =
                    stableReplay ||
                    previous.Outcome == "ReviewRequired"
                        ? previous.Outcome
                        : "Replay",
                Replayed = true
            };
        }

        if (command.Operation == "create")
        {
            if (command.ExpectedRevision != 0 ||
                command.ServiceDate is null ||
                string.IsNullOrWhiteSpace(command.PolicyId) ||
                string.IsNullOrWhiteSpace(command.RateId) ||
                command.PolicyVersion < 1 ||
                command.RateVersion < 1)
                throw new ArgumentException(
                    "Explicit calculation snapshots are required.");

            var snapshot = await Freeze(
                s,
                command.CaseId,
                command.ServiceId,
                command.ServiceDate.Value,
                command.PolicyId,
                command.PolicyVersion,
                command.RateId,
                command.RateVersion);

            var created = snapshot.Create(command.LineId);

            await PersistLine(s, created);

            await PersistRevision(
                s,
                created,
                new Step(
                    "create",
                    s.Now,
                    Snapshot: snapshot));

            var result = new RevenueResult(
                View(created), "Applied");

            await Receipt(
                s, command, requestHash, result);

            return result;
        }

        var line = await Load(
            s,
            command.CaseId,
            command.ServiceId,
            command.LineId);

        if (line.Revision != command.ExpectedRevision)
            throw new OperationConflictException("billing_line_changed",
                "Expected revenue revision does not match.");

        RevenueLine next;
        Step step;
        var outcome = "Applied";
        string? reason = null;

        switch (command.Operation)
        {
            case "refresh":
            {
                // Older internal callers may omit the day and
                // snapshot selectors. HTTP callers supply all
                // selectors, which must match the immutable
                // binding before recalculation can proceed.
                var hasSelectors =
                    command.ServiceDate is not null ||
                    command.PolicyId is not null ||
                    command.PolicyVersion != 0 ||
                    command.RateId is not null ||
                    command.RateVersion != 0;

                if (hasSelectors &&
                    (command.ServiceDate !=
                        line.Calculation.LocalDay ||
                     command.PolicyId !=
                        line.Calculation.PolicySnapshot.Id ||
                     command.PolicyVersion !=
                        line.Calculation.PolicySnapshot.Version ||
                     command.RateId !=
                        line.Calculation.RateSnapshot.Id ||
                     command.RateVersion !=
                        line.Calculation.RateSnapshot.Version))
                    throw new InvalidOperationException(
                        "Billing refresh snapshot binding mismatch.");

                var snapshot = await Refresh(s, line);

                if (snapshot.Authorization.Id !=
                        line.Authorization.Id ||
                    snapshot.Authorization.Version !=
                        line.Authorization.Version)
                    throw new InvalidOperationException(
                        "Authorization binding changed.");

                step = new Step(
                    "refresh",
                    s.Now,
                    Snapshot: snapshot);

                next = line.RefreshCalculation(
                    snapshot.Calculate(), s.Now);
                break;
            }

            case "validate":
            case "release":
            {
                var review = await Review(
                    s, line, command.EvidenceId);

                step = new Step(
                    command.Operation,
                    s.Now,
                    Eligibility: review);

                next = command.Operation == "validate"
                    ? line.Validate(review)
                    : line.Release(review);
                break;
            }

            case "hold":
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(
                    command.Reason);

                if (command.Reason.Length > 120)
                    throw new ArgumentException(
                        "Hold reason exceeds limit.");

                step = new Step(
                    "hold",
                    s.Now,
                    Reason: command.Reason);

                next = line.Hold(
                    command.Reason, s.Now);
                break;
            }

            case "submit":
            {
                var review = await Review(
                    s, line, command.EvidenceId);

                var evidence = await EvidenceFor(
                    s,
                    command.CaseId,
                    command.ServiceId);

                var approval = RequireEvidence(
                    evidence,
                    command.ApprovalId,
                    "submission");

                var p = approval.Payload;

                var submissionId = Text(
                    p, "submissionId");

                var approved =
                    Text(p, "lineId") == line.Id &&
                    p.GetProperty("units").GetInt32() ==
                        line.Calculation.Units &&
                    p.GetProperty("amount").GetDecimal() ==
                        line.Calculation.Amount &&
                    p.GetProperty("authorizationVersion")
                        .GetInt32() ==
                        line.Authorization.Version &&
                    approval.CreatedAt >=
                        line.Calculation.KnownAsOf &&
                    Flag(p, "approved");

                var used = await s.Scalar(
                    """
                    SELECT EXISTS (
                        SELECT 1
                        FROM revenue_revision
                        WHERE state = 'Submitted'
                          AND operation = 'submit'
                          AND input_json->'submission'
                              ->>'submissionId' = @id
                          AND line_id <> @line)
                    """,
                    ("id", submissionId),
                    ("line", line.Id));

                if (used is true)
                    approved = false;

                var request = new RevenueSubmissionRequest(
                    line.Scope,
                    submissionId,
                    command.IdempotencyKey,
                    approval.Id,
                    approved,
                    s.Now,
                    s.Now);

                step = new Step(
                    "submit",
                    s.Now,
                    Eligibility: review,
                    Submission: request);

                next = line.Submit(request, review);
                break;
            }

            case "post_payment":
            {
                var evidence = await EvidenceFor(
                    s,
                    command.CaseId,
                    command.ServiceId);

                var payment = RequireEvidence(
                    evidence,
                    command.EvidenceId,
                    "payment");

                var p = payment.Payload;

                var request = new RevenuePaymentRequest(
                    line.Scope,
                    Text(p, "submissionId"),
                    Text(p, "remittanceId"),
                    command.IdempotencyKey,
                    p.GetProperty("amount").GetDecimal(),
                    payment.Id,
                    Text(p, "lineId") == line.Id &&
                        Flag(p, "verified"),
                    payment.EffectiveAt,
                    s.Now);

                step = new Step(
                    "post_payment",
                    s.Now,
                    Payment: request);

                var other = await s.Scalar(
                    """
                    SELECT EXISTS (
                        SELECT 1
                        FROM revenue_payment
                        WHERE remittance_id = @id
                          AND line_id <> @line)
                    """,
                    ("id", request.RemittanceId),
                    ("line", line.Id));

                if (other is true)
                {
                    next = line;
                    outcome = "ReviewRequired";
                    reason = "remittance_identity_conflict";
                    break;
                }

                var decision =
                    line.PostPayment(request);

                next = decision.Line;
                outcome = decision.Outcome.ToString();
                reason = decision.Reason;
                break;
            }

            case "reconcile":
            {
                step = new Step(
                    "reconcile", s.Now);

                next = line.Reconcile(s.Now);
                break;
            }

            case "transfer":
            case "reverse":
            case "close":
                (next, step) = await ApplyAfterSubmission(
                    s, line, command, transfer);
                break;

            case "correct":
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(
                    command.NewLineId);

                var evidence = await EvidenceFor(
                    s,
                    command.CaseId,
                    command.ServiceId);

                var item = RequireEvidence(
                    evidence,
                    command.EvidenceId,
                    "correction");

                var p = item.Payload;

                // A supervisor's review names its signed document by reference.
                var reviewed = Flag(p, "reviewedAfterRecording");

                if ((!reviewed && item.Id != item.BlobId) ||
                    item.EventId != Text(p, "correctedEventId") ||
                    Text(p, "lineId") != line.Id)
                    throw new InvalidOperationException(
                        "Correction evidence binding mismatch.");

                var correction = new SignedBillingCorrection(
                    line.Scope,
                    Text(p, "previousEventId"),
                    Text(p, "correctedEventId"),
                    Text(p, "signerId"),
                    item.Id,
                    Flag(p, "signatureVerified"),
                    Flag(p, "signerAuthorized"),
                    item.EffectiveAt,
                    item.CreatedAt,
                    reviewed);

                var snapshot = await Refresh(s, line);

                if (snapshot.Calculate().OnHold)
                    throw new OperationConflictException(
                        "billing_correction_held",
                        "The corrected day is still on hold.");

                step = new Step(
                    "correct",
                    s.Now,
                    Snapshot: snapshot,
                    Correction: correction,
                    ParentLineId: line.Id,
                    ParentRevision: line.Revision,
                    Actor: s.Identity.ActorId);

                next = line.CreateCorrection(
                    command.NewLineId,
                    snapshot.Calculate(),
                    correction,
                    new RecordStamp(
                        s.Identity.AgencyId,
                        s.Now,
                        s.Identity.ActorId));

                await PersistLine(s, next);
                break;
            }

            default:
                throw new ArgumentException(
                    "Unsupported revenue operation.");
        }

        // Replays and review-only responses never append a
        // financial revision or create another payment posting.
        if (!ReferenceEquals(next, line))
            await PersistRevision(s, next, step);

        var response = new RevenueResult(
            View(next),
            outcome,
            reason,
            outcome == "Replay");

        await Receipt(
            s,
            command,
            requestHash,
            response);

        return response;
    }
}
