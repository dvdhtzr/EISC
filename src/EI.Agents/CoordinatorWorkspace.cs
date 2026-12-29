using EI.Data;
using EI.Rules;

namespace EI.Agents;

public sealed class CoordinatorWorkspace(
    ScopedEventRepository repository)
{
    public Task<CoordinatorQueueSnapshot> ReadQueueAsync(
        CallContext context,
        CancellationToken ct = default) =>
        repository.ReadWorkQueueAsync(
            context.Require(ToolPurpose.Coordination),
            ct);

    public Task<CoordinatorCaseSnapshot> ReadCaseAsync(
        CallContext context,
        string caseId,
        CancellationToken ct = default) =>
        repository.ReadCoordinatorCaseAsync(
            context.Require(ToolPurpose.Coordination),
            caseId,
            ct);

    public Task<string> ReadTemporaryCoverageAsync(
        CallContext context,string caseId,CancellationToken ct=default) =>
        repository.ReadTemporaryCoverageAsync(context.Require(ToolPurpose.Coordination),caseId,ct);

    public Task<string> ReadMyTemporaryCoverageAsync(
        CallContext context,CancellationToken ct=default) =>
        repository.ReadMyTemporaryCoverageAsync(context.Require(ToolPurpose.Coordination),ct);

    public Task<StageTaskResult> OpenFirstVisitTaskAsync(
        CallContext context,FirstVisitTaskCommand command,CancellationToken ct=default) =>
        repository.OpenFirstVisitTaskAsync(context.Require(ToolPurpose.Coordination),command,ct);

    public Task<string> RecordDelegatedWorkAsync(
        CallContext context,DelegatedWorkCommand command,CancellationToken ct=default) =>
        repository.RecordDelegatedWorkAsync(context.Require(ToolPurpose.Coordination),command,ct);

    public Task<string> ReadDelegatedPrimaryInboxAsync(
        CallContext context,string caseId,string? after,CancellationToken ct=default) =>
        repository.ReadDelegatedPrimaryInboxAsync(context.Require(ToolPurpose.Coordination),caseId,after,ct);

    public Task<string> ReadDelegatedWorkHandoffAsync(
        CallContext context,string caseId,string reportId,CancellationToken ct=default) =>
        repository.ReadDelegatedWorkHandoffAsync(context.Require(ToolPurpose.Coordination),caseId,reportId,ct);

    public Task<string> RecordDelegatedWorkHandoffAsync(
        CallContext context,DelegatedHandoffCommand command,CancellationToken ct=default) =>
        repository.RecordDelegatedWorkHandoffAsync(context.Require(ToolPurpose.Coordination),command,ct);

    public Task<string> ReadDelegatedPrimaryFollowupAsync(
        CallContext context,string caseId,string reportId,CancellationToken ct=default) =>
        repository.ReadDelegatedPrimaryFollowupAsync(context.Require(ToolPurpose.Coordination),caseId,reportId,ct);

    public Task<string> LinkDelegatedPrimaryFollowupAsync(
        CallContext context,string caseId,string reportId,string eventId,CancellationToken ct=default) =>
        repository.LinkDelegatedPrimaryFollowupAsync(context.Require(ToolPurpose.Coordination),caseId,reportId,eventId,ct);

    public Task<string> ReconcileDelegatedPrimaryFollowupAsync(
        CallContext context,string caseId,string reportId,string eventId,string reviewId,CancellationToken ct=default) =>
        repository.ReconcileDelegatedPrimaryFollowupAsync(context.Require(ToolPurpose.Coordination),caseId,reportId,eventId,reviewId,ct);

    public Task<DocumentationResult> DocumentAsync(
        CallContext context,
        DocumentationCommand command,
        CancellationToken ct = default) =>
        DocumentationAgent.ExecuteAsync(
            repository, context, command, ct);

    public Task<TaskCloseResult> CloseTaskAsync(
        CallContext context,
        TaskCloseCommand command,
        CancellationToken ct = default) =>
        CaseTaskAgent.ExecuteAsync(
            repository, context, command, ct);

    public Task<StageTaskResult> AssignHealthFollowupAsync(
        CallContext context,
        StageTaskCommand command,
        CancellationToken ct = default) =>
        EvaluationAgent.AssignFollowupAsync(
            repository, context, command, ct);

    public Task<StaffingPreferenceResult> RecordStaffingPreferenceAsync(
        CallContext context,StaffingPreferenceCommand command,CancellationToken ct=default) =>
        StaffingReportWorkflow.PreferenceAsync(repository,context,command,ct);

    public Task<StaffingActionResult> RecordStaffingReportAsync(
        CallContext context,StaffingReportCommand command,CancellationToken ct=default) =>
        StaffingReportWorkflow.ReportAsync(repository,context,command,ct);

    public Task<StaffingDeliveryResult> RecordStaffingDeliveryAsync(
        CallContext context,StaffingDeliveryCommand command,
        CancellationToken ct=default) =>
        StaffingReportWorkflow.DeliveryAsync(repository,context,command,ct);

    public Task<StaffingTimingResult> RecordStaffingTimingAsync(
        CallContext context,StaffingTimingCommand command,
        CancellationToken ct=default) =>
        StaffingReportWorkflow.TimingAsync(repository,context,command,ct);

    public Task<MonthlyMonitoringResult> RecordMonthlyMonitoringAsync(
        CallContext context,MonthlyMonitoringCommand command,
        CancellationToken ct=default) =>
        StaffingReportWorkflow.MonitorAsync(repository,context,command,ct);

    public Task<StaffingOutreachResult> RecordStaffingOutreachAsync(
        CallContext context,StaffingOutreachCommand command,
        CancellationToken ct=default) =>
        StaffingReportWorkflow.OutreachAsync(repository,context,command,ct);

    public Task<ReferralExceptionProjection> ReadReferralExceptionAsync(
        CallContext context,string caseId,CancellationToken ct=default) =>
        repository.ReadReferralExceptionAsync(context.Require(ToolPurpose.Coordination),caseId,ct);

    public Task<ReferralExceptionReceipt> RecordReferralExceptionAsync(
        CallContext context,ReferralExceptionCommand command,CancellationToken ct=default) =>
        StaffingReportWorkflow.ReferralExceptionAsync(repository,context,command,ct);

    public Task<CaseClosingSnapshot> ReadClosingAsync(
        CallContext context,string caseId,CancellationToken ct=default) =>
        repository.ReadCaseClosingAsync(context.Require(ToolPurpose.Coordination),caseId,ct);

    public Task<ReviewTransitionResult> PlanTransitionAsync(
        CallContext context,ReviewTransitionCommand command,CancellationToken ct=default) =>
        TransitionAgent.ExecuteActionAsync(repository,context,command,ct);

    public Task<CompletionResult> CompleteCaseActionAsync(
        CallContext context,CompletionCommand command,CancellationToken ct=default) =>
        TransitionAgent.CompleteAsync(repository,context,command,ct);

    public Task<StageReadResult> ReadStaffingAsync(
        CallContext context,
        string caseId,
        CancellationToken ct = default) =>
        repository.ReadOperationalStageAsync(
            context.Require(ToolPurpose.Coordination),
            "staffing",
            new StageReadCommand(caseId),
            ct);
}
