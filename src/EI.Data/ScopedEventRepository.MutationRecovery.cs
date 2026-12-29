using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace EI.Data;

// Internal server-side envelope. Never serialize this complete
// record directly as a browser recovery status response.
public sealed record PendingBrowserMutation(
    string RequestKey,string Path,string ExpectedVersion,
    string Payload,string State,int Attempts,
    int? StatusCode,DateTimeOffset CreatedAt);

public sealed partial class ScopedEventRepository
{
    private static readonly JsonSerializerOptions RecoveryJson =
        new(JsonSerializerDefaults.Web);

    private static (string Purpose,string TargetId) RecoveryTarget(
        string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (path.Length>1024 ||
            path.Contains('?') || path.Contains('#') ||
            path.Contains('\\') || path.Any(char.IsControl))
            throw new ArgumentException("Invalid recovery path.");

        var segments = path.Split('/');

        string Id(string value)
        {
            var id = Uri.UnescapeDataString(value);
            if (string.IsNullOrWhiteSpace(id) || id.Length>200 ||
                id is "." or ".." ||
                id.Contains('/') || id.Contains('\\') ||
                id.Contains('%') || id.Any(char.IsControl))
                throw new ArgumentException("Invalid target reference.");
            return id;
        }

        if (segments.Length<6 ||
            segments[0]!="" || segments[1]!="api" ||
            segments[2]!="workspace")
            throw new ArgumentException("Unsupported recovery path.");

        if (segments[3]=="cases")
        {
            if (segments[5]=="delegated-reports" &&
                ((segments.Length==8 && segments[7]=="handoff") ||
                 (segments.Length==9 && segments[7]=="followup" && segments[8] is "link" or "reconcile")))
            {
                var report=Id(segments[6]);
                if (report.Length!=32 ||
                    report.Any(c=>c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
                    throw new ArgumentException("Exact delegated report identifier required.");
                return (segments.Length==8 ? "delegated_handoff" : "delegated_followup",Id(segments[4]));
            }

            if (segments.Length==10 && segments[5]=="temporary-coverage" &&
                segments[7]=="tasks" && segments[9]=="report")
            {
                _=Id(segments[6]);
                _=Id(segments[8]);
                return ("delegated_work",Id(segments[4]));
            }

            if (segments[5]=="supervision" &&
                ((segments.Length==7 && segments[6] is "coverage" or "reassignment") ||
                 (segments.Length==9 && segments[6]=="coverage" && segments[8]=="end")))
            {
                if (segments.Length==9) _=Id(segments[7]);
                return ("supervision",Id(segments[4]));
            }

            if (segments.Length==7 && segments[5]=="billing-review" && segments[6]=="decisions")
                return ("billing_review",Id(segments[4]));

            if (segments.Length==8 && segments[5]=="services" &&
                segments[7]=="first-visit-task")
            {
                _=Id(segments[6]);
                return ("first_visit_task",Id(segments[4]));
            }

            if (segments.Length==7 &&
                segments[5]=="evaluation" &&
                segments[6] is "claim" or "complete")
                return ("evaluation",Id(segments[4]));

            if (segments.Length==9 && segments[5]=="services" &&
                segments[7]=="staffing" && segments[8] is "preferences" or "report" or "delivery" or "timing" or "outreach")
            {
                _=Id(segments[6]);
                return ("staffing",Id(segments[4]));
            }

            if (segments.Length==7 &&
                segments[5]=="staffing" && segments[6]=="monitoring")
                return ("staffing",Id(segments[4]));

            if (segments.Length==7 && segments[5]=="closing" &&
                segments[6] is "plan" or "notification" or "closure")
                return ("closing",Id(segments[4]));

            if (segments.Length==6 && segments[5] is "contacts" or "referral-exception" or "referral-exception-source")
                return ("coordination",Id(segments[4]));

            if (segments.Length==6 && segments[5]=="health-followup")
                return ("health_followup",Id(segments[4]));

            if (segments.Length==8 && segments[5]=="tasks" &&
                segments[7] is "completion-evidence" or "close")
            {
                _ = Id(segments[6]);
                return ("coordination",Id(segments[4]));
            }
        }

        if (segments.Length==7 && segments[3]=="billing" &&
            segments[4]=="lines" &&
            segments[6] is "refresh" or "validate" or "hold" or
                "release" or "correct" or "submit" or "post_payment" or "reconcile" or
                "transfer" or "reverse" or "close")
            return ("billing",Id(segments[5]));

        if (segments.Length==10 && segments[3]=="billing" && segments[4]=="cases" &&
            segments[6]=="services" && segments[8]=="days")
        {
            _=Id(segments[7]);
            if (!DateOnly.TryParseExact(segments[9],"yyyy-MM-dd",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out _))
                throw new ArgumentException("Exact service day required.");
            return ("billing_day",Id(segments[5]));
        }

        throw new ArgumentException("Unsupported recovery operation.");
    }

    private async Task<T> RecoveryTransaction<T>(
        RepositoryIdentity identity,
        Func<EiscDbContext,DateTimeOffset,Task<T>> operation,
        CancellationToken ct)
    {
        await using var db = Open(identity,"mutation_recovery");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = await InitializeAsync(db,ct);

        var active = await db.UserAccounts.AsNoTracking().AnyAsync(
            u => u.Id==identity.ActorId &&
                u.DisabledAt==null && u.Argon2Hash!=null &&
                u.TotpSecret!=null &&
                (u.Roles.Contains("coordinator") ||
                 u.Roles.Contains("biller") ||
                 u.Roles.Contains("supervisor") ||
                 u.Roles.Contains("evaluator")),ct);

        if (!active)
            throw new UnauthorizedAccessException("Recovery access denied.");

        var result = await operation(db,now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return result;
    }

    private static async Task RequireRecoveryScope(
        EiscDbContext db,RepositoryIdentity identity,
        string path,DateTimeOffset now,CancellationToken ct)
    {
        var target = RecoveryTarget(path);

        if (target.Purpose=="delegated_followup")
        {
            var report=Uri.UnescapeDataString(path.Split('/')[6]);
            try
            {
                _=await db.Database.SqlQuery<string>($"""
                    SELECT eisc_delegated_followup_reconciliation({target.TargetId},{identity.ActorId},{report},
                        NULL::text,NULL::text)::text AS "Value"
                    """).SingleAsync(ct);
            }
            catch (Npgsql.PostgresException e) when (e.SqlState=="42501")
            {
                throw new UnauthorizedAccessException("Delegated followup recovery access denied.");
            }
            return;
        }

        if (target.Purpose=="delegated_handoff")
        {
            // The historical read guard enforces the same current primary,
            // case and required event/intake scopes as the immutable write.
            var report=Uri.UnescapeDataString(path.Split('/')[6]);
            try
            {
                _=await db.Database.SqlQuery<string>($"""
                    SELECT eisc_delegated_work_handoff({target.TargetId},{identity.ActorId},{report},
                        NULL::text,NULL::text)::text AS "Value"
                    """).SingleAsync(ct);
            }
            catch (Npgsql.PostgresException e) when (e.SqlState=="42501")
            {
                throw new UnauthorizedAccessException("Delegated handoff recovery access denied.");
            }
            return;
        }

        if (target.Purpose=="delegated_work")
        {
            // Reuse the SECURITY DEFINER read guard in this very transaction.
            // Ordinary assignment authority is deliberately not consulted.
            var segments=path.Split('/');
            var proposal=Uri.UnescapeDataString(segments[6]);
            var task=Uri.UnescapeDataString(segments[8]);
            string json;
            try
            {
                json=await db.Database.SqlQuery<string>($"""
                    SELECT eisc_read_temporary_coverage({target.TargetId},{identity.ActorId})::text AS "Value"
                    """).SingleAsync(ct);
            }
            catch (Npgsql.PostgresException e) when (e.SqlState=="42501")
            {
                throw new UnauthorizedAccessException("Delegated recovery access denied.");
            }
            using var snapshot=JsonDocument.Parse(json);
            if (snapshot.RootElement.GetProperty("proposalId").GetString()!=proposal ||
                !snapshot.RootElement.GetProperty("tasks").EnumerateArray()
                    .Any(t=>t.GetProperty("taskId").GetString()==task))
                throw new UnauthorizedAccessException("Exact delegated recovery target required.");
            return;
        }

        if (target.Purpose=="supervision")
        {
            if (!await db.UserAccounts.AsNoTracking().AnyAsync(u=>u.Id==identity.ActorId &&
                    u.Roles.Contains("supervisor"),ct) ||
                !await db.Assignments.AsNoTracking().AnyAsync(a=>a.CaseId==target.TargetId &&
                    a.AgencyUserId==identity.ActorId && a.Role=="supervisor" &&
                    a.Scope=="coordination_assignment" && a.CreatedAt<=now &&
                    a.Start<=now && (a.End==null || a.End>now),ct))
                throw new UnauthorizedAccessException("Supervision recovery scope required.");
            return;
        }

        if (target.Purpose is "billing_review" or "billing_day")
        {
            var (role,scope)=target.Purpose=="billing_day"
                ? ("biller","billing") : ("supervisor","billing_review");
            if (!await db.UserAccounts.AsNoTracking().AnyAsync(u=>u.Id==identity.ActorId &&
                    u.Roles.Contains(role),ct) ||
                !await db.Assignments.AsNoTracking().AnyAsync(a=>a.CaseId==target.TargetId &&
                    a.AgencyUserId==identity.ActorId && a.Role==role &&
                    a.Scope==scope && a.CreatedAt<=now &&
                    a.Start<=now && (a.End==null || a.End>now),ct))
                throw new UnauthorizedAccessException("Billing recovery scope required.");
            return;
        }

        if (target.Purpose is "staffing" or "first_visit_task")
        {
            await AuthorizeAsync(db,identity,target.TargetId,now,ct);
            if (path.EndsWith("/staffing/monitoring",
                    StringComparison.Ordinal))
            {
                if (!await HasDocumentScopeAsync(
                    db,identity,target.TargetId,"staffing",now,ct))
                    throw new UnauthorizedAccessException(
                        "Monthly monitoring recovery scope required.");

                return;
            }

            var serviceId=Uri.UnescapeDataString(path.Split('/')[6]);
            if (!await HasDocumentScopeAsync(db,identity,target.TargetId,"staffing",now,ct) ||
                !await db.Services.AsNoTracking().AnyAsync(s => s.Id==serviceId &&
                    s.CaseId==target.TargetId && s.Discipline!="service_coordination",ct))
                throw new UnauthorizedAccessException("Staffing recovery scope required.");
            return;
        }

        if (target.Purpose=="closing")
        {
            await AuthorizeAsync(db,identity,target.TargetId,now,ct);
            if (!await HasDocumentScopeAsync(db,identity,target.TargetId,"transition",now,ct))
                throw new UnauthorizedAccessException("Closing recovery scope required.");
            return;
        }

        if (target.Purpose=="health_followup")
        {
            await AuthorizeAsync(db,identity,target.TargetId,now,ct);
            if (!await HasDocumentScopeAsync(db,identity,target.TargetId,"evaluation",now,ct))
                throw new UnauthorizedAccessException("Health follow-up recovery scope required.");
            return;
        }

        if (target.Purpose=="coordination")
        {
            await AuthorizeAsync(db,identity,target.TargetId,now,ct);
            if ((path.EndsWith("/referral-exception",StringComparison.Ordinal) ||
                 path.EndsWith("/referral-exception-source",StringComparison.Ordinal)) &&
                (!await HasDocumentScopeAsync(db,identity,target.TargetId,"intake",now,ct) ||
                 !await db.Cases.AsNoTracking().AnyAsync(c=>c.Id==target.TargetId &&
                    c.AssignedCoordinatorId==identity.ActorId,ct)))
                throw new UnauthorizedAccessException("Exception recovery scope required.");
            return;
        }

        if (target.Purpose=="evaluation")
        {
            var eligible = await ReadEligibleEvaluationOwnersAsync(
                db,identity.AgencyId,target.TargetId,now,ct);

            if (!eligible.Contains(
                    identity.ActorId,StringComparer.Ordinal))
                throw new UnauthorizedAccessException(
                    "Evaluation recovery access denied.");

            return;
        }

        var allowed = await db.Database.SqlQuery<bool>(
            $"""
            SELECT EXISTS (
                SELECT 1 FROM revenue_line l
                JOIN service s ON s.agency_id=l.agency_id
                    AND s.id=l.service_id AND s.case_id=l.case_id
                JOIN assignment a ON a.agency_id=l.agency_id
                    AND a.case_id=l.case_id
                JOIN user_account u ON u.agency_id=a.agency_id
                    AND u.id=a.agency_user_id
                WHERE l.agency_id={identity.AgencyId}
                    AND l.id={target.TargetId}
                    AND s.discipline='service_coordination'
                    AND a.agency_user_id={identity.ActorId}
                    AND a.role='biller' AND a.scope='billing'
                    AND a."start"<={now}
                    AND (a."end" IS NULL OR a."end">{now})
                    AND u.disabled_at IS NULL
                    AND u.argon2_hash IS NOT NULL
                    AND u.totp_secret IS NOT NULL
                    AND 'biller'=ANY(u.roles)
            ) AS "Value"
            """).SingleAsync(ct);

        if (!allowed)
            throw new UnauthorizedAccessException("Recovery access denied.");
    }

    private static async Task<PendingBrowserMutation?> CurrentRecovery(
        EiscDbContext db,RepositoryIdentity identity,CancellationToken ct)
    {
        var json = await db.Database.SqlQuery<string>(
            $"""
            SELECT jsonb_build_object(
                'requestKey',request_key,
                'path',path,
                'expectedVersion',expected_version,
                'payload',payload,
                'state',state,
                'attempts',attempt_count,
                'statusCode',status_code,
                'createdAt',created_at
            )::text AS "Value"
            FROM browser_mutation_pending
            WHERE agency_id={identity.AgencyId}
                AND actor_id={identity.ActorId}
            """).SingleOrDefaultAsync(ct);

        return json is null ? null :
            JsonSerializer.Deserialize<PendingBrowserMutation>(
                json,RecoveryJson)
            ?? throw new InvalidOperationException("Recovery record invalid.");
    }

    private static void RecoveryAudit(
        EiscDbContext db,RepositoryIdentity identity,string action,
        PendingBrowserMutation entry,DateTimeOffset now)
    {
        var purpose = RecoveryTarget(entry.Path).Purpose;

        AddAudit(db,identity with { Purpose=purpose=="billing_day" ? "billing" : purpose=="billing_review" ? "audit" : purpose is "staffing" or "first_visit_task" or "supervision" or "closing" or "health_followup" or "delegated_work" or "delegated_handoff" or "delegated_followup" ? "coordination" : purpose },action,
            "browser_mutation",entry.RequestKey,
            Hash(new {
                entry.RequestKey,entry.Path,entry.ExpectedVersion,
                entry.Payload,entry.State,entry.Attempts,entry.StatusCode
            }),now);
    }

    public Task<PendingBrowserMutation?> ReadRecoveryAsync(
        RepositoryIdentity identity,CancellationToken ct = default) =>
        RecoveryTransaction<PendingBrowserMutation?>(
            identity,async (db,now) =>
            {
                var current = await CurrentRecovery(db,identity,ct);
                if (current is not null)
                {
                    await RequireRecoveryScope(db,identity,current.Path,now,ct);
                    RecoveryAudit(db,identity,"browser_recovery_read",current,now);
                }
                return current;
            },ct);

    public Task<PendingBrowserMutation> PrepareRecoveryAsync(
        RepositoryIdentity identity,string key,string path,string version,
        string payload,CancellationToken ct = default)
    {
        var target = RecoveryTarget(path);

        if (string.IsNullOrWhiteSpace(key) || key.Length>200 ||
            key.Any(char.IsControl) || key.Contains(',') ||
            string.IsNullOrWhiteSpace(version) || version.Length>200)
            throw new ArgumentException("Invalid recovery identity.");

        if (target.Purpose is "delegated_work" or "delegated_handoff" or "delegated_followup")
        {
            if (version!="new" || key.Length!=32 ||
                key.Any(c=>c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
                throw new ArgumentException("Exact new delegated submission identity required.");
        }
        else if (target.Purpose=="billing_review")
        {
            // The key becomes the identifier of the recorded decision.
            if (!Guid.TryParseExact(key,"N",out _) || key.Any(char.IsAsciiLetterUpper) ||
                !int.TryParse(version,NumberStyles.None,CultureInfo.InvariantCulture,out _))
                throw new ArgumentException("Exact billing decision identity required.");
        }
        else if (target.Purpose=="billing_day")
        {
            if (version!="0" || !Guid.TryParse(key,out _))
                throw new ArgumentException("Exact new billing day required.");
        }
        else if (target.Purpose=="supervision")
        {
            // The key becomes the identifier of the recorded decision.
            if (!Guid.TryParseExact(key,"N",out _) || key.Any(char.IsAsciiLetterUpper) ||
                !int.TryParse(version,NumberStyles.None,CultureInfo.InvariantCulture,out var decided) ||
                (path.EndsWith("/end",StringComparison.Ordinal) && decided!=0))
                throw new ArgumentException("Exact supervision decision identity required.");
        }
        else if (target.Purpose=="staffing")
        {
            if (!int.TryParse(version,NumberStyles.None,CultureInfo.InvariantCulture,
                    out var staffingVersion) || staffingVersion<0)
                throw new ArgumentException("Invalid staffing version.");
        }
        else if (target.Purpose is "closing" or "health_followup" or "first_visit_task")
        {
            // Each of these is recorded once per case or service.
            if (version!="0")
                throw new ArgumentException("Invalid initial version.");
        }
        else if (target.Purpose=="evaluation")
        {
            if (!int.TryParse(version,NumberStyles.None,
                    CultureInfo.InvariantCulture,out var evaluationVersion)
                || evaluationVersion<0 ||
                (path.EndsWith("/complete",StringComparison.Ordinal)
                    && evaluationVersion<1))
                throw new ArgumentException(
                    "Invalid evaluation responsibility version.");
        }
        else if (target.Purpose=="coordination" && path.EndsWith("/referral-exception",StringComparison.Ordinal))
        {
            if (!int.TryParse(version,NumberStyles.None,CultureInfo.InvariantCulture,out var exceptionVersion) || exceptionVersion<0)
                throw new ArgumentException("Invalid exception report version.");
        }
        else if (target.Purpose=="coordination" &&
                 (path.EndsWith("/contacts",StringComparison.Ordinal) ||
                  path.EndsWith("/referral-exception-source",StringComparison.Ordinal)))
        {
            // New contacts use "new". PAPONE corrections use the
            // generated ID of their exact predecessor event.
            if (version!="new" &&
                !Guid.TryParseExact(version,"N",out _))
                throw new ArgumentException("Invalid contact version.");
        }
        else
        {
            var needsNew = target.Purpose=="coordination" &&
                !path.EndsWith("/close",StringComparison.Ordinal);

            if (needsNew ? version!="new" :
                !int.TryParse(version,NumberStyles.None,
                    CultureInfo.InvariantCulture,out var revision)
                    || revision<1)
                throw new ArgumentException("Invalid expected version.");
        }

        if (payload is null || Encoding.UTF8.GetByteCount(payload)>1048576)
            throw new ArgumentException("Invalid recovery payload.");

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind!=JsonValueKind.Object)
                throw new ArgumentException("Object payload required.");

            if (target.Purpose=="delegated_work")
                _=DelegatedBrowserReport.Parse(payload);
            if (target.Purpose=="delegated_handoff")
                _=DelegatedBrowserHandoff.Parse(payload);
            if (target.Purpose=="delegated_followup")
                _=DelegatedBrowserFollowup.Parse(payload,path.EndsWith("/reconcile",StringComparison.Ordinal));

            if ((target.Purpose is "health_followup" or "first_visit_task" or "billing_day" ||
                 (target.Purpose=="supervision" && path.EndsWith("/end",StringComparison.Ordinal))) &&
                document.RootElement.EnumerateObject().Any())
                throw new ArgumentException("This action takes no input.");

            if (target.Purpose=="closing")
            {
                // The plan takes no input. The other steps name one evidence record.
                var fields=document.RootElement.EnumerateObject().ToArray();
                if (path.EndsWith("/plan",StringComparison.Ordinal)
                    ? fields.Length!=0
                    : fields.Length!=1 || fields[0].Name!="evidenceId" ||
                        fields[0].Value.ValueKind!=JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(fields[0].Value.GetString()) ||
                        fields[0].Value.GetString()!.Length>200 ||
                        fields[0].Value.GetString()!.Any(char.IsControl))
                    throw new ArgumentException("Exact closing evidence reference required.");
            }

            // Bind the recovery envelope to the exact contact version.
            // The business tool still checks ownership, case scope,
            // current predecessor and immutable activity facts.
            if (target.Purpose=="coordination" &&
                (path.EndsWith("/contacts",StringComparison.Ordinal) ||
                 path.EndsWith("/referral-exception-source",StringComparison.Ordinal)))
            {
                var hasPredecessor=document.RootElement.TryGetProperty(
                    "previousEventId",out var predecessor);

                if (version=="new")
                {
                    if (hasPredecessor &&
                        predecessor.ValueKind!=JsonValueKind.Null)
                        throw new ArgumentException(
                            "New contact cannot have a predecessor.");
                }
                else if (!hasPredecessor ||
                         predecessor.ValueKind!=JsonValueKind.String ||
                         !string.Equals(predecessor.GetString(),version,
                             StringComparison.Ordinal))
                {
                    throw new ArgumentException(
                        "Contact predecessor version mismatch.");
                }
            }

            // Identity and case authority are derived by the
            // server. The claim accepts no client-selected owner.
            if (target.Purpose=="evaluation")
            {
                if (path.EndsWith("/claim",StringComparison.Ordinal))
                {
                    if (document.RootElement.EnumerateObject().Any())
                        throw new ArgumentException(
                            "Evaluation claim does not accept payload fields.");
                }
                else
                {
                    if (document.RootElement.EnumerateObject().Count()!=1 ||
                        !document.RootElement.TryGetProperty(
                            "sourceBlobId",out var source) ||
                        source.ValueKind!=JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(source.GetString()) ||
                        source.GetString()!.Length>200 ||
                        source.GetString()!.Any(char.IsControl))
                        throw new ArgumentException(
                            "Exact completion source reference required.");
                }
            }
        }
        catch (JsonException)
        {
            throw new ArgumentException("Invalid recovery payload.");
        }

        return RecoveryTransaction(identity,async (db,now) =>
        {
            await RequireRecoveryScope(db,identity,path,now,ct);

            var existing = await CurrentRecovery(db,identity,ct);

            if (existing is not null)
            {
                if (existing.RequestKey!=key || existing.Path!=path ||
                    existing.ExpectedVersion!=version ||
                    existing.Payload!=payload)
                    throw new InvalidOperationException(
                        "Another recovery request remains outstanding.");

                return existing;
            }

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO browser_mutation_pending(
                    agency_id,actor_id,request_key,path,expected_version,
                    payload,created_by,created_at)
                VALUES(
                    {identity.AgencyId},{identity.ActorId},{key},{path},
                    {version},{payload},{identity.ActorId},{now})
                """,ct);

            var prepared = new PendingBrowserMutation(
                key,path,version,payload,"prepared",0,null,now);

            RecoveryAudit(db,identity,"browser_recovery_prepared",prepared,now);
            return prepared;
        },ct);
    }

    public Task<PendingBrowserMutation> BeginRecoveryAsync(
        RepositoryIdentity identity,string key,
        CancellationToken ct = default) =>
        RecoveryTransaction(identity,async (db,now) =>
        {
            var current = await CurrentRecovery(db,identity,ct)
                ?? throw new InvalidOperationException("Recovery request unavailable.");

            if (current.RequestKey!=key ||
                current.State is not ("prepared" or "attempted"))
                throw new InvalidOperationException("Recovery request not executable.");

            await RequireRecoveryScope(db,identity,current.Path,now,ct);

            var next = current with {
                State="attempted",Attempts=checked(current.Attempts+1)
            };

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE browser_mutation_pending
                SET state='attempted',attempt_count={next.Attempts}
                WHERE agency_id={identity.AgencyId}
                    AND actor_id={identity.ActorId}
                    AND request_key={key}
                """,ct);

            RecoveryAudit(db,identity,"browser_recovery_attempted",next,now);
            return next;
        },ct);

    public Task<bool> FinishRecoveryAsync(
        RepositoryIdentity identity,string key,int attempt,int status,
        CancellationToken ct = default) =>
        RecoveryTransaction(identity,async (db,now) =>
        {
            var current = await CurrentRecovery(db,identity,ct);

            if (current is null || current.RequestKey!=key ||
                current.State!="attempted" ||
                attempt<1 || attempt>current.Attempts)
                return false;

            await RequireRecoveryScope(db,identity,current.Path,now,ct);

            // These operations look for an earlier receipt of the same request
            // before they report a conflict. A conflict on any attempt therefore
            // proves that no earlier attempt was saved.
            var conclusive = status==409 && RecoveryTarget(current.Path).Purpose
                is "supervision" or "first_visit_task" or "billing_review" or "billing_day";

            var state = status==200 ? "confirmed" :
                conclusive || attempt==1 && current.Attempts==1 &&
                status is 400 or 403 or 409 or 415 or 428 or 429
                    ? "rejected" : null;

            // After an uncertain attempt, a later rejection
            // cannot prove that the original attempt failed.
            if (state is null) return false;

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                UPDATE browser_mutation_pending
                SET state={state},status_code={status}
                WHERE agency_id={identity.AgencyId}
                    AND actor_id={identity.ActorId}
                    AND request_key={key}
                """,ct);

            RecoveryAudit(db,identity,"browser_recovery_settled",
                current with { State=state,StatusCode=status },now);

            return true;
        },ct);

    public Task<bool> AcknowledgeRecoveryAsync(
        RepositoryIdentity identity,string key,
        CancellationToken ct = default) =>
        RecoveryTransaction(identity,async (db,now) =>
        {
            var current = await CurrentRecovery(db,identity,ct);

            if (current is null) return true;

            if (current.RequestKey!=key ||
                current.State is not ("confirmed" or "rejected"))
                throw new InvalidOperationException(
                    "Unresolved recovery request cannot be cleared.");

            await RequireRecoveryScope(db,identity,current.Path,now,ct);

            RecoveryAudit(db,identity,"browser_recovery_acknowledged",current,now);

            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                DELETE FROM browser_mutation_pending
                WHERE agency_id={identity.AgencyId}
                    AND actor_id={identity.ActorId}
                    AND request_key={key}
                """,ct);

            return true;
        },ct);
}
