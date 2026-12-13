using EI.Data;

namespace EI.Agents;

public enum ToolPurpose
{
    Coordination = 1,
    Billing = 2,
    Audit = 3,
    Administration = 4, Evaluation = 5
}

/// <summary>
/// Trusted server-side execution context.
/// Not an HTTP request DTO or a client authorization token.
/// </summary>
public sealed class CallContext
{
    internal CallContext(
        string agencyId,
        string actorId,
        IEnumerable<string> roles,
        ToolPurpose purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agencyId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actorId);
        ArgumentNullException.ThrowIfNull(roles);

        AgencyId = agencyId;
        ActorId = actorId;
        Purpose = purpose;

        Roles = Array.AsReadOnly(
            roles.Distinct(StringComparer.Ordinal).ToArray());
    }

    public string AgencyId { get; }

    public string ActorId { get; }

    public IReadOnlyList<string> Roles { get; }

    public ToolPurpose Purpose { get; }

    internal RepositoryIdentity Require(ToolPurpose purpose)
    {
        if (Purpose != purpose)
            throw new UnauthorizedAccessException(
                "Tool purpose does not match authenticated context.");

        var (role, repositoryPurpose) = purpose switch
        {
            ToolPurpose.Coordination =>
                ("coordinator", "coordination"),

            ToolPurpose.Billing =>
                ("biller", "billing"),

            ToolPurpose.Audit =>
                ("supervisor", "audit"),

            ToolPurpose.Evaluation =>
                ("evaluator", "evaluation"),

            ToolPurpose.Administration =>
                ("admin", "administration"),

            _ => throw new UnauthorizedAccessException(
                "Unsupported tool purpose.")
        };

        if (!Roles.Contains(role, StringComparer.Ordinal))
            throw new UnauthorizedAccessException(
                "Required role is absent.");

        return new RepositoryIdentity(
            AgencyId, ActorId, repositoryPurpose);
    }
}