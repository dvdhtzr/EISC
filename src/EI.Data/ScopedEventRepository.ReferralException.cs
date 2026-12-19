using System.Text.Json;
using EI.Data.Records;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record ReferralExceptionCommand(
    string CaseId, string IdempotencyKey, int ExpectedVersion, string Reason,
    string SourceEventId, DateOnly BeganOn, string? ClearanceEventId,
    string[] UnsuccessfulEffortEventIds);

public sealed record ReferralExceptionReceipt(int Version,
    ReferralExceptionReport Report, ReferralExceptionAttention AtAdmission);

public sealed record ReferralExceptionReviewEntry(string Id,string ReportRevisionId,string ReviewerId,
    string FindingEvidenceId,string Decision,string Finding,DateTimeOffset RecordedAt,int Version,bool SourceCurrent);

public sealed record ReferralExceptionProjection(
    ReferralExceptionReceipt[] History, bool CurrentSourceEvidence,
    ReferralExceptionAttention? CurrentAttention, ReferralExceptionReviewEntry[] Reviews);

public sealed partial class ScopedEventRepository
{
    private static bool IsReferralExceptionFact(ConfirmedFact fact) =>
        fact.Id.StartsWith("referral_exception_",StringComparison.Ordinal) ||
        fact.Id.StartsWith("referral_consent_effort_",StringComparison.Ordinal);

    private static bool IsReferralExceptionSource(EventRow row) =>
        EventMapping.ToDomain(row).ConfirmedFacts.Any(IsReferralExceptionFact);

    private static async Task ValidateReferralExceptionSourceAsync(EiscDbContext db,
        RepositoryIdentity identity,AppendEventRequest request,FollowupCommitment? followup,
        DateTimeOffset now,CancellationToken ct)
    {
        var markers=request.Facts.Where(f=>f is not null && IsReferralExceptionFact(f)).ToArray();
        var predecessor=request.PreviousEventId is { } previous
            ? await db.Events.AsNoTracking().SingleOrDefaultAsync(e=>e.CaseId==request.CaseId && e.Id==previous,ct)
            : null;
        var prior=predecessor is not null && IsReferralExceptionSource(predecessor);
        if (markers.Length==0 && !prior) return;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"eisc:browser-auth:" + identity.AgencyId},0))",ct);
        now=await db.Database.SqlQueryRaw<DateTimeOffset>(
            """SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);
        await AuthorizeAsync(db,identity,request.CaseId,now,ct);
        if (!await db.Assignments.AsNoTracking().AnyAsync(a=>a.CaseId==request.CaseId &&
            a.AgencyUserId==identity.ActorId && a.Role=="coordinator" && a.Scope=="intake" &&
            a.CreatedAt<=now && a.Start<=now && (a.End==null || a.End>now),ct) ||
            !await db.Cases.AsNoTracking().AnyAsync(c=>c.Id==request.CaseId &&
                c.AssignedCoordinatorId==identity.ActorId && c.Status=="open",ct))
            throw new UnauthorizedAccessException("Current intake assignment required for exception source.");
        if (markers.Length!=1 || request.Facts.Length!=1 ||
            markers[0].Id is not ("referral_exception_exceptional_family_circumstances" or
                "referral_exception_consent_unavailable_after_efforts" or "referral_exception_staffing_shortage" or
                "referral_exception_other" or "referral_exception_cleared" or "referral_consent_effort_unsuccessful") ||
            (markers[0].AttributedTo!="osc" && markers[0].AttributedTo!=identity.ActorId) ||
            string.IsNullOrWhiteSpace(markers[0].Text) || markers[0].Text.Length>4000 ||
            request.Papone is not null || followup is not null || request.ParticipantId is not null ||
            request.Start is not null || request.End is not null || request.SourceBlobId is not null ||
            request.BusinessEffectiveAt>now ||
            !((request.Kind=="written_update" && request.Channel=="written_update") ||
              (request.Kind=="contact_attempt" && request.Channel=="phone_attempt")))
            throw new ArgumentException("Explicit standalone referral exception source required.");
        if (request.PreviousEventId is not null && (!prior || predecessor is null || predecessor.AuthorId!=identity.ActorId ||
            predecessor.Kind!=request.Kind || predecessor.Channel!=request.Channel ||
            predecessor.BtEffectiveAt!=request.BusinessEffectiveAt ||
            EventMapping.ToDomain(predecessor).ConfirmedFacts.Single().Id!=markers[0].Id))
            throw new ArgumentException("Exception source correction must retain its exact evidence type and occurrence.");
    }

    private async Task<DateTimeOffset> AuthorizeReferralExceptionAsync(
        EiscDbContext db, RepositoryIdentity identity, string caseId, CancellationToken ct)
    {
        await InitializeAsync(db, ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({"eisc:browser-auth:" + _agencyId},0))", ct);
        var now = await db.Database.SqlQueryRaw<DateTimeOffset>(
            """SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);
        await AuthorizeAsync(db, identity, caseId, now, ct);
        if (!await db.Assignments.AsNoTracking().AnyAsync(a => a.CaseId == caseId &&
                a.AgencyUserId == identity.ActorId && a.Role == "coordinator" &&
                a.Scope == "intake" && a.CreatedAt <= now && a.Start <= now &&
                (a.End == null || a.End > now), ct) ||
            !await db.Cases.AsNoTracking().AnyAsync(c => c.Id == caseId &&
                c.AssignedCoordinatorId == identity.ActorId, ct))
            throw new UnauthorizedAccessException("Current assigned intake coordinator required.");
        return now;
    }

    private static ReferralExceptionReceipt DecodeExceptionReceipt(string json) =>
        JsonSerializer.Deserialize<ReferralExceptionReceipt>(json) ??
            throw new InvalidOperationException("Invalid referral exception receipt.");

    private static async Task<ReferralExceptionReceipt[]> ReferralExceptionHistoryAsync(
        EiscDbContext db, string caseId, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT result_json::text AS "Value" FROM referral_exception_report
            WHERE case_id={caseId} AND created_at<={now} ORDER BY version
            """).ToArrayAsync(ct);
        return rows.Select(DecodeExceptionReceipt).ToArray();
    }

    private static async Task<EventRow?> CurrentExceptionSourceAsync(EiscDbContext db,
        string caseId, string eventId, DateTimeOffset now, CancellationToken ct) =>
        await db.Events.AsNoTracking().SingleOrDefaultAsync(e => e.CaseId == caseId &&
            e.Id == eventId && e.StKnownAt <= now && e.BtEffectiveAt <= now &&
            !db.Events.Any(s => s.CaseId == caseId && s.PrevEventId == e.Id && s.StKnownAt <= now), ct);

    private static async Task<(DeadlineResult Clock, TimeZoneInfo Zone)> OriginalExceptionClockAsync(
        EiscDbContext db, string caseId, DateTimeOffset now, CancellationToken ct)
    {
        var row = await db.Cases.AsNoTracking().SingleAsync(c => c.Id == caseId, ct);
        var record = new CaseRecord(row.Id, row.ChildId, row.EiNumber, row.ReferralDate,
            row.AssignedCoordinatorId, row.Status, new RecordStamp(row.AgencyId,row.CreatedAt,row.CreatedBy));
        var knownAt = await ReferralClockKnownAtAsync(db, caseId, row.CreatedAt, now, ct);
        if (knownAt != row.CreatedAt)
            throw new InvalidOperationException("Original admitted referral clock required.");
        var clock = (await BuildReferralClockAsync(db, record, knownAt, ct))
            .Single(d => d.Activity == "referral_day_45");
        var zone = TimeZoneInfo.FindSystemTimeZoneById(
            await db.Agencies.AsNoTracking().Select(a => a.IanaTz).SingleAsync(ct));
        var task = await db.Tasks.AsNoTracking().SingleAsync(t => t.CaseId == caseId &&
            t.Kind == "referral_day_45" && t.ServiceId == null && t.CreatedAt == row.CreatedAt, ct);
        if (task.DeadlineBasis != ReferralTaskBasis(clock) || task.DueAt != ReferralTaskDue(clock,zone))
            throw new InvalidOperationException("Original referral clock mismatch.");
        return (clock,zone);
    }

    public async Task<ReferralExceptionReceipt> ReportReferralExceptionAsync(
        RepositoryIdentity identity, ReferralExceptionCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.IdempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.SourceEventId);
        ArgumentNullException.ThrowIfNull(command.UnsuccessfulEffortEventIds);
        command = command with { UnsuccessfulEffortEventIds = command.UnsuccessfulEffortEventIds.ToArray() };
        if (command.IdempotencyKey.Length>200 || command.ExpectedVersion<0 ||
            command.UnsuccessfulEffortEventIds.Length>50 ||
            command.UnsuccessfulEffortEventIds.Any(string.IsNullOrWhiteSpace) ||
            command.UnsuccessfulEffortEventIds.Distinct(StringComparer.Ordinal).Count()!=command.UnsuccessfulEffortEventIds.Length ||
            command.Reason is not ("exceptional_family_circumstances" or "consent_unavailable_after_efforts" or "staffing_shortage" or "other"))
            throw new ArgumentException("Invalid exception report request.");

        await using var db = Open(identity);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = await AuthorizeReferralExceptionAsync(db,identity,command.CaseId,ct);
        var id = Hash(new { Operation="referral_exception_report_v1",identity.AgencyId,identity.ActorId,command.IdempotencyKey });
        var requestHash = Hash(new { identity,command });
        var retainedHash = await db.Database.SqlQuery<string>($"""
            SELECT request_hash AS "Value" FROM referral_exception_report WHERE id={id}
            """).SingleOrDefaultAsync(ct);
        if (retainedHash is not null)
        {
            if (retainedHash != requestHash) throw new InvalidOperationException("Conflicting exception report request.");
            var receipt = DecodeExceptionReceipt(await db.Database.SqlQuery<string>($"""
                SELECT result_json::text AS "Value" FROM referral_exception_report WHERE id={id}
                """).SingleAsync(ct));
            AddAudit(db,identity,"referral_exception_report_replay","case",command.CaseId,requestHash,now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return receipt;
        }

        if (!await db.Cases.AsNoTracking().AnyAsync(c => c.Id==command.CaseId && c.Status=="open",ct))
            throw new InvalidOperationException("Open case required.");
        var history = await ReferralExceptionHistoryAsync(db,command.CaseId,now,ct);
        if ((history.LastOrDefault()?.Version ?? 0)!=command.ExpectedVersion)
            throw new InvalidOperationException("Stale exception report version.");
        var (clock,zone) = await OriginalExceptionClockAsync(db,command.CaseId,now,ct);
        var today = LocalDay(now,zone);

        async Task<EventRow> Source(string eventId, string factId)
        {
            var source = await CurrentExceptionSourceAsync(db,command.CaseId,eventId,now,ct);
            if (source is null || source.AuthorId!=identity.ActorId ||
                LocalDay(source.BtEffectiveAt,zone)<clock.Anchor ||
                !EventMapping.ToDomain(source).ConfirmedFacts.Any(f => f.Id==factId &&
                    (f.AttributedTo=="osc" || f.AttributedTo==identity.ActorId) &&
                    !string.IsNullOrWhiteSpace(f.Text)))
                throw new InvalidOperationException("Exact current coordinator evidence required.");
            return source;
        }
        var source = await Source(command.SourceEventId,"referral_exception_"+command.Reason);
        if (command.BeganOn>LocalDay(source.BtEffectiveAt,zone))
            throw new ArgumentException("Barrier cannot begin after its source event.");
        DateOnly? cleared = null;
        if (command.ClearanceEventId is { } clearanceId)
        {
            if (clearanceId==command.SourceEventId) throw new ArgumentException("Separate clearance evidence required.");
            cleared = LocalDay((await Source(clearanceId,"referral_exception_cleared")).BtEffectiveAt,zone);
        }
        var efforts = new List<ReferralConsentEffort>();
        foreach (var effortId in command.UnsuccessfulEffortEventIds)
        {
            var effort = await Source(effortId,"referral_consent_effort_unsuccessful");
            efforts.Add(new(command.CaseId,effort.Id,LocalDay(effort.BtEffectiveAt,zone),effort.StKnownAt,true));
        }
        var report = new ReferralExceptionReport(command.CaseId,id,identity.ActorId,command.Reason,
            source.Id,command.BeganOn,cleared,command.ClearanceEventId,now,efforts.ToArray());
        var attention = ReferralExceptionRules.Evaluate(command.CaseId,clock,today,now,report,null);
        var result = new ReferralExceptionReceipt(command.ExpectedVersion+1,report,attention);
        var json = JsonSerializer.Serialize(result);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO referral_exception_report(agency_id,id,case_id,reporter_id,version,source_event_id,
                clearance_event_id,effort_event_ids,request_hash,result_json,created_at)
            VALUES ({identity.AgencyId},{id},{command.CaseId},{identity.ActorId},{result.Version},
                {source.Id},{command.ClearanceEventId},{command.UnsuccessfulEffortEventIds},
                {requestHash},CAST({json} AS jsonb),{now})
            """,ct);
        AddAudit(db,identity,"referral_exception_report","case",command.CaseId,Hash(result),now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task<ReferralExceptionProjection> ReadReferralExceptionAsync(
        RepositoryIdentity identity,string caseId,CancellationToken ct = default)
    {
        await using var db = Open(identity);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = await AuthorizeReferralExceptionAsync(db,identity,caseId,ct);
        var history = await ReferralExceptionHistoryAsync(db,caseId,now,ct);
        var (clock,zone) = await OriginalExceptionClockAsync(db,caseId,now,ct);
        bool current = true;
        var latest = history.LastOrDefault()?.Report;
        if (latest is not null)
        {
            var ids = latest.Efforts.Select(e => e.EvidenceId)
                .Append(latest.SourceEvidenceId).Concat(latest.ClearanceEvidenceId is { } clearance
                    ? new[] { clearance } : Array.Empty<string>());
            foreach (var id in ids)
                if (await CurrentExceptionSourceAsync(db,caseId,id,now,ct) is null) current=false;
        }
        var json = await db.Database.SqlQuery<string>($"""
            SELECT eisc_referral_exception_review_projection({caseId},{identity.ActorId})::text AS "Value"
            """).SingleAsync(ct);
        var reviews = JsonSerializer.Deserialize<ReferralExceptionReviewEntry[]>(json) ??
            throw new InvalidOperationException("Invalid independent review history.");
        var entry = reviews.LastOrDefault(r => r.ReportRevisionId == latest?.RevisionId && r.RecordedAt<=now);
        var review = entry is { SourceCurrent:true } ? new ReferralExceptionReview(caseId,entry.ReportRevisionId,
            entry.ReviewerId,entry.FindingEvidenceId,entry.RecordedAt,entry.Decision) : null;
        var today = LocalDay(now,zone);
        var attention = current ? ReferralExceptionRules.Evaluate(caseId,clock,today,now,latest,review)
            : new ReferralExceptionAttention(clock,today>clock.Due,"source_revision_hold",false,true);
        var result = new ReferralExceptionProjection(history,current,attention,reviews);
        AddAudit(db,identity,"referral_exception_read","case",caseId,Hash(result),now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }
}
