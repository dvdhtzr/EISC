using System.Text.Json;
using System.Text.Json.Serialization;
using EI.Data.Records;
using EI.Rules;
using EI.Shared;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace EI.Data;

/// <summary>
/// A supervisor's decision that billing may rely on. The server takes units,
/// amounts and intervals from its own records, never from this input.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BillingReviewBody(
    string? Kind, string? ServiceId, string? Reference, string? Note = null,
    string? EventId = null, string? CanonicalEventId = null, string? LineId = null,
    bool CredentialsVerified = false, bool DuplicateClear = false, bool TimingClear = false,
    bool SignatureVerified = false, string? Check = null, string? Result = null,
    string? ExternalId = null, decimal? Amount = null, DateTimeOffset? OccurredAt = null,
    string? Disposition = null, decimal? Allowed = null, IReadOnlyList<BillingShare>? Shares = null);

/// <summary>One child's minutes of an activity that concerned several siblings.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BillingShare(string? CaseId, string? EventId, int Minutes);

public sealed record BillingReviewCommand(
    string CaseId, string RequestId, int ExpectedRevision, BillingReviewBody Body);

public sealed partial class ScopedRevenueRepository
{
    private const string ReviewScope = "billing_review";

    private sealed record ReviewEntry(string Kind, string? EventId, string? LineId,
        object Payload, DateTimeOffset? EffectiveAt = null);

    private Task<T> ReviewTransaction<T>(RepositoryIdentity identity, string caseId,
        Func<Session, Task<T>> action, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(caseId);

        return BillingTransaction(identity, async s =>
        {
            if (!await s.Db.Assignments.AsNoTracking().AnyAsync(x =>
                    x.CaseId == caseId && x.AgencyUserId == s.Identity.ActorId &&
                    x.Role == "supervisor" && x.Scope == ReviewScope &&
                    x.Start <= s.Now && (x.End == null || x.End > s.Now), s.Ct))
                throw new UnauthorizedAccessException("Billing review access denied.");
            return await action(s);
        }, ct, "audit", "supervisor");
    }

    private sealed record BillingServiceOption(string Id, DateOnly? Start, DateOnly? End)
    {
        public bool Covers(DateOnly day) => Start <= day && End >= day;
    }

    private static Task<List<BillingServiceOption>> BillingServices(Session s, string caseId) =>
        s.Query("""
            SELECT v.id,a.start_date,a.end_date
            FROM service v
            LEFT JOIN "authorization" a
              ON a.agency_id=v.agency_id AND a.service_id=v.id
             AND a.id=v.authorization_id AND a.version=v.authorization_version
            WHERE v.case_id=@case AND v.discipline='service_coordination'
            ORDER BY v.id
            """,
            r => new BillingServiceOption(r.GetString(0),
                r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1),
                r.IsDBNull(2) ? null : r.GetFieldValue<DateOnly>(2)),
            ("case", caseId));

    private static async Task<(AgencyTimeProvider Time, PolicyRuleRow[] Policies)> BillingRules(Session s)
    {
        var agency = await s.Db.Agencies.AsNoTracking().SingleAsync(s.Ct);
        var policies = await s.Db.PolicyRules.AsNoTracking()
            .Where(x => x.CreatedAt <= s.Now &&
                (x.Activity == "service_coordination_billing" || x.Activity == "service_coordination_rate"))
            .ToArrayAsync(s.Ct);
        return (new AgencyTimeProvider(agency.IanaTz), policies);
    }

    // The newest version of each rule that covers the day, as the deadlines use.
    private static PolicyRuleRow[] Effective(PolicyRuleRow[] policies, string activity, DateOnly day) =>
        policies.Where(p => p.Activity == activity && p.EffectiveFrom <= day &&
                (p.EffectiveTo is null || p.EffectiveTo >= day))
            .GroupBy(p => p.Id, StringComparer.Ordinal)
            .Select(g => g.MaxBy(p => p.Version)!).ToArray();

    // An unreadable or missing policy hides nothing: the event stays listed and
    // the calculation reports the policy problem.
    private static bool MayCount(PolicyRuleRow[] policies, DateOnly day, EventRow entry)
    {
        foreach (var policy in Effective(policies, "service_coordination_billing", day))
        {
            try
            {
                var terms = JsonSerializer.Deserialize<BillingPolicyTerms>(policy.RuleJson, JsonOptions);
                if (terms?.EligibleKinds?.Contains(entry.Kind) == true &&
                    terms.EligibleChannels?.Contains(entry.Channel) == true)
                    return true;
            }
            catch (JsonException)
            {
                return true;
            }
        }
        return false;
    }

    private static DateOnly LocalDay(AgencyTimeProvider time, EventRow e) =>
        time.LocalDay(e.StartTs ?? e.EndTs ?? e.BtEffectiveAt);

    private static Task<EventRow[]> CurrentEvents(Session s, string caseId) =>
        s.Db.Events.FromSqlInterpolated($"SELECT * FROM effective_as_of({caseId}, {s.Now})")
            .AsNoTracking().OrderBy(x => x.StartTs).ThenBy(x => x.Id).ToArrayAsync(s.Ct);

    private static HashSet<string> UsedEvidence(IEnumerable<RevenueLine> lines) =>
        lines.SelectMany(line => line.Payments.Select(p => p.EvidenceId)
            .Concat(line.Reversals.Select(r => r.EvidenceId))
            .Concat(new[]
            {
                line.Submission?.Request.EvidenceId, line.Resolution?.EvidenceId,
                line.Correction?.Evidence.EvidenceId
            }.OfType<string>())).ToHashSet(StringComparer.Ordinal);

    // Evidence for this line that nobody has acted on yet.
    private static bool IsOpen(Evidence e, string lineId, string state, int revision,
        bool submitted, DateTimeOffset calculatedAt, HashSet<string> used) =>
        OptionalText(e.Payload, "lineId") == lineId && !used.Contains(e.Id) &&
        e.Kind switch
        {
            "eligibility" or "submission" => !submitted &&
                state != nameof(RevenueState.CorrectionReview) && e.CreatedAt >= calculatedAt,
            "adjustment" => state is nameof(RevenueState.ReconciliationReview) or nameof(RevenueState.CorrectionReview) &&
                e.Payload.GetProperty("revision").GetInt32() == revision,
            "payment" or "reversal" or "correction" => submitted,
            _ => false
        };

    private static bool IsOpen(Evidence e, RevenueLine line, HashSet<string> used) =>
        IsOpen(e, line.Id, line.State.ToString(), line.Revision, line.Submission is not null,
            line.Calculation.KnownAsOf, used);

    private static async Task<List<(string Id, string ServiceId)>> CaseLines(Session s, string caseId) =>
        await s.Query("SELECT id,service_id FROM revenue_line WHERE case_id=@case ORDER BY service_date DESC,created_at DESC,id",
            r => (r.GetString(0), r.GetString(1)), ("case", caseId));

    // Whoever worked on a line may not approve it.
    private static async Task<bool> WorkedOn(Session s, string lineId) =>
        await s.Scalar("""
            SELECT EXISTS (
                SELECT 1 FROM revenue_revision r
                JOIN user_account u ON u.agency_id=r.agency_id AND u.id=r.created_by
                JOIN user_account me ON me.agency_id=u.agency_id AND me.person_id=u.person_id
                WHERE r.line_id=@line AND me.id=@actor)
            """, ("line", lineId), ("actor", s.Identity.ActorId)) is true;

    private static async Task<bool> SamePerson(Session s, string accountId) =>
        await s.Scalar("""
            SELECT EXISTS (
                SELECT 1 FROM user_account a
                JOIN user_account me ON me.agency_id=a.agency_id AND me.person_id=a.person_id
                WHERE a.id=@account AND me.id=@actor)
            """, ("account", accountId), ("actor", s.Identity.ActorId)) is true;

    private static (string Previous, string Corrected)[] Corrections(RevenueLine line, EventRow[] events)
    {
        if (line.Submission is null) return [];
        var counted = line.Calculation.Trace.Select(t => t.EventId).ToHashSet(StringComparer.Ordinal);
        return events.Where(e => e.PrevEventId is not null && counted.Contains(e.PrevEventId))
            .Select(e => (e.PrevEventId!, e.Id)).ToArray();
    }

    private static bool RouteReviewable(JsonElement? outcomes) =>
        outcomes is { } o && o.GetProperty("routeReviewable").GetBoolean();

    private static string[] LineDecisions(RevenueLine line, bool corrected, bool succeeded,
        bool routeReviewable = false)
    {
        var kinds = new List<string>();
        if (line.State is RevenueState.Calculated or RevenueState.Held or RevenueState.Validated &&
            !line.Calculation.OnHold && line.Calculation.Units > 0)
        {
            kinds.Add("release_check");
            kinds.Add("eligibility");
        }
        if (line.State == RevenueState.Released) kinds.Add("submission");
        if (line.Submission is not null)
        {
            kinds.Add("payment");
            if (line.NetPaidAmount > 0) kinds.Add("reversal");
            if (corrected && !succeeded) kinds.Add("correction");
            // A Medicaid denial moves the day to municipal escrow only through this review.
            if (routeReviewable) kinds.Add("route_review");
        }
        if (line.State is RevenueState.ReconciliationReview or RevenueState.CorrectionReview)
            kinds.Add("adjustment");
        return kinds.ToArray();
    }

    /// <summary>The cases that the supervisor reviews, with their open work.</summary>
    public Task<object> ReadBillingReviewQueueAsync(RepositoryIdentity identity,
        CancellationToken ct = default) =>
        BillingTransaction<object>(identity, async s =>
        {
            var cases = await s.Query("""
                SELECT c.id,
                    (SELECT count(*) FROM revenue_line l WHERE l.agency_id=c.agency_id AND l.case_id=c.id),
                    (SELECT count(*) FROM revenue_line l JOIN LATERAL (
                        SELECT r.state,r.units FROM revenue_revision r WHERE r.agency_id=l.agency_id AND r.line_id=l.id
                        ORDER BY r.revision DESC LIMIT 1) r ON true
                     WHERE l.agency_id=c.agency_id AND l.case_id=c.id AND r.state NOT IN ('Reconciled','Closed'))
                FROM "case" c JOIN assignment a ON a.agency_id=c.agency_id AND a.case_id=c.id
                WHERE a.agency_user_id=@actor AND a.role='supervisor' AND a.scope=@scope
                  AND a."start"<=@now AND (a."end" IS NULL OR a."end">@now)
                GROUP BY c.agency_id,c.id ORDER BY c.id
                """,
                r => new { caseId = r.GetString(0), lines = r.GetInt64(1), openLines = r.GetInt64(2) },
                ("actor", s.Identity.ActorId), ("scope", ReviewScope), ("now", s.Now));
            foreach (var item in cases)
                s.Audit("billing_review_queue_read", item.caseId, Hash(item), "case");
            return new { cases, knownAt = s.Now };
        }, ct, "audit", "supervisor");

    /// <summary>What a supervisor can confirm or approve on one case.</summary>
    public Task<object> ReadBillingReviewAsync(RepositoryIdentity identity, string caseId,
        CancellationToken ct = default) =>
        ReviewTransaction<object>(identity, caseId, async s =>
        {
            var services = await BillingServices(s, caseId);
            var (time, policies) = await BillingRules(s);
            var events = await CurrentEvents(s, caseId);
            var evidence = new Dictionary<string, List<Evidence>>(StringComparer.Ordinal);
            foreach (var service in services)
                evidence[service.Id] = await EvidenceFor(s, caseId, service.Id, includeOwn: true);

            var own = new Dictionary<string, bool>(StringComparer.Ordinal);
            var activities = new List<object>();
            foreach (var entry in events)
            {
                var day = LocalDay(time, entry);
                if (!MayCount(policies, day, entry)) continue;
                if (!own.TryGetValue(entry.AuthorId, out var mine))
                    own[entry.AuthorId] = mine = await SamePerson(s, entry.AuthorId);
                activities.Add(new
                {
                    eventId = entry.Id, day, entry.Kind, entry.Channel, entry.AuthorId,
                    start = entry.StartTs, end = entry.EndTs, previousEventId = entry.PrevEventId,
                    sourceBlobId = entry.SourceBlobId,
                    minutes = entry.EndTs > entry.StartTs
                        ? (decimal?)(entry.EndTs.Value - entry.StartTs.Value).TotalMinutes : null,
                    confirmedFor = services.Where(v => evidence[v.Id].Any(e =>
                        e.Kind == "interval" && e.EventId == entry.Id)).Select(v => v.Id).ToArray(),
                    duplicateOf = evidence.Values.SelectMany(list => list)
                        .Where(e => e.Kind == "duplicate_resolution" && e.EventId == entry.Id)
                        .Select(e => Text(e.Payload, "canonicalEventId")).FirstOrDefault(),
                    matches = events.Where(o => SameRecordedActivity(o, entry)).Select(o => o.Id).ToArray(),
                    // The same activity recorded in a sibling's case that this supervisor also reviews.
                    sharedWith = entry.StartTs is null || entry.EndTs is null ? [] : await s.Query("""
                        SELECT e.case_id,e.id,EXISTS (SELECT 1 FROM revenue_evidence v WHERE v.agency_id=e.agency_id
                            AND v.case_id=e.case_id AND v.event_id=e.id AND v.kind='interval')
                        FROM event e JOIN assignment a ON a.agency_id=e.agency_id AND a.case_id=e.case_id
                        WHERE e.case_id<>@case AND e.author_id=@author AND e.kind=@kind AND e.channel=@channel
                          AND e.start_ts=@start AND e.end_ts=@end
                          AND a.agency_user_id=@actor AND a.role='supervisor' AND a.scope=@scope
                          AND a."start"<=@now AND (a."end" IS NULL OR a."end">@now)
                          AND NOT EXISTS (SELECT 1 FROM event n WHERE n.agency_id=e.agency_id AND n.case_id=e.case_id
                              AND n.prev_event_id=e.id)
                        ORDER BY e.case_id,e.id
                        """,
                        r => new { caseId = r.GetString(0), eventId = r.GetString(1), confirmed = r.GetBoolean(2) },
                        ("case", caseId), ("author", entry.AuthorId), ("kind", entry.Kind), ("channel", entry.Channel),
                        ("start", entry.StartTs.Value), ("end", entry.EndTs.Value), ("actor", s.Identity.ActorId),
                        ("scope", ReviewScope), ("now", s.Now)),
                    share = evidence.Values.SelectMany(list => list)
                        .Where(e => e.Kind == "allocation" && e.EventId == entry.Id &&
                            e.Payload.TryGetProperty("groupId", out _))
                        .Select(e => new
                        {
                            minutes = e.Payload.GetProperty("numerator").GetInt32(),
                            of = e.Payload.GetProperty("denominator").GetInt32()
                        }).FirstOrDefault(),
                    serviceIds = services.Where(v => v.Covers(day)).Select(v => v.Id).ToArray(),
                    recordedByYou = mine
                });
            }

            var lines = new List<RevenueLine>();
            foreach (var (id, serviceId) in await CaseLines(s, caseId))
                lines.Add(await Load(s, caseId, serviceId, id));
            var used = UsedEvidence(lines);

            var reviewed = new List<object>();
            foreach (var line in lines)
            {
                var worked = await WorkedOn(s, line.Id);
                var corrections = Corrections(line, events);
                var outcomes = line.Submission is null ? (JsonElement?)null : await Outcomes(s, line);
                reviewed.Add(new
                {
                    line = View(line), reversedAmount = line.ReversedAmount,
                    difference = line.ReconciliationDifference,
                    dispositions = RevenueLine.Dispositions,
                    calculationHolds = line.Calculation.Holds,
                    trace = line.Calculation.Trace,
                    corrections = corrections.Select(c => new { c.Previous, c.Corrected }),
                    checks = CurrentChecks(evidence[line.Binding.Service.Id], line)
                        .Select(c => new { kind = c.Key, result = Text(c.Value.Payload, "result"), at = c.Value.CreatedAt }),
                    outcomes,
                    decisions = worked ? [] : LineDecisions(line, corrections.Length != 0,
                        lines.Any(l => l.PreviousLineId == line.Id), RouteReviewable(outcomes)),
                    recordedByYou = worked,
                    waitingForBilling = evidence[line.Binding.Service.Id].Where(e => IsOpen(e, line, used))
                        .Select(e => new { e.Id, e.Kind }).ToArray()
                });
            }

            var decisions = await s.Query("""
                SELECT id,kind,event_id,payload->>'lineId',source_reference,review_note,created_by,created_at
                FROM revenue_evidence WHERE case_id=@case
                ORDER BY created_at DESC,id LIMIT 200
                """,
                r => new
                {
                    id = r.GetString(0), kind = r.GetString(1),
                    eventId = r.IsDBNull(2) ? null : r.GetString(2),
                    lineId = r.IsDBNull(3) ? null : r.GetString(3),
                    reference = r.IsDBNull(4) ? null : r.GetString(4),
                    note = r.IsDBNull(5) ? null : r.GetString(5),
                    reviewerId = r.GetString(6), at = Time(r, 7)
                }, ("case", caseId));

            s.Audit("billing_review_read", caseId, Hash(new { caseId, lines = lines.Count }), "case");
            return new
            {
                caseId, knownAt = s.Now, timeZone = time.AgencyZone.Id, currency = "USD",
                activities, lines = reviewed, decisions
            };
        }, ct);

    private static bool SameRecordedActivity(EventRow a, EventRow b) =>
        a.Id != b.Id && a.Kind == b.Kind && a.Channel == b.Channel && a.AuthorId == b.AuthorId &&
        a.ParticipantId == b.ParticipantId && a.StartTs is not null &&
        a.StartTs == b.StartTs && a.EndTs == b.EndTs;

    /// <summary>Records one decision. An exact retry returns the first result.</summary>
    public Task<object> DecideBillingReviewAsync(RepositoryIdentity identity,
        BillingReviewCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var body = command.Body ?? throw new ArgumentException("A decision is required.");
        if (!Guid.TryParseExact(command.RequestId, "N", out _) || command.ExpectedRevision < 0)
            throw new ArgumentException("Exact decision identity required.");
        var reference = Limited(body.Reference, 200);
        var note = string.IsNullOrWhiteSpace(body.Note) ? null
            : body.Note.Length > 4000 ? throw new ArgumentException("The note is too long.") : body.Note.Trim();
        var serviceId = Limited(body.ServiceId, 200);
        if (body.Kind == "split")
            return SplitAsync(identity, command, reference, note, ct);

        return ReviewTransaction<object>(identity, command.CaseId, async s =>
        {
            var hash = Hash(new { s.Identity.ActorId, command });
            var recorded = await s.Query("""
                SELECT request_hash FROM revenue_evidence WHERE id=@id
                """, r => r.IsDBNull(0) ? "" : r.GetString(0), ("id", command.RequestId + "-1"));

            ReviewEntry[] entries = [];
            if (recorded.Count == 0)
            {
                if ((await BillingServices(s, command.CaseId)).All(v => v.Id != serviceId))
                    throw new UnauthorizedAccessException("Billing service unavailable.");
                entries = body.Kind is "activity" or "duplicate"
                    ? await ActivityDecision(s, command, serviceId)
                    : [await LineDecision(s, command, serviceId, note)];
            }
            else if (recorded[0] != hash)
                throw new InvalidOperationException("Conflicting billing decision request.");

            try
            {
                // The function checks the reviewer again and writes the evidence.
                var result = await s.Scalar("""
                    SELECT eisc_billing_review_record(@actor,@case,@service,@id,@hash,CAST(@entries AS jsonb),
                        @reference,NULLIF(@note,''))::text
                    """,
                    ("actor", s.Identity.ActorId), ("case", command.CaseId), ("service", serviceId),
                    ("id", command.RequestId), ("hash", hash), ("entries", Json(entries)),
                    ("reference", reference), ("note", note ?? ""));
                return Parse<JsonElement>((string)result!);
            }
            catch (PostgresException e) when (e.SqlState == "42501")
            {
                throw new UnauthorizedAccessException("Billing review access denied.");
            }
            catch (PostgresException e) when (e.SqlState == "22023")
            {
                throw new ArgumentException("Invalid billing decision.");
            }
            catch (PostgresException e) when (e.SqlState == "23514")
            {
                throw new InvalidOperationException("Billing decision refused.");
            }
        }, ct);
    }

    // One activity about several siblings: the supervisor confirms its time once for each child and splits its
    // minutes between them. Each child's case gets its own decision, all in one transaction, whose IDs share the
    // first 30 characters of the request. The calculation counts each child's share, and the shares add up to the
    // activity's minutes, so the activity is never counted twice.
    private Task<object> SplitAsync(RepositoryIdentity identity, BillingReviewCommand command, string reference,
        string? note, CancellationToken ct)
    {
        var body = command.Body!;
        var shares = body.Shares ?? throw new ArgumentException("The shares are required.");
        if (command.ExpectedRevision != 0 || shares.Count is < 2 or > 6 ||
            shares.Any(x => x is null || string.IsNullOrWhiteSpace(x.CaseId) || string.IsNullOrWhiteSpace(x.EventId) ||
                x.Minutes < 1) ||
            shares.Select(x => x.CaseId).Distinct(StringComparer.Ordinal).Count() != shares.Count ||
            !shares.Any(x => x.CaseId == command.CaseId && x.EventId == body.EventId))
            throw new ArgumentException("One share for each child is required.");
        var group = command.RequestId[..30];

        return ReviewTransaction<object>(identity, command.CaseId, async s =>
        {
            var (time, _) = await BillingRules(s);
            var entries = new List<(string CaseId, string ServiceId, ReviewEntry[] Entries)>();
            EventRow? first = null;
            var children = new HashSet<string>(StringComparer.Ordinal);
            var replay = await s.Scalar("SELECT EXISTS (SELECT 1 FROM revenue_evidence WHERE id=@id)",
                ("id", group + "00-1")) is true;
            foreach (var share in shares)
            {
                var entry = (await CurrentEvents(s, share.CaseId!)).SingleOrDefault(e => e.Id == share.EventId)
                    ?? throw new OperationConflictException("billing_activity_changed", "The activity was corrected.");
                first ??= entry;
                if (entry.StartTs is not { } start || entry.EndTs is not { } end || end <= start || end > s.Now ||
                    (end - start).Ticks % TimeSpan.TicksPerMinute != 0)
                    throw new OperationConflictException("billing_activity_incomplete",
                        "The activity has no complete interval in whole minutes.");
                if (entry.AuthorId != first.AuthorId || entry.StartTs != first.StartTs || entry.EndTs != first.EndTs ||
                    entry.Kind != first.Kind || entry.Channel != first.Channel)
                    throw new ArgumentException("The shares must be of the same activity.");
                if (await SamePerson(s, entry.AuthorId))
                    throw new OperationConflictException("billing_own_work", "The reviewer recorded this activity.");
                var child = (string?)await s.Scalar("SELECT child_id FROM \"case\" WHERE id=@case", ("case", share.CaseId!))
                    ?? throw new UnauthorizedAccessException("Billing review access denied.");
                if (!children.Add(child))
                    throw new ArgumentException("Each share must be for another child.");
                var day = LocalDay(time, entry);
                var service = (await BillingServices(s, share.CaseId!)).FirstOrDefault(v => v.Covers(day))
                    ?? throw new OperationConflictException("billing_activity_changed",
                        "No authorized service covers the day.");
                if (!replay && (await EvidenceFor(s, share.CaseId!, service.Id, includeOwn: true))
                        .Any(e => e.Kind == "interval" && e.EventId == entry.Id))
                    throw new OperationConflictException("billing_activity_confirmed", "The activity is already confirmed.");
                entries.Add((share.CaseId!, service.Id,
                [
                    new("interval", entry.Id, null, new { start, end }),
                    new("allocation", entry.Id, null, new
                    {
                        numerator = share.Minutes, denominator = (int)(end - start).TotalMinutes, groupId = group
                    })
                ]));
            }
            if (shares.Sum(x => x.Minutes) != (int)(first!.EndTs!.Value - first.StartTs!.Value).TotalMinutes)
                throw new ArgumentException("The shares must add up to the minutes of the activity.");

            var results = new List<JsonElement>();
            try
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    var (caseId, serviceId, list) = entries[i];
                    // The function checks the reviewer's assignment on each case and writes the evidence.
                    var result = await s.Scalar("""
                        SELECT eisc_billing_review_record(@actor,@case,@service,@id,@hash,CAST(@entries AS jsonb),
                            @reference,NULLIF(@note,''))::text
                        """,
                        ("actor", s.Identity.ActorId), ("case", caseId), ("service", serviceId),
                        ("id", group + i.ToString("x2")), ("hash", Hash(new { s.Identity.ActorId, command, caseId })),
                        ("entries", Json(list)), ("reference", reference), ("note", note ?? ""));
                    results.Add(Parse<JsonElement>((string)result!));
                }
            }
            catch (PostgresException e) when (e.SqlState == "42501")
            {
                throw new UnauthorizedAccessException("Billing review access denied.");
            }
            catch (PostgresException e) when (e.SqlState == "22023")
            {
                throw new ArgumentException("Invalid billing decision.");
            }
            catch (PostgresException e) when (e.SqlState is "23514" or "23505")
            {
                throw new InvalidOperationException("Billing decision refused.");
            }
            return new { groupId = group, shares = results };
        }, ct);
    }

    private static async Task<ReviewEntry[]> ActivityDecision(Session s,
        BillingReviewCommand command, string serviceId)
    {
        var body = command.Body;
        if (command.ExpectedRevision != 0 || string.IsNullOrWhiteSpace(body.EventId))
            throw new ArgumentException("An exact activity is required.");

        var events = await CurrentEvents(s, command.CaseId);
        var entry = events.SingleOrDefault(e => e.Id == body.EventId)
            ?? throw new OperationConflictException("billing_activity_changed", "The activity was corrected.");
        if (await SamePerson(s, entry.AuthorId))
            throw new OperationConflictException("billing_own_work", "The reviewer recorded this activity.");

        var evidence = await EvidenceFor(s, command.CaseId, serviceId, includeOwn: true);
        bool Confirmed(string id) => evidence.Any(e => e.Kind == "interval" && e.EventId == id);

        if (body.Kind == "duplicate")
        {
            var canonical = events.SingleOrDefault(e => e.Id == body.CanonicalEventId);
            if (canonical is null || !SameRecordedActivity(canonical, entry))
                throw new ArgumentException("An identical activity is required.");
            if (!Confirmed(entry.Id) || !Confirmed(canonical.Id))
                throw new OperationConflictException("billing_activity_unconfirmed",
                    "Both activities need a confirmed time first.");
            if (evidence.Any(e => e.Kind == "duplicate_resolution" && (e.EventId == entry.Id ||
                    e.EventId == canonical.Id || Text(e.Payload, "canonicalEventId") == entry.Id)))
                throw new OperationConflictException("billing_activity_confirmed", "Duplicate already resolved.");
            return [new("duplicate_resolution", entry.Id, null, new { canonicalEventId = canonical.Id })];
        }

        if (entry.StartTs is not { } start || entry.EndTs is not { } end || end <= start || end > s.Now)
            throw new OperationConflictException("billing_activity_incomplete",
                "The activity has no complete interval.");
        if (Confirmed(entry.Id))
            throw new OperationConflictException("billing_activity_confirmed", "The activity is already confirmed.");

        // One child, so the whole interval counts. Shared sessions stay on hold.
        return
        [
            new("interval", entry.Id, null, new { start, end }),
            new("allocation", entry.Id, null, new { numerator = 1, denominator = 1 })
        ];
    }

    private static async Task<ReviewEntry> LineDecision(Session s, BillingReviewCommand command,
        string serviceId, string? note)
    {
        var body = command.Body;
        if (string.IsNullOrWhiteSpace(body.LineId))
            throw new ArgumentException("An exact billing line is required.");
        var line = await Load(s, command.CaseId, serviceId, body.LineId);
        if (line.Revision != command.ExpectedRevision)
            throw new OperationConflictException("billing_line_changed", "The billing line changed.");
        if (await WorkedOn(s, line.Id))
            throw new OperationConflictException("billing_own_work", "The reviewer worked on this line.");

        var events = body.Kind == "correction" ? await CurrentEvents(s, command.CaseId) : [];
        var corrections = Corrections(line, events);
        var outcomes = line.Submission is null ? (JsonElement?)null : await Outcomes(s, line);
        if (!LineDecisions(line, corrections.Length != 0, false, RouteReviewable(outcomes)).Contains(body.Kind))
            throw new OperationConflictException("billing_line_changed",
                "The billing line does not need this decision.");

        ReviewEntry Entry(object payload, string? eventId = null, DateTimeOffset? at = null) =>
            new(body.Kind!, eventId, line.Id, payload, at);

        async Task<string> Unused(string key, string kind)
        {
            var id = Limited(body.ExternalId, 200);
            if (await s.Scalar($"""
                    SELECT EXISTS (SELECT 1 FROM revenue_evidence
                        WHERE kind=@kind AND payload->>'{key}'=@id
                          AND (kind<>'submission' OR payload->>'lineId'<>@line))
                    """, ("kind", kind), ("id", id), ("line", line.Id)) is true)
                throw new OperationConflictException("billing_reference_used", "The reference is already recorded.");
            return id;
        }

        decimal Money(bool positive)
        {
            var amount = body.Amount ?? throw new ArgumentException("An amount is required.");
            return amount < 0 || (positive && amount == 0) || amount > 99999999m ||
                decimal.Round(amount, 2) != amount
                    ? throw new ArgumentException("The amount is invalid.") : amount;
        }

        DateTimeOffset? Occurred(DateTimeOffset earliest)
        {
            if (body.OccurredAt is not { } at) return null;
            if (at > s.Now) throw new ArgumentException("The time is in the future.");
            return at < earliest
                ? throw new OperationConflictException("billing_time_too_early",
                    "The time precedes the record it belongs to.")
                : at.ToUniversalTime();
        }

        switch (body.Kind)
        {
            case "eligibility":
                // Credentials are one of the separate release checks now.
                if (!body.DuplicateClear || !body.TimingClear)
                    throw new ArgumentException("Every eligibility check is required.");
                return Entry(new
                {
                    lineId = line.Id, day = line.Calculation.LocalDay,
                    authorizationVersion = line.Authorization.Version,
                    eventIds = line.Calculation.Trace.Where(t => t.Disposition == "counted")
                        .Select(t => t.EventId).ToArray(),
                    approved = true, duplicateClear = true, timingClear = true
                });

            case "release_check":
                // A failed check says what is wrong, so that it can be fixed.
                if (!ReleaseCheckKinds.Contains(body.Check) || body.Result is not ("passed" or "failed") ||
                    (body.Result == "failed" && note is null))
                    throw new ArgumentException("A check, its result and a reason for a failure are required.");
                return Entry(new
                {
                    lineId = line.Id, day = line.Calculation.LocalDay,
                    authorizationVersion = line.Authorization.Version,
                    eventIds = line.Calculation.Trace.Where(t => t.Disposition == "counted")
                        .Select(t => t.EventId).ToArray(),
                    check = body.Check, result = body.Result
                });

            case "submission":
                return Entry(new
                {
                    lineId = line.Id, submissionId = await Unused("submissionId", "submission"),
                    units = line.Calculation.Units, amount = line.Calculation.Amount,
                    authorizationVersion = line.Authorization.Version, approved = true
                });

            case "payment":
                var paid = Money(false);
                // The amount the payer allowed, when the advice shows it, is at least what it paid.
                if (body.Allowed is { } allowed && (allowed < paid || allowed > 99999999m ||
                        decimal.Round(allowed, 2) != allowed))
                    throw new ArgumentException("The allowed amount is invalid.");
                return Entry(new
                {
                    lineId = line.Id, submissionId = line.Submission!.Request.SubmissionId,
                    remittanceId = await Unused("remittanceId", "payment"),
                    amount = paid, allowed = body.Allowed, verified = true
                }, at: Occurred(line.Submission.Request.EffectiveAt));

            case "reversal":
                var taken = Money(true);
                if (taken > line.NetPaidAmount)
                    throw new OperationConflictException("billing_reversal_too_large",
                        "The reversal exceeds the recorded payments.");
                return Entry(new
                {
                    lineId = line.Id, submissionId = line.Submission!.Request.SubmissionId,
                    reversalId = await Unused("reversalId", "reversal"), amount = taken,
                    reason = note ?? throw new ArgumentException("A reason is required."), verified = true
                }, at: Occurred(line.Payments.Min(p => p.EffectiveAt)));

            case "route_review":
                // The review names the denial, and says why the day goes to municipal escrow.
                return Entry(new
                {
                    lineId = line.Id, day = line.Calculation.LocalDay,
                    outcomeId = outcomes!.Value.GetProperty("denialId").GetString(),
                    fromRoute = "medicaid", route = "municipal_escrow",
                    reason = note ?? throw new ArgumentException("A reason is required.")
                });

            case "adjustment":
                if (!RevenueLine.Dispositions.Contains(body.Disposition))
                    throw new ArgumentException("A disposition is required.");
                return Entry(new
                {
                    lineId = line.Id, revision = line.Revision, disposition = body.Disposition,
                    reason = note ?? throw new ArgumentException("A reason is required."), approved = true
                });

            default:
                var pair = corrections.SingleOrDefault(c => c.Corrected == body.EventId);
                if (pair.Corrected is null || !body.SignatureVerified || body.OccurredAt is null)
                    throw new ArgumentException("An exact signed correction is required.");
                var corrected = events.Single(e => e.Id == pair.Corrected);
                if (await SamePerson(s, corrected.AuthorId))
                    throw new OperationConflictException("billing_own_work", "The reviewer recorded this activity.");
                return Entry(new
                {
                    lineId = line.Id, previousEventId = pair.Previous, correctedEventId = pair.Corrected,
                    signerId = corrected.AuthorId, signatureVerified = true, signerAuthorized = true,
                    reviewedAfterRecording = true
                }, corrected.Id, Occurred(line.Calculation.KnownAsOf));
        }
    }
}
