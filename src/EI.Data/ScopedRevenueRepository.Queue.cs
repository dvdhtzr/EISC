using System.Text.Json.Serialization;
using EI.Rules;
using EI.Shared;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

/// <summary>One billing line in the reconciliation overview.</summary>
public sealed record BillingOverviewItem(
    string LineId, string CaseId, string ServiceId, DateOnly ServiceDate, int Revision, string State,
    int? Units, decimal? Amount, string? SubmissionId, decimal? SubmittedAmount,
    decimal PaidAmount, decimal ReversedAmount, decimal? Difference,
    string? PreviousLineId, string? CorrectionLineId, string NextStep,
    [property: JsonIgnore] string[] OpenEvidence);

/// <summary>A day with recorded billable activity and no billing line yet.</summary>
public sealed record BillingCandidateDay(
    string CaseId, DateOnly Day, int Activities, int Confirmed, decimal RecordedMinutes,
    string[] ServiceIds, string[] Holds);

public sealed partial class ScopedRevenueRepository
{
    private sealed record OverviewFacts(string LineId, string Result, DateTimeOffset CalculatedAt,
        int? LastTransfer, decimal Reversed, string? Successor);

    private static async Task<List<BillingOverviewItem>> ReadOverviewAsync(
        Session s, List<BillingWorkspaceItem> items)
    {
        var ids = items.Select(i => i.LineId).ToArray();
        var cases = items.Select(i => i.CaseId).Distinct(StringComparer.Ordinal).ToArray();

        var facts = (await s.Query(
            """
            SELECT l.id,
                   (SELECT r.result_json::text FROM revenue_revision r WHERE r.agency_id=l.agency_id
                      AND r.line_id=l.id ORDER BY r.revision DESC LIMIT 1),
                   (SELECT r.created_at FROM revenue_revision r WHERE r.agency_id=l.agency_id
                      AND r.line_id=l.id AND r.operation IN ('create','refresh','correct')
                      ORDER BY r.revision DESC LIMIT 1),
                   (SELECT (r.input_json->'transfer'->>'action')::integer FROM revenue_revision r
                      WHERE r.agency_id=l.agency_id AND r.line_id=l.id AND r.operation='transfer'
                      ORDER BY r.revision DESC LIMIT 1),
                   (SELECT coalesce(sum((r.input_json->'reversal'->>'amount')::numeric),0)
                      FROM revenue_revision r WHERE r.agency_id=l.agency_id AND r.line_id=l.id
                       AND r.operation='reverse'),
                   (SELECT x.id FROM revenue_line x WHERE x.agency_id=l.agency_id AND x.previous_line_id=l.id)
            FROM revenue_line l WHERE l.id=ANY(@ids)
            """,
            r => new OverviewFacts(r.GetString(0), r.GetString(1), Time(r, 2),
                r.IsDBNull(3) ? null : r.GetInt32(3), r.GetDecimal(4),
                r.IsDBNull(5) ? null : r.GetString(5)),
            ("ids", ids))).ToDictionary(x => x.LineId, StringComparer.Ordinal);

        var used = (await s.Query(
            """
            SELECT coalesce(r.input_json->'submission'->>'evidenceId',r.input_json->'payment'->>'evidenceId',
                r.input_json->'reversal'->>'evidenceId',r.input_json->'resolution'->>'evidenceId',
                r.input_json->'correction'->>'evidenceId')
            FROM revenue_revision r JOIN revenue_line l ON l.agency_id=r.agency_id AND l.id=r.line_id
            WHERE l.case_id=ANY(@cases)
              AND r.operation IN ('submit','post_payment','reverse','close','correct')
            """,
            r => r.IsDBNull(0) ? "" : r.GetString(0), ("cases", cases)))
            .ToHashSet(StringComparer.Ordinal);

        var evidence = new Dictionary<(string, string), List<Evidence>>();
        var result = new List<BillingOverviewItem>();

        foreach (var item in items)
        {
            var key = (item.CaseId, item.ServiceId);
            if (!evidence.TryGetValue(key, out var recorded))
                evidence[key] = recorded = await EvidenceFor(s, item.CaseId, item.ServiceId);

            var fact = facts[item.LineId];
            var view = Parse<RevenueView>(fact.Result);
            var open = recorded.Where(e => IsOpen(e, item.LineId, item.State, item.Revision,
                view.SubmissionId is not null, fact.CalculatedAt, used)).ToArray();
            var difference = view.SubmittedAmount is { } submitted
                ? submitted - view.PaidAmount + fact.Reversed : (decimal?)null;

            result.Add(new BillingOverviewItem(item.LineId, item.CaseId, item.ServiceId, item.ServiceDate,
                item.Revision, item.State, view.Units, view.Amount, view.SubmissionId, view.SubmittedAmount,
                view.PaidAmount, fact.Reversed, difference, view.PreviousLineId, fact.Successor,
                NextStep(item.State, view.Units is > 0, difference,
                    fact.LastTransfer is { } action ? (RevenueTransferAction)action : null,
                    open.Select(e => e.Kind).ToHashSet(StringComparer.Ordinal)),
                open.Select(e => e.Id).ToArray()));
        }

        return result;
    }

    /// <summary>What has to happen next on a line, and who does it.</summary>
    private static string NextStep(string state, bool billable, decimal? difference,
        RevenueTransferAction? transfer, HashSet<string> open)
    {
        if (open.Contains("payment")) return "post_payment";
        if (open.Contains("reversal")) return "reverse";
        if (open.Contains("correction")) return "correct";

        return state switch
        {
            "Calculated" or "Held" => !billable ? "resolve_calculation"
                : open.Contains("eligibility") ? "validate" : "await_eligibility",
            "Validated" => open.Contains("eligibility") ? "release" : "await_eligibility",
            "Released" => open.Contains("submission") ? "submit" : "await_submission_approval",
            "Submitted" => transfer switch
            {
                null => "record_delivery",
                RevenueTransferAction.Send => "await_receipt",
                RevenueTransferAction.Rejected => "deliver_again",
                RevenueTransferAction.Uncertain => "resolve_delivery",
                _ => "await_remittance"
            },
            "RemittanceRecorded" => "reconcile",
            "ReconciliationReview" when difference == 0m => "reconcile",
            "ReconciliationReview" or "CorrectionReview" =>
                open.Contains("adjustment") ? "close" : "await_decision",
            _ => "none"
        };
    }

    private static async Task<List<BillingCandidateDay>> ReadCandidatesAsync(Session s, string onlyCase = "")
    {
        var cases = await s.Query(
            """
            SELECT c.id,c.child_id,
                (SELECT count(*) FROM "case" x WHERE x.agency_id=c.agency_id AND x.child_id=c.child_id)
            FROM "case" c
            WHERE (@only='' OR c.id=@only) AND EXISTS (
                SELECT 1 FROM assignment a WHERE a.agency_id=c.agency_id AND a.case_id=c.id
                  AND a.agency_user_id=@actor AND a.role='biller' AND a.scope='billing'
                  AND a."start"<=@now AND (a."end" IS NULL OR a."end">@now))
            ORDER BY c.id
            """,
            r => (Id: r.GetString(0), ChildId: r.GetString(1), Histories: r.GetInt64(2)),
            ("only", onlyCase), ("actor", s.Identity.ActorId), ("now", s.Now));

        var result = new List<BillingCandidateDay>();
        if (cases.Count == 0) return result;
        var (time, policies) = await BillingRules(s);

        foreach (var item in cases)
        {
            var services = await BillingServices(s, item.Id);
            if (services.Count == 0) continue;

            var billed = (await s.Query(
                """
                SELECT service_date FROM revenue_line WHERE child_id=@child AND previous_line_id IS NULL
                UNION
                SELECT b.service_date FROM billing_line b
                JOIN "case" c ON c.agency_id=b.agency_id AND c.id=b.case_id
                JOIN service v ON v.agency_id=b.agency_id AND v.id=b.service_id
                WHERE c.child_id=@child AND v.discipline='service_coordination'
                  AND (b.submission_id IS NOT NULL OR b.paid_amount IS NOT NULL)
                """,
                r => r.GetFieldValue<DateOnly>(0), ("child", item.ChildId))).ToHashSet();

            var confirmed = (await s.Query(
                """
                SELECT DISTINCT event_id FROM revenue_evidence
                WHERE case_id=@case AND kind='interval' AND event_id IS NOT NULL
                """, r => r.GetString(0), ("case", item.Id))).ToHashSet(StringComparer.Ordinal);

            var days = (await CurrentEvents(s, item.Id))
                .Select(e => (Event: e, Day: LocalDay(time, e)))
                .Where(x => !billed.Contains(x.Day) && MayCount(policies, x.Day, x.Event))
                .GroupBy(x => x.Day);

            foreach (var day in days)
            {
                var covering = services.Where(v => v.Covers(day.Key)).Select(v => v.Id).ToArray();
                var holds = new List<string>();
                if (item.Histories != 1) holds.Add("several_case_histories");
                if (covering.Length == 0) holds.Add("no_authorized_service");
                if (Effective(policies, "service_coordination_billing", day.Key).Length != 1)
                    holds.Add("billing_policy_unclear");
                if (Effective(policies, "service_coordination_rate", day.Key).Length != 1)
                    holds.Add("billing_rate_unclear");
                if (day.Key >= time.LocalDay(s.Now)) holds.Add("day_not_over");

                result.Add(new BillingCandidateDay(item.Id, day.Key, day.Count(),
                    day.Count(x => confirmed.Contains(x.Event.Id)),
                    day.Sum(x => x.Event.EndTs > x.Event.StartTs
                        ? (decimal)(x.Event.EndTs.Value - x.Event.StartTs.Value).TotalMinutes : 0m),
                    covering, holds.ToArray()));
            }
        }

        return result.OrderByDescending(x => x.Day).ThenBy(x => x.CaseId, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Calculates one day for the first time. The server picks the only policy
    /// and rate in force. An exact retry returns the first result.
    /// </summary>
    public Task<RevenueResult> CalculateDayAsync(RepositoryIdentity identity, string caseId,
        string serviceId, DateOnly day, string requestKey, CancellationToken ct = default)
    {
        if (!Guid.TryParse(requestKey, out _))
            throw new ArgumentException("Exact request identity required.");
        // A case has one original line for each day.
        var lineId = $"{caseId}-{day:yyyy-MM-dd}";

        return Transaction(identity, caseId, serviceId, async s =>
        {
            var existing = await s.Query(
                """
                SELECT policy_id,policy_version,rate_id,rate_version FROM revenue_line
                WHERE id=@id AND case_id=@case AND service_id=@service AND service_date=@day
                  AND EXISTS (SELECT 1 FROM revenue_request r WHERE r.agency_id=revenue_line.agency_id
                      AND r.line_id=@id AND r.actor_id=@actor AND r.idempotency_key=@key)
                """,
                r => (PolicyId: r.GetString(0), PolicyVersion: r.GetInt32(1),
                    RateId: r.GetString(2), RateVersion: r.GetInt32(3)),
                ("id", lineId), ("case", caseId), ("service", serviceId), ("day", day),
                ("actor", s.Identity.ActorId), ("key", requestKey));

            if (existing.Count == 0)
            {
                var candidate = (await ReadCandidatesAsync(s, caseId)).SingleOrDefault(x => x.Day == day)
                    ?? throw new OperationConflictException("billing_day_unavailable",
                        "The day is already billed or has no billable activity.");
                if (candidate.Holds.Length != 0 || !candidate.ServiceIds.Contains(serviceId))
                    throw new OperationConflictException("billing_day_held", "The day cannot be calculated yet.");

                var (_, policies) = await BillingRules(s);
                var policy = Effective(policies, "service_coordination_billing", day).Single();
                var rate = Effective(policies, "service_coordination_rate", day).Single();
                existing.Add((policy.Id, policy.Version, rate.Id, rate.Version));
            }

            var chosen = existing[0];
            return await Apply(s, new RevenueCommand(caseId, serviceId, lineId, "create", 0, requestKey,
                day, chosen.PolicyId, chosen.PolicyVersion, chosen.RateId, chosen.RateVersion), true, null);
        }, ct);
    }
}
