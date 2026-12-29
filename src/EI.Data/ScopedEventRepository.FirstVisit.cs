using System.Text.Json;
using EI.Data.Records;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

public sealed record FirstVisitTaskCommand(
    string CaseId,string ServiceId,string IdempotencyKey,string ExpectedVersion);

public sealed partial class ScopedEventRepository
{
    // Opens the task that stays outstanding until a supervisor has verified the
    // first visit. Its deadline is the earlier of the two ordinary start limits
    // calculated from the dates reported for this service.
    public async Task<StageTaskResult> OpenFirstVisitTaskAsync(
        RepositoryIdentity identity,FirstVisitTaskCommand command,CancellationToken ct=default)
    {
        const string operation="open_first_visit_task";
        ArgumentNullException.ThrowIfNull(command);
        if (!StaffingText(command.IdempotencyKey,200) || command.ExpectedVersion!="0")
            throw new ArgumentException("Exact first-visit task request required.");

        await using var db=Open(identity);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var now=await InitializeAsync(db,ct);

        await AuthorizeAsync(db,identity,command.CaseId,now,ct);
        if (!await HasDocumentScopeAsync(db,identity,command.CaseId,"staffing",now,ct))
            throw new UnauthorizedAccessException("Staffing assignment required.");

        var row=await db.Cases.AsNoTracking().SingleAsync(c=>c.Id==command.CaseId,ct);
        if (row.AssignedCoordinatorId!=identity.ActorId)
            throw new UnauthorizedAccessException("Current assigned coordinator required.");

        var service=await db.Services.AsNoTracking().SingleOrDefaultAsync(s=>
            s.Id==command.ServiceId && s.CaseId==command.CaseId &&
            s.Discipline!="service_coordination" && s.CreatedAt<=now,ct)
            ?? throw new UnauthorizedAccessException("Service access denied.");

        var receiptId=Hash(new { Operation=operation,identity.AgencyId,identity.ActorId,command.IdempotencyKey });
        var requestHash=Hash(new { identity,operation,command });

        // An exact retry returns the original receipt, even after the case closed.
        var previousHash=await db.Database.SqlQuery<string>($"""
            SELECT request_hash AS "Value" FROM stage_task_request WHERE id={receiptId}
            """).SingleOrDefaultAsync(ct);
        if (previousHash is not null)
        {
            if (previousHash!=requestHash)
                throw new InvalidOperationException("Conflicting first-visit task request.");
            var json=await db.Database.SqlQuery<string>($"""
                SELECT result_json::text AS "Value" FROM stage_task_request WHERE id={receiptId}
                """).SingleAsync(ct);
            AddAudit(db,identity,"stage_task_replay","service",service.Id,requestHash,now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return JsonSerializer.Deserialize<StageTaskResult>(json)
                ?? throw new InvalidOperationException("Invalid first-visit task receipt.");
        }

        if (row.Status!="open")
            throw new OperationConflictException("case_closed","Open case required.");

        if (service.FirstVisitOn is not null || await ReadVerifiedFirstVisitIdAsync(db,service,now,ct) is not null)
            throw new OperationConflictException("first_visit_already_confirmed","First visit already confirmed.");

        if (await db.Tasks.AnyAsync(t=>t.CaseId==row.Id && t.ServiceId==service.Id &&
            t.Kind=="confirm_first_visit",ct))
            throw new OperationConflictException("first_visit_task_exists","First-visit task already recorded.");

        var timing=await ReadStaffingTimingAsync(db,row.Id,service.Id,now,ct);
        var calculation=timing.SourceReviewRequired ? null : timing.History.FirstOrDefault()?.Calculation;
        if (calculation is not { NycExpectation: { } nyc, StateOutsideLimit: { } state })
            throw new OperationConflictException("service_start_dates_missing",
                "Reported service-start dates and applicable policies required.");

        var deadline=nyc.Due<=state.Due ? nyc : state;
        var zone=TimeZoneInfo.FindSystemTimeZoneById(
            await db.Agencies.AsNoTracking().Select(a=>a.IanaTz).SingleAsync(ct));

        var task=new TaskRow
        {
            AgencyId=identity.AgencyId,
            Id="visit-"+Hash(new { identity.AgencyId,CaseId=row.Id,ServiceId=service.Id }),
            CaseId=row.Id,ServiceId=service.Id,Kind="confirm_first_visit",OwnerId=identity.ActorId,
            DueAt=ReferralTaskDue(deadline,zone),DeadlineBasis=ReferralTaskBasis(deadline),
            Status="open",CreatedAt=now,CreatedBy=identity.ActorId
        };
        db.Tasks.Add(task);

        var result=new StageTaskResult(row.Id,operation,1,row.ReferralDate,
            [new(task.Id,task.Kind,task.DueAt,deadline.Due,task.DeadlineBasis,task.Status)],now);
        var resultJson=JsonSerializer.Serialize(result);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO stage_task_request(agency_id,id,case_id,service_id,operation,
                actor_id,request_hash,result_json,created_by,created_at)
            VALUES({identity.AgencyId},{receiptId},{row.Id},{service.Id},{operation},
                {identity.ActorId},{requestHash},CAST({resultJson} AS jsonb),{identity.ActorId},{now})
            """,ct);

        AddAudit(db,identity,operation,"service",service.Id,requestHash,now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }
}
