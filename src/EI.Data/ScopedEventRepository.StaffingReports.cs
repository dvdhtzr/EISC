using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using EI.Data.Records;
using EI.Domain;
using EI.Rules;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StaffingPreferenceBody(
    string ParticipantId, string Note, DateTimeOffset ReportedAt,
    string[] AllowedModes, string[] AllowedLocations,
    WeeklyStaffingSlot[] Availability, string RequiredLanguage,
    bool ConstraintsConfirmed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StaffingOfferBody(
    string AuthorizationId, int AuthorizationVersion,
    string? PractitionerId, string Mode, string Location,
    string[] Languages, WeeklyStaffingSlot[] Visits,
    DateOnly AvailableFrom, DateTimeOffset ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StaffingReportBody(
    string Operation, string? ParticipantId, string Note,
    DateTimeOffset ReportedAt, StaffingOfferBody? Offer,
    int? OfferRevision, string? Choice);

public sealed record StaffingPreferenceCommand(
    string CaseId, string ServiceId, string IdempotencyKey,
    int ExpectedVersion, StaffingPreferenceBody Body);

public sealed record StaffingReportCommand(
    string CaseId, string ServiceId, string IdempotencyKey,
    int ExpectedVersion, StaffingReportBody Body);

public sealed record StaffingPreferenceResult(
    int Version, string ParticipantId, DateTimeOffset KnownAt,
    FamilyStaffingPreferences Preferences);

public sealed record StaffingOfferProjection(
    int Revision, ReportedStaffingOffer Offer,
    StaffingOfferMatch Match, bool Current, bool SourceCurrent,
    string Response, bool CanRespond);

public sealed record StaffingReportProjection(
    int PreferenceVersion, StaffingPreferenceResult? Preference,
    bool PreferenceRequiresReview, StaffingOfferProjection[] Offers,
    StaffingCoverage Coverage);

public sealed partial class ScopedEventRepository
{
    private static bool StaffingText(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value) && value.Length<=max &&
        value==value.Trim() && !value.Any(char.IsControl);

    private static bool StaffingTokens(string[]? values) =>
        values is not null && values.Length<=20 &&
        values.All(v => StaffingText(v,100)) &&
        values.Distinct(StringComparer.Ordinal).Count()==values.Length;

    private static bool StaffingSlots(WeeklyStaffingSlot[]? slots) =>
        slots is not null && slots.Length<=42 &&
        slots.All(s => s is not null && Enum.IsDefined(s.Day) && s.End>s.Start);

    private static void RequireStaffingReport(
        string note, DateTimeOffset reportedAt, DateTimeOffset now)
    {
        if (!StaffingText(note,2000) || reportedAt==default || reportedAt>now)
            throw new ArgumentException("Actual report and occurrence time required.");
    }

    // Case-linked, verified speaker, not a determination of legal decision rights.
    private static async Task RequireFamilySpeakerAsync(
        EiscDbContext db,string caseId,string participantId,
        DateTimeOffset now,CancellationToken ct)
    {
        if (!StaffingText(participantId,200) ||
            !await db.People.AsNoTracking().AnyAsync(p =>
                p.Id==participantId && p.Kind=="parent" && p.VerifiedIdentity,ct) ||
            !await db.Events.AsNoTracking().AnyAsync(e =>
                e.CaseId==caseId && e.ParticipantId==participantId &&
                e.StKnownAt<=now && e.BtEffectiveAt<=now &&
                !db.Events.Any(s => s.CaseId==caseId && s.PrevEventId==e.Id),ct))
            throw new UnauthorizedAccessException("Case-linked family speaker required.");
    }

    private static async Task<EventRow> AddStaffingSourceAsync(
        EiscDbContext db,RepositoryIdentity identity,string caseId,
        string eventId,string kind,string? participantId,
        ConfirmedFact[] facts,DateTimeOffset reportedAt,
        DateTimeOffset now,CancellationToken ct)
    {
        var value=new CaseEvent(eventId,caseId,kind,identity.ActorId,
            participantId,"written_update",null,null,facts,null,
            reportedAt,now,null,new RecordStamp(identity.AgencyId,now,identity.ActorId));
        db.Events.Add(EventMapping.ToRow(value));
        await db.SaveChangesAsync(ct);
        return await db.Events.AsNoTracking().SingleAsync(e => e.Id==eventId,ct);
    }

    private static async Task<StaffingPreferenceResult?> ReadStaffingPreferenceAsync(
        EiscDbContext db,string caseId,string serviceId,CancellationToken ct)
    {
        var json=await db.Database.SqlQuery<string>($"""
            SELECT result_json::text AS "Value" FROM staffing_preference
            WHERE case_id={caseId} AND service_id={serviceId}
            ORDER BY version DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        return json is null ? null : JsonSerializer.Deserialize<StaffingPreferenceResult>(json)
            ?? throw new InvalidOperationException("Invalid preference history.");
    }

    private static Task<bool> StaffingSourceCurrentAsync(
        EiscDbContext db,string caseId,string sourceId,DateTimeOffset now,CancellationToken ct) =>
        db.Events.AsNoTracking().AnyAsync(e => e.Id==sourceId && e.CaseId==caseId &&
            e.StKnownAt<=now && e.BtEffectiveAt<=now &&
            !db.Events.Any(s => s.CaseId==caseId && s.PrevEventId==e.Id && s.StKnownAt<=now),ct);

    public async Task<StaffingPreferenceResult> RecordStaffingPreferenceAsync(
        RepositoryIdentity identity,StaffingPreferenceCommand command,CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var body=command.Body;
        ArgumentNullException.ThrowIfNull(body);
        if (!StaffingText(command.IdempotencyKey,200) || command.ExpectedVersion<0 ||
            !body.ConstraintsConfirmed || !StaffingTokens(body.AllowedModes) ||
            !StaffingTokens(body.AllowedLocations) || !StaffingSlots(body.Availability) ||
            body.RequiredLanguage is null ||
            (body.RequiredLanguage.Length!=0 && !StaffingText(body.RequiredLanguage,100)))
            throw new ArgumentException("Explicit valid family constraints required.");

        await using var db=Open(identity);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var now=await InitializeAsync(db,ct);
        await AuthorizeAsync(db,identity,command.CaseId,now,ct);
        if (!await HasDocumentScopeAsync(db,identity,command.CaseId,"staffing",now,ct) ||
            !await db.Services.AsNoTracking().AnyAsync(s => s.Id==command.ServiceId &&
                s.CaseId==command.CaseId && s.Discipline!="service_coordination" && s.CreatedAt<=now,ct))
            throw new UnauthorizedAccessException("Staffing service scope required.");

        var receipt=Hash(new { operation="staffing_preference_v1",identity.AgencyId,
            identity.ActorId,command.IdempotencyKey });
        var request=Hash(new { identity,command });
        var old=await db.Database.SqlQuery<string>($"""
            SELECT request_hash AS "Value" FROM staffing_preference WHERE id={receipt}
            """).SingleOrDefaultAsync(ct);
        if (old is not null)
        {
            if (old!=request) throw new InvalidOperationException("Conflicting preference request.");
            var retained=await db.Database.SqlQuery<string>($"""
                SELECT result_json::text AS "Value" FROM staffing_preference WHERE id={receipt}
                """).SingleAsync(ct);
            AddAudit(db,identity,"staffing_preference_replay","service",command.ServiceId,request,now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return JsonSerializer.Deserialize<StaffingPreferenceResult>(retained)
                ?? throw new InvalidOperationException("Invalid preference receipt.");
        }

        RequireStaffingReport(body.Note,body.ReportedAt,now);
        if (!await db.Cases.AnyAsync(c => c.Id==command.CaseId && c.Status=="open",ct))
            throw new InvalidOperationException("Open case required.");
        await RequireFamilySpeakerAsync(db,command.CaseId,body.ParticipantId,now,ct);
        var previous=await ReadStaffingPreferenceAsync(db,command.CaseId,command.ServiceId,ct);
        if ((previous?.Version ?? 0)!=command.ExpectedVersion)
            throw new InvalidOperationException("Preference version changed.");
        if (previous is not null)
        {
            var prior=await db.Events.AsNoTracking().SingleAsync(e =>
                e.Id==previous.Preferences.SourceEventId,ct);
            if (body.ReportedAt<prior.BtEffectiveAt)
                throw new InvalidOperationException("Preference report predates retained report.");
        }
        var source=await AddStaffingSourceAsync(db,identity,command.CaseId,receipt[..32],
            "staffing_preferences_reported",body.ParticipantId,
            [new("service:"+command.ServiceId,"Service-specific family preference report","osc"),
             new("reported-preferences",body.Note,"parent")],body.ReportedAt,now,ct);
        var result=new StaffingPreferenceResult(checked(command.ExpectedVersion+1),
            body.ParticipantId,source.StKnownAt,new FamilyStaffingPreferences(
                command.CaseId,command.ServiceId,source.Id,body.AllowedModes,
                body.AllowedLocations,body.Availability,body.RequiredLanguage));
        var json=JsonSerializer.Serialize(result);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO staffing_preference(agency_id,id,case_id,service_id,version,
                evidence_event_id,request_hash,result_json,created_at)
            VALUES ({identity.AgencyId},{receipt},{command.CaseId},{command.ServiceId},
                {result.Version},{source.Id},{request},CAST({json} AS jsonb),{source.StKnownAt})
            """,ct);
        AddAudit(db,identity,"record_staffing_preference","service",command.ServiceId,request,source.StKnownAt);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    public Task<StaffingActionResult> RecordStaffingReportAsync(
        RepositoryIdentity identity,StaffingReportCommand command,CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Body);
        var eventId=Hash(new { operation="staffing_report_source_v1",identity.AgencyId,
            identity.ActorId,command.IdempotencyKey })[..32];
        return ExecuteStaffingActionCoreAsync(identity,new StaffingActionCommand(
            command.CaseId,command.ServiceId,command.Body.Operation,eventId,
            command.IdempotencyKey,command.ExpectedVersion.ToString(CultureInfo.InvariantCulture)),
            command.Body,ct);
    }

    private static async Task<Dictionary<int,string>> ReadActiveOffersAsync(
        EiscDbContext db,string caseId,string serviceId,
        DateTimeOffset now,CancellationToken ct)
    {
        var rows=await db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object(
                'Revision',revision,
                'Operation',operation,
                'State',state,
                'ProviderId',provider_id,
                'ResponseOfferRevision',response_offer_revision,
                'Structured',offer_json IS NOT NULL,
                'PreserveSelectedOnReplacement',
                    operation='open_replacement_search'
                    AND EXISTS (
                        SELECT 1 FROM staffing_delivery_report d
                        WHERE d.agency_id=a.agency_id
                          AND d.case_id=a.case_id
                          AND d.service_id=a.service_id
                          AND d.offer_revision IS NOT NULL
                          AND d.operation IN (
                              'provider_departure','missed_start')
                          AND d.created_at<a.created_at)
                    AND NOT EXISTS (
                        SELECT 1 FROM staffing_delivery_report d
                        WHERE d.agency_id=a.agency_id
                          AND d.case_id=a.case_id
                          AND d.service_id=a.service_id
                          AND d.offer_revision IS NULL
                          AND d.operation IN (
                              'provider_departure','interruption')
                          AND d.created_at<a.created_at)
            )::text AS "Value"
            FROM staffing_action a
            WHERE case_id={caseId} AND service_id={serviceId}
              AND created_at<={now}
            ORDER BY revision
            """).ToArrayAsync(ct);

        var active=StaffingCoverageRules.ActiveOffers(rows.Select(row =>
            JsonSerializer.Deserialize<StaffingLedgerRevision>(row)
                ?? throw new InvalidOperationException(
                    "Invalid staffing offer lineage.")));

        var departures=await db.Database.SqlQuery<int>($"""
            SELECT offer_revision AS "Value"
            FROM staffing_delivery_report
            WHERE case_id={caseId} AND service_id={serviceId}
              AND offer_revision IS NOT NULL
              AND operation='provider_departure'
              AND created_at<={now}
            """).ToArrayAsync(ct);

        foreach (var revision in departures)
            active.Remove(revision);

        return active;
    }

    private static async Task<ReportedStaffingOffer?> ReadStructuredOfferAsync(
        EiscDbContext db,string caseId,string serviceId,int revision,CancellationToken ct)
    {
        var json=await db.Database.SqlQuery<string>($"""
            SELECT coalesce(offer_json::text,'') AS "Value" FROM staffing_action
            WHERE case_id={caseId} AND service_id={serviceId} AND revision={revision}
            """).SingleOrDefaultAsync(ct);
        return string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<ReportedStaffingOffer>(json)
            ?? throw new InvalidOperationException("Invalid structured offer.");
    }

    private static async Task<(EventRow Source,ReportedStaffingOffer? Offer)> AddStaffingReportAsync(
        EiscDbContext db,RepositoryIdentity identity,StaffingActionCommand command,
        StaffingReportBody body,ServiceRow service,StaffingActionResult? previous,
        string kind,DateTimeOffset now,CancellationToken ct)
    {
        RequireStaffingReport(body.Note,body.ReportedAt,now);
        var row=await db.Cases.AsNoTracking().SingleAsync(c => c.Id==command.CaseId,ct);
        if (row.Status!="open") throw new InvalidOperationException("Open case required.");
        var zone=TimeZoneInfo.FindSystemTimeZoneById(await db.Agencies.AsNoTracking()
            .Select(a => a.IanaTz).SingleAsync(ct));
        var date=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now,zone).DateTime);
        var planning=await ReadStaffingPlanningAsync(db,service,true,date,now,ct);
        if (!planning.CanPrepareStaffing)
            throw new InvalidOperationException("Current service authority required.");

        var facts=new List<ConfirmedFact> { new("service:"+service.Id,"Reported staffing activity","osc") };
        ReportedStaffingOffer? offer=null;
        switch (body.Operation)
        {
            case "open_search":
            case "open_replacement_search":
                if (body.ParticipantId is not null || body.Offer is not null ||
                    body.OfferRevision is not null || body.Choice is not null)
                    throw new ArgumentException("Search records coordinator activity only.");
                facts.Add(new(body.Operation=="open_search" ? "search-reason" : "replacement_required",
                    body.Note,"osc"));
                break;
            case "record_offer":
                var input=body.Offer;
                if (input is null || !StaffingText(body.ParticipantId,200) ||
                    body.OfferRevision is not null || body.Choice is not null ||
                    !StaffingText(input.Mode,100) || !StaffingText(input.Location,100) ||
                    !StaffingTokens(input.Languages) || !StaffingSlots(input.Visits) ||
                    input.Visits.Length==0 || input.ExpiresAt<=body.ReportedAt ||
                    input.AvailableFrom==default || input.AuthorizationId!=planning.AuthorizationId ||
                    input.AuthorizationVersion!=planning.AuthorizationVersion)
                    throw new ArgumentException("Exact reported offer and current authority required.");
                if (input.PractitionerId is not null &&
                    (!StaffingText(input.PractitionerId,200) ||
                     !await db.People.AsNoTracking().AnyAsync(p =>
                        p.Id==input.PractitionerId && p.Kind=="staff" && p.VerifiedIdentity,ct)))
                    throw new ArgumentException("Known practitioner reference or unknown required.");
                for (var i=0;i<input.Visits.Length;i++)
                    for (var j=i+1;j<input.Visits.Length;j++)
                        if (input.Visits[i].Day==input.Visits[j].Day &&
                            input.Visits[i].Start<input.Visits[j].End &&
                            input.Visits[j].Start<input.Visits[i].End)
                            throw new ArgumentException("Offer slots overlap.");
                offer=new ReportedStaffingOffer(command.CaseId,service.Id,input.AuthorizationId,
                    input.AuthorizationVersion,command.EvidenceEventId,body.ParticipantId!,
                    input.PractitionerId,input.Mode,input.Location,input.Languages,input.Visits,
                    input.AvailableFrom,body.ReportedAt.ToUniversalTime(),input.ExpiresAt.ToUniversalTime());
                facts.Add(new("provider:"+body.ParticipantId,body.Note,"staffer"));
                break;
            case "record_family_choice":
                if (body.Offer is not null || body.Choice is not ("accept" or "decline") ||
                    previous is null || body.OfferRevision is not int responseRevision)
                    throw new InvalidOperationException("Exact current structured offer required.");

                var active=await ReadActiveOffersAsync(
                    db,command.CaseId,service.Id,now,ct);

                if (!active.TryGetValue(responseRevision,out var responseState) ||
                    responseState!="pending")
                    throw new InvalidOperationException(
                        "Offer is superseded or already has a family response.");

                var target=await ReadStructuredOfferAsync(
                    db,command.CaseId,service.Id,responseRevision,ct);

                if (target is null || !await StaffingSourceCurrentAsync(
                        db,command.CaseId,target.SourceEventId,now,ct))
                    throw new InvalidOperationException(
                        "Current offer source required.");

                await RequireFamilySpeakerAsync(
                    db,command.CaseId,body.ParticipantId ?? "",now,ct);

                facts.Add(new("provider:"+target.ProviderId,body.Note,"parent"));
                facts.Add(new("choice:"+body.Choice,"Reported family response; not clinical approval","parent"));
                facts.Add(new("offer-revision",responseRevision.ToString(CultureInfo.InvariantCulture),"osc"));
                break;
            default: throw new ArgumentException("Unknown reported staffing operation.");
        }
        var source=await AddStaffingSourceAsync(db,identity,command.CaseId,command.EvidenceEventId,
            kind,body.ParticipantId,facts.ToArray(),body.ReportedAt,now,ct);
        return (source,offer);
    }

    private static async Task<StaffingReportProjection> ReadStaffingReportsAsync(
        EiscDbContext db,ServiceRow service,StaffingPlanningSnapshot planning,
        StaffingHistoryState history,DateTimeOffset now,CancellationToken ct)
    {
        var preference=await ReadStaffingPreferenceAsync(db,service.CaseId,service.Id,ct);
        var review=preference is not null && !await StaffingSourceCurrentAsync(
            db,service.CaseId,preference.Preferences.SourceEventId,now,ct);
        var need=new StaffingScheduleRequirement(service.CaseId,service.Id,
            planning.AuthorizationId ?? "",planning.AuthorizationVersion ?? 0,
            planning.CurrentWeeklyVisits ?? 0,service.DurationMinutes,service.Mode,service.Location,
            planning.CanPrepareStaffing,planning.AuthorizationStartOn ?? default,
            planning.AuthorizationEndOn ?? default);
        var revisions=await db.Database.SqlQuery<int>($"""
            SELECT revision AS "Value" FROM staffing_action
            WHERE case_id={service.CaseId} AND service_id={service.Id}
                AND offer_json IS NOT NULL ORDER BY revision DESC
            """).ToArrayAsync(ct);
        var active=await ReadActiveOffersAsync(
            db,service.CaseId,service.Id,now,ct);
        var offers=new List<StaffingOfferProjection>();
        foreach (var revision in revisions)
        {
            var offer=await ReadStructuredOfferAsync(db,service.CaseId,service.Id,revision,ct)
                ?? throw new InvalidOperationException("Offer detail missing.");
            var sourceCurrent=await StaffingSourceCurrentAsync(db,service.CaseId,offer.SourceEventId,now,ct);
            var response=active.GetValueOrDefault(revision,"historical");
            var current = !history.RequiresReview && sourceCurrent &&
                response is "pending" or "selected";
            var match=sourceCurrent && !history.RequiresReview
                ? StaffingOfferRules.Evaluate(need,review ? null : preference?.Preferences,
                    offer,planning.BusinessDate,now)
                : new StaffingOfferMatch("source_review_required",null,null,
                    !string.IsNullOrWhiteSpace(offer.PractitionerId));
            offers.Add(new StaffingOfferProjection(
                revision,offer,match,current,sourceCurrent,response,
                current && response=="pending"));
        }

        var coverage=StaffingCoverageRules.Calculate(
            need with {
                AuthorityCurrent=need.AuthorityCurrent && !history.RequiresReview
            },
            review ? null : preference?.Preferences,
            offers.Where(o=>o.Current).Select(o=>
                new StaffingCoverageCandidate(
                    o.Offer,o.Response=="selected")),
            planning.BusinessDate,now);

        return new StaffingReportProjection(
            preference?.Version ?? 0,preference,review,
            offers.ToArray(),coverage);
    }
}
