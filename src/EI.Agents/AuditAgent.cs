using EI.Data;
using Microsoft.Agents.AI.Workflows;

namespace EI.Agents;

/// <summary>
/// M4 audit admission and integrity preflight.
/// Packet construction, manifest generation and release
/// remain explicitly unavailable until M7.
/// </summary>
public sealed class AuditAgent
    : Executor<
        AdministrativeBoundaryCommand,
        AdministrativeBoundaryResult>
{
    private readonly ScopedEventRepository _repository;
    private readonly RepositoryIdentity _identity;

    private AuditAgent(
        ScopedEventRepository repository,
        CallContext context)
        : base("AuditAgent")
    {
        _repository = repository;
        _identity = context.Require(ToolPurpose.Audit);
    }

    public override async ValueTask<
        AdministrativeBoundaryResult> HandleAsync(
            AdministrativeBoundaryCommand message,
            IWorkflowContext context,
            CancellationToken cancellationToken = default)
    {
        if (message.Operation != "audit_packet")
            throw new ArgumentException(
                "Unsupported audit operation.");

        return await _repository
            .EvaluateAdministrativeBoundaryAsync(
                _identity, message, cancellationToken);
    }

    public static Task<AdministrativeBoundaryResult>
        ExecuteAsync(
            ScopedEventRepository repository,
            CallContext context,
            AdministrativeBoundaryCommand command,
            CancellationToken ct = default)
    {
        var executor = new AuditAgent(repository, context);

        var workflow = new WorkflowBuilder(executor)
            .WithOutputFrom(executor)
            .Build();

        return DeterministicWorkflow.ExecuteAsync<
            AdministrativeBoundaryCommand,
            AdministrativeBoundaryResult>(
                workflow, command, ct);
    }
}

public static class AdministrativeBoundary
{
    public static Task<AdministrativeBoundaryResult>
        ExecuteAsync(
            ScopedEventRepository repository,
            CallContext context,
            AdministrativeBoundaryCommand command,
            CancellationToken ct = default)
    {
        if (command.Operation is not (
            "corpus_import" or "configure_ai"))
            throw new ArgumentException(
                "Unsupported administrative operation.");

        var identity = context.Require(
            ToolPurpose.Administration);

        return AuthorizationReviewWorkflow.ExecuteAsync<
            AdministrativeBoundaryCommand,
            AdministrativeBoundaryResult>(
                "AdministrativeBoundary",
                command,
                (input, token) =>
                    repository.EvaluateAdministrativeBoundaryAsync(
                        identity, input, token),
                ct);
    }
}