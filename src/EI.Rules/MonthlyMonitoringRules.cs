using System.Globalization;
using System.Text.Json.Serialization;

namespace EI.Rules;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MonitoringServiceBinding(
    string ServiceId,
    string PlanId,
    int PlanVersion,
    string? AuthorizationId,
    int? AuthorizationVersion);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MonitoringServiceResponse(
    MonitoringServiceBinding Binding,
    string Delivery,
    string MissedVisits,
    string Satisfaction,
    string? ReportedFacts);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MonitoringConcernResolution(
    string ConcernId,
    string ReportedResolution);

public sealed record MonitoringConcern(
    string Id,
    string Question,
    int OpenedVersion,
    DateTimeOffset OpenedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MonthlyMonitoringBody(
    string ContactOutcome,
    string? ParticipantId,
    DateTimeOffset ReportedAt,
    string ContactFacts,
    MonitoringServiceResponse[] Services,
    string? DailyRoutines,
    string? FamilyStrategies,
    string? RequestedSupport,
    string? PendingServices,
    string? PreschoolPlanning,
    string? CoordinationConcerns,
    string? NewConcern,
    MonitoringConcernResolution[] Resolutions,
    DateOnly NextContactOn,
    string NextContactBasis);

public sealed record MonthlyMonitoringResult(
    int Version,
    DateOnly ReportMonth,
    string OwnerId,
    string SourceEventId,
    DateTimeOffset KnownAt,
    MonitoringServiceBinding[] Roster,
    MonthlyMonitoringBody Report,
    MonitoringConcern[] OpenConcerns);

public sealed record MonitoringPlanIdentity(
    string PlanId,int Version);

public sealed record MonitoringRosterSelection(
    string Status,
    MonitoringServiceBinding[] Roster);

public sealed record MonthlyMonitoringProjection(
    int Version,
    DateOnly CurrentMonth,
    string Status,
    bool SourceReviewRequired,
    MonthlyMonitoringResult? CurrentConversation,
    DateOnly? NextContactOn,
    string? NextContactBasis,
    string? NextContactOwnerId,
    bool NextContactOverdue,
    MonitoringConcern[] OpenConcerns,
    MonthlyMonitoringResult[] History,
    MonitoringServiceBinding[] CurrentRoster,
    string RosterStatus);

public static class MonthlyMonitoringRules
{
    private static bool Text(string? value,int maximum) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length<=maximum &&
        value==value.Trim() &&
        !value.Any(char.IsControl);

    private static bool OptionalText(string? value,int maximum) =>
        value is null || Text(value,maximum);

    public static DateOnly Month(DateOnly date) =>
        new(date.Year,date.Month,1);

    public static MonitoringRosterSelection SelectRoster(
        IEnumerable<MonitoringPlanIdentity> effectivePlans,
        IEnumerable<MonitoringServiceBinding> recordedServices)
    {
        var services=recordedServices
            .OrderBy(s=>s.ServiceId,StringComparer.Ordinal)
            .ToArray();

        var plans=effectivePlans
            .GroupBy(p=>p.PlanId,StringComparer.Ordinal)
            .Select(g=>g.MaxBy(p=>p.Version)!)
            .ToArray();

        if (plans.Length!=1)
            return new(
                plans.Length==0
                    ? "effective_plan_missing"
                    : "effective_plan_ambiguous",
                services);

        var selected=plans[0];

        return new("current_plan",
            services.Where(s=>
                s.PlanId==selected.PlanId &&
                s.PlanVersion==selected.Version)
                .ToArray());
    }

    public static bool ExactRoster(
        IEnumerable<MonitoringServiceBinding> expected,
        IEnumerable<MonitoringServiceBinding> supplied) =>
        expected.OrderBy(s=>s.ServiceId,StringComparer.Ordinal)
            .SequenceEqual(
                supplied.OrderBy(s=>s.ServiceId,StringComparer.Ordinal));

    public static void Validate(
        MonthlyMonitoringBody body,
        MonitoringServiceBinding[] roster,
        DateOnly occurrence,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(body);

        if (body.ContactOutcome is not ("conversation" or "attempt") ||
            body.ReportedAt==default ||
            body.ReportedAt>now ||
            !Text(body.ContactFacts,2000) ||
            body.NextContactOn==default ||
            body.NextContactOn<occurrence ||
            !Text(body.NextContactBasis,500) ||
            body.Services is null ||
            body.Resolutions is null ||
            body.Resolutions.Length>100)
            throw new ArgumentException(
                "Actual contact facts and explicit follow-up required.");

        var familyAnswers=new[]
        {
            body.DailyRoutines,
            body.FamilyStrategies,
            body.RequestedSupport,
            body.PendingServices,
            body.PreschoolPlanning,
            body.CoordinationConcerns
        };

        if (body.ContactOutcome=="attempt")
        {
            if (body.ParticipantId is not null ||
                body.Services.Length!=0 ||
                familyAnswers.Any(a=>a is not null) ||
                body.NewConcern is not null ||
                body.Resolutions.Length!=0)
                throw new ArgumentException(
                    "Unanswered attempts cannot contain family responses.");

            return;
        }

        if (!Text(body.ParticipantId,200) ||
            familyAnswers.Any(a=>!OptionalText(a,2000)) ||
            !OptionalText(body.NewConcern,1000))
            throw new ArgumentException(
                "Invalid reported family response.");

        if (body.Services.Any(s=>s is null || s.Binding is null))
            throw new ArgumentException("Invalid service response.");

        if (!ExactRoster(roster,body.Services.Select(s=>s.Binding)))
            throw new InvalidOperationException(
                "Service roster or authority version changed.");

        foreach (var response in body.Services)
        {
            if (response.Delivery is not (
                    "receiving" or "waiting" or "interrupted" or
                    "uncertain" or "not_discussed") ||
                response.MissedVisits is not (
                    "reported_none" or "reported_missed" or
                    "not_discussed") ||
                response.Satisfaction is not (
                    "satisfied" or "concern_reported" or
                    "mixed" or "not_discussed") ||
                !OptionalText(response.ReportedFacts,2000))
                throw new ArgumentException(
                    "Invalid service monitoring response.");

            if ((response.Delivery!="not_discussed" ||
                 response.MissedVisits!="not_discussed" ||
                 response.Satisfaction!="not_discussed") &&
                !Text(response.ReportedFacts,2000))
                throw new ArgumentException(
                    "Actual reported service facts required.");
        }

        if (body.Resolutions.Any(r=>
                r is null ||
                !Text(r.ConcernId,100) ||
                !Text(r.ReportedResolution,1000)) ||
            body.Resolutions.Select(r=>r.ConcernId)
                .Distinct(StringComparer.Ordinal).Count()
                    !=body.Resolutions.Length)
            throw new ArgumentException(
                "Exact concern and reported resolution required.");
    }

    public static MonitoringConcern[] AdvanceConcerns(
        MonitoringConcern[] previous,
        MonthlyMonitoringBody report,
        int version)
    {
        if (report.ContactOutcome=="attempt")
        {
            if (report.Resolutions.Length!=0 ||
                report.NewConcern is not null)
                throw new InvalidOperationException(
                    "Attempt cannot resolve family concerns.");

            return previous.ToArray();
        }

        var concerns=previous.ToDictionary(
            item=>item.Id,StringComparer.Ordinal);

        foreach (var resolution in report.Resolutions)
        {
            if (!concerns.Remove(resolution.ConcernId))
                throw new InvalidOperationException(
                    "Resolved concern is not currently outstanding.");
        }

        if (report.NewConcern is string question)
        {
            var id="concern-"+version.ToString(
                CultureInfo.InvariantCulture);

            concerns.Add(id,new MonitoringConcern(
                id,question,version,report.ReportedAt));
        }

        return concerns.Values
            .OrderBy(item=>item.OpenedVersion).ToArray();
    }

    public static MonthlyMonitoringProjection Project(
        IEnumerable<MonthlyMonitoringResult> reports,
        MonitoringServiceBinding[] roster,
        DateOnly businessDate,
        bool sourceReviewRequired,
        string rosterStatus="current_plan")
    {
        var history=reports.OrderByDescending(r=>r.Version).ToArray();

        var latest=history.FirstOrDefault();

        var conversation=history.FirstOrDefault(r=>
            r.Report.ContactOutcome=="conversation");

        var month=Month(businessDate);

        var current=conversation?.ReportMonth==month
            ? conversation : null;

        var rosterCurrent=current is not null &&
            ExactRoster(roster,current.Roster);

        var complete=rosterCurrent &&
            current!.Report.Services.All(item=>
                item.Delivery!="not_discussed" &&
                item.MissedVisits!="not_discussed" &&
                item.Satisfaction!="not_discussed") &&
            current.Report.DailyRoutines is not null &&
            current.Report.FamilyStrategies is not null &&
            current.Report.RequestedSupport is not null &&
            current.Report.PendingServices is not null &&
            current.Report.PreschoolPlanning is not null &&
            current.Report.CoordinationConcerns is not null;

        // Attempts can introduce an earlier retry date but
        // cannot postpone an existing contact commitment.
        var next=history.Where(r=>
                conversation is null ||
                r.Version>=conversation.Version)
            .OrderBy(r=>r.Report.NextContactOn)
            .ThenBy(r=>r.Version)
            .FirstOrDefault();

        var status=sourceReviewRequired
            ? "source_review_required"
            : rosterStatus!="current_plan"
                ? "plan_roster_review_required"
            : current is null
                ? "current_month_conversation_missing"
                : !rosterCurrent
                    ? "service_roster_changed"
                    : complete
                        ? "current_month_responses_recorded"
                        : "current_month_questions_outstanding";

        return new(
            latest?.Version ?? 0,
            month,status,sourceReviewRequired,
            current,
            next?.Report.NextContactOn,
            next?.Report.NextContactBasis,
            next?.OwnerId,
            next is not null &&
                next.Report.NextContactOn<businessDate,
            latest?.OpenConcerns ?? [],
            history,roster,rosterStatus);
    }
}
