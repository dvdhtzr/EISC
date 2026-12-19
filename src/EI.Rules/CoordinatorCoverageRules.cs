using EI.Domain;

namespace EI.Rules;

// Inputs are authoritative snapshots supplied by a future scoped repository;
// neither this planner nor a client-supplied snapshot grants authorization.
public sealed record CoverageAccount(
    string AgencyId, string ActorId, string[] Roles,
    DateTimeOffset KnownAt, DateTimeOffset? DisabledAt, bool Enrolled);

public sealed record CoverageTask(
    string AgencyId, string CaseId, string Id, string Kind,
    string OwnerId, string RequiredScope, DateTimeOffset DueAt,
    string DeadlineBasis, string Status, int Version, DateTimeOffset KnownAt);

public sealed record CoordinatorCoverageRequest(
    string AgencyId, string CaseId, string ExpectedPrimaryId,
    string ApproverId, string TargetId, string Mode,
    DateTimeOffset? EndsAt, string[] SourceAssignmentIds,
    string[] TaskIds, string Reason);

public sealed record CoordinatorScopeHandover(
    string PriorAssignmentId, string Scope, string PreviousOwnerId,
    string DelegateId, DateTimeOffset StartsAt, DateTimeOffset? EndsAt,
    bool EndPriorAssignment);

public sealed record CoordinatorTaskHandover(
    string TaskId, string Kind, string PriorOwnerId, string ActingCoordinatorId,
    DateTimeOffset OriginalDueAt, string OriginalDeadlineBasis,
    int ExpectedVersion, bool TransferOwnership);

public sealed record CoordinatorCoveragePlan(
    string CaseId, string Mode, string ApproverId, string PreviousPrimaryId,
    string PrimaryIdAfter, string TargetId, DateTimeOffset StartsAt,
    DateTimeOffset? EndsAt, string Reason, DateOnly OriginalReferralDate,
    CoordinatorScopeHandover[] Scopes, CoordinatorTaskHandover[] Tasks);

public static class CoordinatorCoverageRules
{
    // A dedicated proposed scope for future explicit supervisor admission.
    // No existing clinical review or emergency scope implies this authority.
    public const string ApprovalScope = "coordination_assignment";

    private static readonly HashSet<string> OrdinaryScopes = new(StringComparer.Ordinal)
    {
        "events", "intake", "evaluation", "staffing",
        "plans", "consents", "transition", "review"
    };

    private static bool Present(string? value) => !string.IsNullOrWhiteSpace(value);

    private static bool Active(AssignmentRecord row, DateTimeOffset now) =>
        row.Stamp.CreatedAt <= now && row.Start <= now &&
        (row.End is null || row.End > now);

    private static bool Overlaps(AssignmentRecord other, DateTimeOffset now, DateTimeOffset? end) =>
        (other.End is null || other.End > now) && (end is null || other.Start < end);

    private static bool Eligible(CoverageAccount account, string agency,
        string actor, string role, DateTimeOffset now) =>
        account.AgencyId == agency && account.ActorId == actor &&
        account.KnownAt <= now && account.Enrolled &&
        (account.DisabledAt is null || account.DisabledAt > now) &&
        account.Roles is not null && account.Roles.Contains(role, StringComparer.Ordinal);

    private static HashSet<string> ExactIds(string[] values, string name)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Any(value => !Present(value)) ||
            values.Distinct(StringComparer.Ordinal).Count() != values.Length)
            throw new ArgumentException("Exact distinct identifiers are required.", name);
        return values.ToHashSet(StringComparer.Ordinal);
    }

    public static CoordinatorCoveragePlan Plan(
        CaseRecord currentCase, CoordinatorCoverageRequest request,
        CoverageAccount approvingAccount, CoverageAccount targetAccount,
        IEnumerable<AssignmentRecord> assignments,
        IEnumerable<CoverageTask> tasks, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(currentCase);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(approvingAccount);
        ArgumentNullException.ThrowIfNull(targetAccount);
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(tasks);

        if (now == default || currentCase.Stamp.CreatedAt > now ||
            currentCase.Stamp.AgencyId != request.AgencyId ||
            currentCase.Id != request.CaseId || currentCase.Status != "open" ||
            !Present(currentCase.AssignedCoordinatorId) ||
            currentCase.AssignedCoordinatorId != request.ExpectedPrimaryId)
            throw new InvalidOperationException("Current open case and exact existing primary coordinator required.");

        if (!Present(request.TargetId) || !Present(request.ApproverId) ||
            request.TargetId == request.ExpectedPrimaryId ||
            request.ApproverId == request.TargetId ||
            request.ApproverId == request.ExpectedPrimaryId ||
            !Eligible(approvingAccount, request.AgencyId, request.ApproverId, "supervisor", now) ||
            !Eligible(targetAccount, request.AgencyId, request.TargetId, "coordinator", now))
            throw new UnauthorizedAccessException("Independent current supervisor and eligible distinct coordinator required.");

        if (!Present(request.Reason) || request.Reason.Length > 4000)
            throw new ArgumentException("Explicit handover reason required.", nameof(request));

        var temporary = request.Mode == "temporary_coverage";
        if ((!temporary && request.Mode != "permanent_reassignment") ||
            (temporary && (request.EndsAt is null || request.EndsAt <= now)) ||
            (!temporary && request.EndsAt is not null))
            throw new ArgumentException("Temporary coverage requires an exact future end; reassignment starts now.", nameof(request));

        var rows = assignments.ToArray();
        var work = tasks.ToArray();
        if (rows.Any(row => row.Stamp.AgencyId != request.AgencyId || row.CaseId != request.CaseId) ||
            work.Any(task => task.AgencyId != request.AgencyId || task.CaseId != request.CaseId) ||
            rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != rows.Length ||
            work.Select(task => task.Id).Distinct(StringComparer.Ordinal).Count() != work.Length)
            throw new ArgumentException("One case and unique assignment and task snapshots are required.");

        if (!rows.Any(row => row.AgencyUserId == request.ApproverId &&
                row.Role == "supervisor" && row.Scope == ApprovalScope && Active(row, now)))
            throw new UnauthorizedAccessException("Dedicated current supervisor assignment scope required.");

        var sourceIds = ExactIds(request.SourceAssignmentIds, nameof(request.SourceAssignmentIds));
        var taskIds = ExactIds(request.TaskIds, nameof(request.TaskIds));
        var primaryRows = rows.Where(row => row.AgencyUserId == request.ExpectedPrimaryId &&
            row.Role == "coordinator" && Active(row, now)).ToArray();
        var sources = primaryRows.Where(row => sourceIds.Contains(row.Id)).ToArray();

        if (sources.Length != sourceIds.Count || sources.Length == 0 ||
            sources.Any(row => !OrdinaryScopes.Contains(row.Scope)) ||
            sources.Select(row => row.Scope).Distinct(StringComparer.Ordinal).Count() != sources.Length ||
            !sources.Any(row => row.Scope == "events"))
            throw new InvalidOperationException("Exact current ordinary source assignments, including events, are required.");

        if (!temporary && (
            !sourceIds.SetEquals(primaryRows.Select(row => row.Id)) ||
            rows.Any(row => row.AgencyUserId == request.ExpectedPrimaryId &&
                row.Role == "coordinator" && row.Stamp.CreatedAt <= now &&
                row.Start > now && (row.End is null || row.End > row.Start))))
            throw new InvalidOperationException("Reassignment must account for every current and scheduled primary assignment.");

        if (temporary && sources.Any(row => row.End is not null && row.End < request.EndsAt))
            throw new InvalidOperationException("Coverage cannot outlast its source assignment.");

        // Refuse existing overlapping coordinator grants rather than merging, extending,
        // or ending unrelated authority. This also holds a repeated unreceipted request
        // or a competing temporary coordinator for the same scope.
        if (rows.Any(row => row.Stamp.CreatedAt <= now &&
            row.AgencyUserId != request.ExpectedPrimaryId && row.Role == "coordinator" &&
            sources.Any(source => source.Scope == row.Scope &&
                Overlaps(row, now, temporary ? request.EndsAt : source.End))))
            throw new InvalidOperationException("Overlapping coordinator assignment requires reconciliation.");

        var scopes = sources.Select(row => row.Scope).ToHashSet(StringComparer.Ordinal);
        var openWork = work.Where(task => task.OwnerId == request.ExpectedPrimaryId &&
            task.Status == "open" && task.KnownAt <= now).ToArray();
        var selected = openWork.Where(task => taskIds.Contains(task.Id)).ToArray();

        if (selected.Length != taskIds.Count ||
            selected.Any(task => task.Version < 0 || !Present(task.Kind) ||
                !Present(task.DeadlineBasis) || task.DueAt == default ||
                !scopes.Contains(task.RequiredScope)) ||
            (!temporary && !taskIds.SetEquals(openWork.Select(task => task.Id))))
            throw new InvalidOperationException("Exact eligible open work must retain its original scope, version and clock.");

        return new CoordinatorCoveragePlan(request.CaseId, request.Mode,
            request.ApproverId, request.ExpectedPrimaryId,
            temporary ? request.ExpectedPrimaryId : request.TargetId,
            request.TargetId, now, request.EndsAt, request.Reason.Trim(),
            currentCase.ReferralDate,
            sources.OrderBy(row => row.Scope, StringComparer.Ordinal)
                .Select(row => new CoordinatorScopeHandover(row.Id, row.Scope,
                    row.AgencyUserId, request.TargetId, now,
                    temporary ? request.EndsAt : row.End, !temporary)).ToArray(),
            selected.OrderBy(task => task.Id, StringComparer.Ordinal)
                .Select(task => new CoordinatorTaskHandover(task.Id, task.Kind,
                    task.OwnerId, request.TargetId, task.DueAt, task.DeadlineBasis,
                    task.Version, !temporary)).ToArray());
    }
}
