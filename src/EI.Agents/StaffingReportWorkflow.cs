using EI.Data;
using EI.Rules;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

internal static class StaffingReportWorkflow
{
    private sealed class ReportExecutor<TInput,TOutput>(
        string name,Func<TInput,CancellationToken,Task<TOutput>> execute)
        : Executor<TInput,TOutput>(name)
        where TInput : notnull
        where TOutput : notnull
    {
        public override async ValueTask<TOutput> HandleAsync(
            TInput message,IWorkflowContext context,
            CancellationToken cancellationToken=default) =>
            await execute(message,cancellationToken);
    }

    internal static Task<StaffingPreferenceResult> PreferenceAsync(
        ScopedEventRepository repository,CallContext context,
        StaffingPreferenceCommand command,CancellationToken ct)
    {
        var identity=context.Require(ToolPurpose.Coordination);
        return ExecuteAsync<StaffingPreferenceCommand,StaffingPreferenceResult>(
            "record_staffing_preference",command,
            (input,token) => repository.RecordStaffingPreferenceAsync(identity,input,token),ct);
    }

    internal static Task<StaffingActionResult> ReportAsync(
        ScopedEventRepository repository,CallContext context,
        StaffingReportCommand command,CancellationToken ct)
    {
        var identity=context.Require(ToolPurpose.Coordination);
        return ExecuteAsync<StaffingReportCommand,StaffingActionResult>(
            "record_staffing_report",command,
            (input,token) => repository.RecordStaffingReportAsync(identity,input,token),ct);
    }

    internal static Task<StaffingDeliveryResult> DeliveryAsync(
        ScopedEventRepository repository,CallContext context,
        StaffingDeliveryCommand command,CancellationToken ct)
    {
        var identity=context.Require(ToolPurpose.Coordination);

        return ExecuteAsync<StaffingDeliveryCommand,StaffingDeliveryResult>(
            "record_staffing_delivery",command,
            (input,token) =>
                repository.RecordStaffingDeliveryAsync(identity,input,token),ct);
    }

    internal static Task<StaffingTimingResult> TimingAsync(
        ScopedEventRepository repository,CallContext context,
        StaffingTimingCommand command,CancellationToken ct)
    {
        var identity=context.Require(ToolPurpose.Coordination);

        return ExecuteAsync<StaffingTimingCommand,StaffingTimingResult>(
            "record_staffing_timing",command,
            (input,token) =>
                repository.RecordStaffingTimingAsync(identity,input,token),ct);
    }

    internal static Task<MonthlyMonitoringResult> MonitorAsync(
        ScopedEventRepository repository,CallContext context,
        MonthlyMonitoringCommand command,CancellationToken ct)
    {
        var identity=context.Require(ToolPurpose.Coordination);

        return ExecuteAsync<MonthlyMonitoringCommand,MonthlyMonitoringResult>(
            "record_monthly_monitoring",command,
            (input,token)=>
                repository.RecordMonthlyMonitoringAsync(identity,input,token),
            ct);
    }

    internal static Task<StaffingOutreachResult> OutreachAsync(
        ScopedEventRepository repository,CallContext context,
        StaffingOutreachCommand command,CancellationToken ct)
    {
        var identity=context.Require(ToolPurpose.Coordination);

        return ExecuteAsync<StaffingOutreachCommand,StaffingOutreachResult>(
            "record_staffing_outreach",command,
            (input,token)=>
                repository.RecordStaffingOutreachAsync(identity,input,token),
            ct);
    }

    internal static Task<ReferralExceptionReceipt> ReferralExceptionAsync(
        ScopedEventRepository repository,CallContext context,ReferralExceptionCommand command,CancellationToken ct)
    {
        var identity=context.Require(ToolPurpose.Coordination);
        return ExecuteAsync<ReferralExceptionCommand,ReferralExceptionReceipt>("record_referral_exception",
            command,(input,token)=>repository.ReportReferralExceptionAsync(identity,input,token),ct);
    }

    private static Task<TOutput> ExecuteAsync<TInput,TOutput>(
        string name,TInput command,Func<TInput,CancellationToken,Task<TOutput>> execute,
        CancellationToken ct)
        where TInput : notnull
        where TOutput : notnull
    {
        var executor=new ReportExecutor<TInput,TOutput>(name,execute);
        var workflow=new WorkflowBuilder(executor).WithOutputFrom(executor).Build();
        return DeterministicWorkflow.ExecuteAsync<TInput,TOutput>(workflow,command,ct);
    }
}
