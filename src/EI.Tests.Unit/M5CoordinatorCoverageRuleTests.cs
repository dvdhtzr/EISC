using EI.Domain;
using EI.Rules;
using Xunit;

namespace EI.Tests.Unit;

public sealed class M5CoordinatorCoverageRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 20, 12, 0, 0, TimeSpan.Zero);
    private static RecordStamp Stamp(string agency = "agency", DateTimeOffset? known = null) =>
        new(agency, known ?? Now.AddDays(-5), "fixture");

    private static CaseRecord Case(string? owner = "primary", string status = "open") =>
        new("case", "child", null, new DateOnly(2026, 9, 6), owner, status, Stamp());

    private static AssignmentRecord Grant(string id, string actor, string scope,
        string role = "coordinator", DateTimeOffset? start = null,
        DateTimeOffset? end = null, string agency = "agency", string caseId = "case",
        DateTimeOffset? known = null) =>
        new(id, caseId, actor, role, scope, start ?? Now.AddDays(-5),
            end, "approver", Stamp(agency, known));

    private static CoverageAccount Supervisor =>
        new("agency", "supervisor", ["supervisor"], Now.AddDays(-1), null, true);

    private static CoverageAccount Target =>
        new("agency", "target", ["coordinator"], Now.AddDays(-1), null, true);

    private static AssignmentRecord[] Grants =>
    [
        Grant("events", "primary", "events"),
        Grant("intake", "primary", "intake", end: Now.AddDays(10)),
        Grant("approval", "supervisor", CoordinatorCoverageRules.ApprovalScope, "supervisor")
    ];

    private static CoverageTask[] Tasks =>
    [
        new("agency", "case", "contact", "initial_contact", "primary", "intake",
            Now.AddDays(-20), "original_referral", "open", 2, Now.AddDays(-5)),
        new("agency", "case", "day45", "referral_day_45", "primary", "intake",
            Now, "original_referral", "open", 0, Now.AddDays(-5)),
        new("agency", "case", "closed", "initial_appointment", "primary", "intake",
            Now.AddDays(-11), "original_referral", "closed", 1, Now.AddDays(-5)),
        new("agency", "case", "other", "evaluation", "evaluator", "evaluation",
            Now.AddDays(-1), "original_referral", "open", 0, Now.AddDays(-5))
    ];

    private static CoordinatorCoverageRequest Temporary =>
        new("agency", "case", "primary", "supervisor", "target",
            "temporary_coverage", Now.AddDays(2), ["events", "intake"],
            ["contact"], "Recorded ordinary absence.");

    private static CoordinatorCoverageRequest Permanent => Temporary with
    {
        Mode = "permanent_reassignment", EndsAt = null, TaskIds = ["contact", "day45"]
    };

    private static CoordinatorCoveragePlan Plan(CoordinatorCoverageRequest? request = null,
        AssignmentRecord[]? grants = null, CoverageTask[]? tasks = null,
        CoverageAccount? supervisor = null, CoverageAccount? target = null,
        CaseRecord? currentCase = null) =>
        CoordinatorCoverageRules.Plan(currentCase ?? Case(), request ?? Temporary,
            supervisor ?? Supervisor, target ?? Target, grants ?? Grants, tasks ?? Tasks, Now);

    [Fact]
    public void Temporary_coverage_preserves_primary_and_immutable_original_clock()
    {
        var result = Plan();
        Assert.Equal("primary", result.PrimaryIdAfter);
        Assert.Equal(Now, result.StartsAt);
        Assert.Equal(Now.AddDays(2), result.EndsAt);
        Assert.Equal(new DateOnly(2026, 9, 6), result.OriginalReferralDate);
        Assert.Equal(2, result.Scopes.Length);
        Assert.All(result.Scopes, scope =>
        {
            Assert.Equal("target", scope.DelegateId);
            Assert.Equal(Now.AddDays(2), scope.EndsAt);
            Assert.False(scope.EndPriorAssignment);
        });
        var work = Assert.Single(result.Tasks);
        Assert.Equal("contact", work.TaskId);
        Assert.Equal("primary", work.PriorOwnerId);
        Assert.Equal("target", work.ActingCoordinatorId);
        Assert.Equal(Now.AddDays(-20), work.OriginalDueAt);
        Assert.Equal("original_referral", work.OriginalDeadlineBasis);
        Assert.Equal(2, work.ExpectedVersion);
        Assert.False(work.TransferOwnership);
    }

    [Fact]
    public void Permanent_reassignment_moves_only_exact_open_work_and_preserves_scope_end()
    {
        var result = Plan(Permanent);
        Assert.Equal("target", result.PrimaryIdAfter);
        Assert.Null(result.EndsAt);
        Assert.All(result.Scopes, scope => Assert.True(scope.EndPriorAssignment));
        Assert.Null(result.Scopes.Single(scope => scope.Scope == "events").EndsAt);
        Assert.Equal(Now.AddDays(10), result.Scopes.Single(scope => scope.Scope == "intake").EndsAt);
        Assert.Equal(new[] { "contact", "day45" }, result.Tasks.Select(task => task.TaskId));
        Assert.All(result.Tasks, task =>
        {
            Assert.True(task.TransferOwnership);
            var source = Tasks.Single(item => item.Id == task.TaskId);
            Assert.Equal(source.OwnerId, task.PriorOwnerId);
            Assert.Equal(source.DueAt, task.OriginalDueAt);
            Assert.Equal(source.DeadlineBasis, task.OriginalDeadlineBasis);
        });
    }

    [Fact]
    public void Temporary_coverage_requires_an_end_and_cannot_extend_source_grants()
    {
        Assert.Throws<ArgumentException>(() => Plan(Temporary with { EndsAt = null }));
        Assert.Throws<ArgumentException>(() => Plan(Temporary with { EndsAt = Now }));
        Assert.Throws<ArgumentException>(() => Plan(Temporary with { EndsAt = Now.AddSeconds(-1) }));
        Assert.Throws<InvalidOperationException>(() => Plan(Temporary with { EndsAt = Now.AddDays(11) }));
        Assert.Equal(Now.AddDays(10), Plan(Temporary with { EndsAt = Now.AddDays(10) }).EndsAt);
    }

    [Fact]
    public void Supervisor_needs_independent_case_specific_approval_scope()
    {
        Assert.Throws<UnauthorizedAccessException>(() => Plan(grants:
            [.. Grants[..2], Grant("approval", "supervisor", "documents_review", "supervisor")]));
        Assert.Throws<UnauthorizedAccessException>(() => Plan(grants:
            [.. Grants[..2], Grant("approval", "supervisor", "emergency", "supervisor")]));
        Assert.Throws<UnauthorizedAccessException>(() => Plan(grants:
            [.. Grants[..2], Grant("approval", "supervisor", CoordinatorCoverageRules.ApprovalScope, "supervisor", end: Now)]));
        Assert.Throws<UnauthorizedAccessException>(() => Plan(Temporary with { ApproverId = "primary" }));
        Assert.Throws<UnauthorizedAccessException>(() => Plan(Temporary with { TargetId = "supervisor" }));
    }

    [Fact]
    public void Disabled_unenrolled_or_cross_agency_accounts_fail_closed()
    {
        Assert.Throws<UnauthorizedAccessException>(() => Plan(target: Target with { DisabledAt = Now }));
        Assert.Throws<UnauthorizedAccessException>(() => Plan(target: Target with { Enrolled = false }));
        Assert.Throws<UnauthorizedAccessException>(() => Plan(target: Target with { AgencyId = "other" }));
        Assert.Throws<UnauthorizedAccessException>(() => Plan(target: Target with { Roles = ["evaluator"] }));
        Assert.Throws<UnauthorizedAccessException>(() => Plan(supervisor: Supervisor with { KnownAt = Now.AddSeconds(1) }));
    }

    [Fact]
    public void Case_and_current_primary_must_match_and_case_must_be_open()
    {
        Assert.Throws<InvalidOperationException>(() => Plan(currentCase: Case("changed")));
        Assert.Throws<InvalidOperationException>(() => Plan(currentCase: Case(null)));
        Assert.Throws<InvalidOperationException>(() => Plan(currentCase: Case(status: "closed")));
        Assert.Throws<InvalidOperationException>(() => Plan(Temporary with { CaseId = "other" }));
        Assert.Throws<ArgumentException>(() => Plan(grants:
            [.. Grants, Grant("foreign", "primary", "staffing", caseId: "other")]));
    }

    [Fact]
    public void Exact_scope_selection_does_not_grant_implicit_or_review_authority()
    {
        Assert.Throws<InvalidOperationException>(() => Plan(Temporary with { SourceAssignmentIds = ["intake"] }));
        Assert.Throws<InvalidOperationException>(() => Plan(Temporary with { SourceAssignmentIds = ["events", "missing"] }));
        Assert.Throws<ArgumentException>(() => Plan(Temporary with { SourceAssignmentIds = ["events", "events"] }));
        Assert.Throws<InvalidOperationException>(() => Plan(
            Temporary with { SourceAssignmentIds = ["events", "reviewer"] },
            [.. Grants, Grant("reviewer", "primary", "documents_review")]));
        var scopeOnly = Plan(Temporary with { SourceAssignmentIds = ["events"], TaskIds = [] });
        Assert.Equal("events", Assert.Single(scopeOnly.Scopes).Scope);
        Assert.Empty(scopeOnly.Tasks);
    }

    [Fact]
    public void Stale_future_or_duplicate_assignments_are_not_usable_sources()
    {
        Assert.Throws<InvalidOperationException>(() => Plan(grants:
            [Grants[0], Grant("intake", "primary", "intake", end: Now), Grants[2]]));
        Assert.Throws<InvalidOperationException>(() => Plan(grants:
            [Grants[0], Grant("intake", "primary", "intake", start: Now.AddDays(1)), Grants[2]]));
        Assert.Throws<InvalidOperationException>(() => Plan(grants:
            [Grants[0], Grant("intake", "primary", "intake", known: Now.AddDays(1)), Grants[2]]));
        Assert.Throws<ArgumentException>(() => Plan(grants: [.. Grants, Grants[0]]));
        Assert.Throws<InvalidOperationException>(() => Plan(
            Temporary with { SourceAssignmentIds = ["events", "intake", "intake2"] },
            [.. Grants, Grant("intake2", "primary", "intake")]));
    }

    [Fact]
    public void Target_overlap_is_held_and_adjacent_window_is_not_an_overlap()
    {
        Assert.Throws<InvalidOperationException>(() => Plan(grants:
            [.. Grants, Grant("existing", "target", "events")]));
        Assert.Throws<InvalidOperationException>(() => Plan(grants:
            [.. Grants, Grant("scheduled", "target", "events", start: Now.AddHours(1))]));
        Assert.Throws<InvalidOperationException>(() => Plan(grants:
            [.. Grants, Grant("competing", "other_coordinator", "intake")]));
        Assert.Equal(2, Plan(grants:
            [.. Grants, Grant("adjacent", "target", "events", start: Now.AddDays(2))]).Scopes.Length);
    }

    [Fact]
    public void Reassignment_requires_all_current_scopes_and_open_work()
    {
        Assert.Throws<InvalidOperationException>(() => Plan(Permanent with { TaskIds = ["contact"] }));
        Assert.Throws<InvalidOperationException>(() => Plan(Permanent with { SourceAssignmentIds = ["events"] }));
        Assert.Throws<InvalidOperationException>(() => Plan(Permanent, grants:
            [.. Grants, Grant("future", "primary", "staffing", start: Now.AddDays(1))]));
        Assert.Throws<InvalidOperationException>(() => Plan(Permanent, grants:
            [.. Grants, Grant("staffing", "primary", "staffing")]));
    }

    [Fact]
    public void Closed_other_owner_and_wrong_scope_tasks_are_not_delegable()
    {
        Assert.Throws<InvalidOperationException>(() => Plan(Temporary with { TaskIds = ["closed"] }));
        Assert.Throws<InvalidOperationException>(() => Plan(Temporary with { TaskIds = ["other"] }));
        Assert.Throws<InvalidOperationException>(() => Plan(Temporary with { SourceAssignmentIds = ["events"] }));
        Assert.Throws<ArgumentException>(() => Plan(Temporary with { TaskIds = ["contact", "contact"] }));
        Assert.Throws<InvalidOperationException>(() => Plan(tasks:
            [Tasks[0] with { Version = -1 }, .. Tasks[1..]]));
        Assert.Throws<InvalidOperationException>(() => Plan(tasks:
            [Tasks[0] with { KnownAt = Now.AddDays(1) }, .. Tasks[1..]]));
    }

    [Fact]
    public void Ordinary_delay_is_not_an_extension_or_emergency_operation()
    {
        Assert.Throws<ArgumentException>(() => Plan(Temporary with { Mode = "emergency" }));
        Assert.Throws<ArgumentException>(() => Plan(Temporary with { Reason = " " }));
        Assert.Throws<ArgumentException>(() => Plan(Permanent with { EndsAt = Now.AddDays(1) }));
        var planned = Plan(Temporary with { Reason = "Staffing shortage" });
        Assert.Equal(Now.AddDays(-20), Assert.Single(planned.Tasks).OriginalDueAt);
        Assert.Equal(new DateOnly(2026, 9, 6), planned.OriginalReferralDate);
    }

    [Fact]
    public void Coordinator_boundary_values_are_enforced()
    {
var exactTimeSupervisor = Supervisor with
        {
            KnownAt = Now
        };

        var exactTimeTarget = Target with
        {
            KnownAt = Now
        };

        var exactTimeGrant = Grant(
            "events",
            "primary",
            "events",
            start: Now);

        var exactTimePlan = Plan(
            grants:
            [
                exactTimeGrant,
                Grants[1],
                Grants[2]
            ],
            supervisor: exactTimeSupervisor,
            target: exactTimeTarget);

        Assert.NotNull(exactTimePlan);
        Assert.Contains(
            exactTimePlan.Scopes,
            scope => scope.Scope == "events");

        Assert.Throws<ArgumentException>(() =>
            Plan(
                Temporary with
                {
                    Reason = new string('r', 4001)
                }));

        var maximumReasonPlan = Plan(
            Temporary with
            {
                Reason = new string('r', 4000)
            });

        Assert.NotNull(maximumReasonPlan);
    }

    [Fact]
    public void Current_time_task_and_assignment_boundaries_remain_usable()
    {
        var currentTimeTasks = Tasks
            .Select(task => task with { KnownAt = Now })
            .ToArray();

        var result = Plan(tasks: currentTimeTasks);

        Assert.Single(result.Tasks);
        Assert.Equal("contact", result.Tasks[0].TaskId);

        var currentStart = Grant(
            "events",
            "primary",
            "events",
            start: Now);

        var currentStartPlan = Plan(
            grants:
            [
                currentStart,
                Grants[1],
                Grants[2]
            ]);

        Assert.Contains(
            currentStartPlan.Scopes,
            scope => scope.Scope == "events");
    }}


