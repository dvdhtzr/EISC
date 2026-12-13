using System.Text.Json;
using EI.Data;

namespace EI.Agents;

public sealed class DeterministicDispatchService(
    ScopedEventRepository repository,
    ScopedAccountRepository accounts)
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public Task<WorkflowAdmission> EnqueueAsync(
        CallContext context,
        WorkflowAdmissionCommand command,
        CancellationToken ct = default) =>
        repository.EnqueueWorkflowAsync(
            context.Require(ToolPurpose.Coordination),
            command, ct);

    public Task<WorkflowJobStatus> ReadStatusAsync(
        CallContext context,
        string caseId,
        string jobId,
        CancellationToken ct = default) =>
        repository.ReadWorkflowStatusAsync(
            context.Require(ToolPurpose.Coordination),
            caseId, jobId, ct);

    public async Task<bool> ProcessNextAsync(
        string workerId,
        CancellationToken ct = default)
    {
        var claim = await repository.ClaimWorkflowAsync(
            workerId, ct: ct);

        if (claim is null)
            return false;

        string state;
        JsonElement result;

        try
        {
            var job = claim.Job;

            // Only a claimed persisted request can reach this
            // dispatcher. No public arbitrary-user execution
            // method or HTTP identity override is exposed.
            var roles = await accounts.ReadActiveRolesAsync(
                job.ActorId, ct);

            var context = new CallContext(
                accounts.AgencyId,
                job.ActorId,
                roles,
                ToolPurpose.Coordination);

            _ = context.Require(
                ToolPurpose.Coordination);

            var command = new StageTaskCommand(
                job.CaseId,
                job.ToolKey,
                job.ExpectedVersion);

            object businessResult = job.Operation switch
            {
                "start_referral_clock" =>
                    await IntakeAgent.StartReferralClockAsync(
                        repository, context, command, ct),

                "assign_health_followup" =>
                    await EvaluationAgent.AssignFollowupAsync(
                        repository, context, command, ct),

                "plan_transition" =>
                    await TransitionAgent.ExecuteActionAsync(
                        repository,
                        context,
                        new ReviewTransitionCommand(
                            job.CaseId,
                            job.Operation,
                            null,
                            null,
                            job.ToolKey,
                            job.ExpectedVersion),
                        ct),

                _ => throw new InvalidOperationException(
                    "Persisted operation is not supported.")
            };

            result = JsonSerializer.SerializeToElement(
                businessResult, JsonOptions);

            state = "succeeded";
        }
        catch (UnauthorizedAccessException)
        {
            state = "rejected";

            result = JsonSerializer.SerializeToElement(
                new { code = "authorization_unavailable" });
        }
        catch (ArgumentException)
        {
            state = "needs_review";

            result = JsonSerializer.SerializeToElement(
                new { code = "invalid_workflow_request" });
        }
        catch (InvalidOperationException)
        {
            // A conflict may be ambiguous after an earlier
            // interruption. Do not claim the business action
            // definitely failed or automatically reset it.
            state = "needs_review";

            result = JsonSerializer.SerializeToElement(
                new { code = "workflow_requires_review" });
        }

        // Cancellation and unexpected infrastructure failures
        // propagate. The committed claim remains recoverable.
        // Never replace the original business idempotency key.
        ct.ThrowIfCancellationRequested();

        _ = await repository.FinishWorkflowAsync(
            workerId, claim, state, result, ct);

        return true;
    }
}