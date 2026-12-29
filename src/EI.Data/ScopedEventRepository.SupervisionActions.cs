using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace EI.Data;

/// <summary>
/// The coordinator, version and tasks are those the supervisor saw. The
/// database refuses the change if the case is different by then.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SupervisionAssignBody(
    string? PrimaryId,string? TargetId,string[]? TaskIds,string? Reason,DateTimeOffset? EndsAt=null);

public sealed record SupervisionAssignCommand(string CaseId,string RequestId,int ExpectedVersion,
    bool Permanent,SupervisionAssignBody Body);

public sealed partial class ScopedEventRepository
{
    private static void RequireSupervisionBody(SupervisionAssignBody? body,bool permanent)
    {
        if (body is null || !StaffingText(body.PrimaryId,200) || !StaffingText(body.TargetId,200) ||
            !StaffingText(body.Reason,4000) || body.TaskIds is null || body.TaskIds.Length>1000 ||
            body.TaskIds.Any(id=>!StaffingText(id,200)) ||
            body.TaskIds.Distinct(StringComparer.Ordinal).Count()!=body.TaskIds.Length ||
            permanent!=(body.EndsAt is null) || (!permanent && body.TaskIds.Length==0))
            throw new ArgumentException("Exact supervision decision required.");
    }

    public Task<string> ReadSupervisionCaseAsync(RepositoryIdentity identity,string caseId,
        CancellationToken ct=default) =>
        SupervisionAsync(identity,
            $"SELECT eisc_supervision_case({identity.ActorId},{caseId})::text AS \"Value\"",ct);

    public Task<string> AssignSupervisedCaseAsync(RepositoryIdentity identity,
        SupervisionAssignCommand command,CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(command);
        var body=command.Body;
        RequireSupervisionBody(body,command.Permanent);
        var mode=command.Permanent ? "permanent_reassignment" : "temporary_coverage";
        var end=new NpgsqlParameter("ends",NpgsqlDbType.TimestampTz)
            { Value=(object?)body.EndsAt?.ToUniversalTime()??DBNull.Value };
        return SupervisionAsync(identity,$"""
            SELECT eisc_supervision_assign({identity.ActorId},{command.CaseId},{command.RequestId},
                {command.ExpectedVersion},{mode},{body.PrimaryId},{body.TargetId},{end},{body.TaskIds},
                {body.Reason})::text AS "Value"
            """,ct);
    }

    public Task<string> EndSupervisedCoverageAsync(RepositoryIdentity identity,string caseId,
        string proposalId,CancellationToken ct=default) =>
        SupervisionAsync(identity,
            $"SELECT eisc_supervision_end_coverage({identity.ActorId},{caseId},{proposalId})::text AS \"Value\"",ct);

    public Task<string> ReadMyTemporaryCoverageAsync(RepositoryIdentity identity,
        CancellationToken ct=default) =>
        SupervisionAsync(identity,
            $"SELECT eisc_my_temporary_coverage({identity.ActorId})::text AS \"Value\"",ct);

    // The database functions check the actor and audit every call. The runtime
    // role cannot read or write coverage and reassignment records directly.
    private async Task<string> SupervisionAsync(RepositoryIdentity identity,FormattableString query,
        CancellationToken ct)
    {
        await using var db=Open(identity,identity.Purpose);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        await InitializeAsync(db,ct);
        try
        {
            var json=await db.Database.SqlQuery<string>(query).SingleAsync(ct);
            await tx.CommitAsync(ct);
            return json;
        }
        catch(PostgresException e) when(e.SqlState=="42501")
        {
            throw new UnauthorizedAccessException("Supervision access denied.");
        }
        catch(PostgresException e) when(e.SqlState=="22023")
        {
            throw new ArgumentException("Invalid supervision request.");
        }
        catch(PostgresException e) when(e.SqlState is "23514" or "23505")
        {
            throw new OperationConflictException("supervision_case_changed","Supervision decision refused.");
        }
    }
}
