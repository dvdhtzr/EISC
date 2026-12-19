namespace EI.Rules;

public sealed record StaffingLedgerRevision(
    int Revision,
    string Operation,
    string State,
    string? ProviderId,
    int? ResponseOfferRevision,
    bool Structured,
    bool PreserveSelectedOnReplacement=false);

public sealed record StaffingCoverageCandidate(
    ReportedStaffingOffer Offer,
    bool Selected);

public sealed record StaffingCoverage(
    string Status,
    int? PotentialVisits,
    int? RemainingPotentialVisits,
    int? FamilySelectedVisits,
    int? RemainingSelectedVisits,
    bool CompetingSlots,
    int UnidentifiedPractitionerOffers,
    DateOnly? CommonAvailableFrom);

public static class StaffingCoverageRules
{
    // Each provider retains one active offer revision.
    // A replacement search explicitly starts a new search cycle.
    public static Dictionary<int,string> ActiveOffers(
        IEnumerable<StaffingLedgerRevision> revisions)
    {
        var active = new Dictionary<string,(int Revision,string Response)>(
            StringComparer.Ordinal);

        StaffingLedgerRevision? prior = null;

        foreach (var row in revisions.OrderBy(r => r.Revision))
        {
            switch (row.Operation)
            {
                case "open_search":
                    active.Clear();
                    break;

                case "open_replacement_search":
                    if (!row.PreserveSelectedOnReplacement)
                    {
                        active.Clear();
                    }
                    else
                    {
                        // Retain unrelated selected offers, but
                        // reestablish pending capacity leads.
                        foreach (var provider in active
                            .Where(pair=>pair.Value.Response!="selected")
                            .Select(pair=>pair.Key).ToArray())
                            active.Remove(provider);
                    }
                    break;

                case "record_offer":
                    if (!row.Structured || row.ProviderId is null)
                    {
                        // Legacy unstructured operations cannot establish
                        // concurrent structured capacity.
                        active.Clear();
                    }
                    else
                    {
                        active[row.ProviderId] = (row.Revision,"pending");
                    }
                    break;

                case "record_family_choice":
                    // Older B2 receipts had no dedicated response link.
                    // Their exact contract permitted only an immediate
                    // response to the preceding structured offer.
                    var target = row.ResponseOfferRevision ??
                        (prior is { Structured:true, Operation:"record_offer" } &&
                         prior.ProviderId==row.ProviderId &&
                         prior.Revision+1==row.Revision
                            ? prior.Revision : 0);

                    if (row.ProviderId is not null &&
                        active.TryGetValue(row.ProviderId,out var current) &&
                        current.Revision==target &&
                        current.Response=="pending" &&
                        row.State is "choice_reported" or "offer_declined")
                    {
                        active[row.ProviderId] = (
                            target,row.State=="choice_reported"
                                ? "selected" : "declined");
                    }
                    else
                    {
                        // Unknown historical relationship must not be
                        // interpreted as retained usable capacity.
                        active.Clear();
                    }
                    break;

                default:
                    active.Clear();
                    break;
            }

            prior=row;
        }

        return active.Values.ToDictionary(
            value=>value.Revision,value=>value.Response);
    }

    public static StaffingCoverage Calculate(
        StaffingScheduleRequirement need,
        FamilyStaffingPreferences? preferences,
        IEnumerable<StaffingCoverageCandidate> candidates,
        DateOnly businessDate,
        DateTimeOffset now)
    {
        if (!need.AuthorityCurrent ||
            need.WeeklyVisits<=0 ||
            preferences is null ||
            preferences.CaseId!=need.CaseId ||
            preferences.ServiceId!=need.ServiceId)
            return new("review_required",null,null,null,null,
                false,0,null);

        var eligible=candidates.Where(candidate =>
            StaffingOfferRules.Evaluate(
                need,preferences,candidate.Offer,businessDate,now)
                .MatchingVisits is > 0).ToArray();

        var potential=Count(
            need,preferences,eligible,businessDate,now);

        var selected=Count(
            need,preferences,eligible.Where(c=>c.Selected).ToArray(),
            businessDate,now);

        var unknown=eligible.Count(c =>
            string.IsNullOrWhiteSpace(c.Offer.PractitionerId));

        return new StaffingCoverage(
            potential.Count==0 ? "no_matching_capacity" :
            potential.Count<need.WeeklyVisits ? "partial_potential" :
            "full_potential",
            potential.Count,
            need.WeeklyVisits-potential.Count,
            selected.Count,
            need.WeeklyVisits-selected.Count,
            potential.Competing || selected.Competing,
            unknown,
            potential.From);
    }

    private static (int Count,bool Competing,DateOnly? From) Count(
        StaffingScheduleRequirement need,
        FamilyStaffingPreferences preferences,
        StaffingCoverageCandidate[] candidates,
        DateOnly date,
        DateTimeOffset now)
    {
        if (candidates.Length==0)
            return (0,false,null);

        // Compare recurring capacity from a common possible start date.
        // This is not a guarantee that the offers will remain available.
        var start=candidates.Max(c=>c.Offer.AvailableFrom);

        if (start<date)
            start=date;

        var slots=new List<WeeklyStaffingSlot>();

        foreach (var candidate in candidates)
        {
            foreach (var slot in candidate.Offer.Visits)
            {
                var single=candidate.Offer with { Visits=[slot] };

                if (StaffingOfferRules.Evaluate(
                    need,preferences,single,start,now)
                    .MatchingVisits is > 0)
                    slots.Add(slot);
            }
        }

        // Earliest-finish interval selection produces a maximum
        // count of non-overlapping slots for each weekday.
        // Even different providers cannot occupy the child's
        // same time interval twice.
        var count=0;

        foreach (var day in slots.GroupBy(s=>s.Day))
        {
            TimeOnly? end=null;

            foreach (var slot in day.OrderBy(s=>s.End)
                         .ThenBy(s=>s.Start))
            {
                if (end is null || slot.Start>=end.Value)
                {
                    count++;
                    end=slot.End;
                }
            }
        }

        return (Math.Min(count,need.WeeklyVisits),
            count<slots.Count,count==0 ? null : start);
    }
}
