using System.Security.Cryptography;
using EI.Agents;
using EI.Data.Authentication;
using Npgsql;

namespace EI.Api;

internal static class AdminBrowserEndpoints
{
    private sealed record LifecycleBody(bool Disabled);
    private sealed record ProvisionBody(string ActorId, string Username, string Role, string Password, string TotpSecretBase64);

    private static async Task<IResult> RunAsync(HttpContext http, BrowserCallContextAuthenticator auth, string cs, string agency, bool mutation, Func<NpgsqlConnection, CallContext, CancellationToken, Task<IResult>> work)
    {
        var context = await auth.TryAuthenticateAsync(http.Request.Cookies[BrowserRequestBoundary.SessionCookie], BrowserRequestBoundary.ReadCsrfHeader(http), mutation, ToolPurpose.Administration, http.RequestAborted);
        if (context is null) return Results.Unauthorized();
        if (!context.Roles.Contains("admin", StringComparer.Ordinal)) return Results.StatusCode(403);
        await using var db = new NpgsqlConnection(cs);
        await db.OpenAsync(http.RequestAborted);
        await using var scope = new NpgsqlCommand("SELECT set_config('eisc.agency_id',@agency,true)", db);
        scope.Parameters.AddWithValue("agency", agency);
        await scope.ExecuteNonQueryAsync(http.RequestAborted);
        return await work(db, context, http.RequestAborted);
    }

    private static async Task WriteAsync(HttpContext http, Task<IResult> operation) => await (await operation).ExecuteAsync(http);

    internal static void Install(WebApplication app, BrowserCallContextAuthenticator auth, BrowserAuthenticationRepository authentication, string cs, string agency)
    {
        app.MapGet("/api/admin/accounts", async (HttpContext http) => await WriteAsync(http, RunAsync(http, auth, cs, agency, false, async (db, _, ct) =>
        {
            await using var q = new NpgsqlCommand("SELECT id,username,roles,disabled_at,created_at,(SELECT count(*) FROM browser_session s WHERE s.agency_id=u.agency_id AND s.actor_id=u.id AND s.revoked_at IS NULL AND s.absolute_expires_at>clock_timestamp()) FROM user_account u WHERE agency_id=@agency ORDER BY id", db);
            q.Parameters.AddWithValue("agency", agency);
            await using var r = await q.ExecuteReaderAsync(ct);
            var rows = new List<object>();
            while (await r.ReadAsync(ct)) rows.Add(new { actorId=r.GetString(0), username=r.GetString(1), roles=r.GetFieldValue<string[]>(2), disabledAt=r.IsDBNull(3)?(DateTimeOffset?)null:r.GetFieldValue<DateTimeOffset>(3), createdAt=r.GetFieldValue<DateTimeOffset>(4), activeSessions=r.GetFieldValue<long>(5) });
            return Results.Ok(new { agencyId=agency, accounts=rows });
        })));

        app.MapGet("/api/admin/audit", async (HttpContext http) => await WriteAsync(http, RunAsync(http, auth, cs, agency, false, async (db, _, ct) =>
        {
            await using var q = new NpgsqlCommand("SELECT actor_id,action,target_kind,target_id,\"at\" FROM audit_event WHERE agency_id=@agency ORDER BY \"at\" DESC LIMIT 200", db);
            q.Parameters.AddWithValue("agency", agency);
            await using var r = await q.ExecuteReaderAsync(ct);
            var rows = new List<object>();
            while (await r.ReadAsync(ct)) rows.Add(new { actorId=r.GetString(0), action=r.GetString(1), targetKind=r.GetString(2), targetId=r.GetString(3), at=r.GetFieldValue<DateTimeOffset>(4) });
            return Results.Ok(new { entries=rows });
        })));

        app.MapPost("/api/admin/accounts/{actorId}/lifecycle", async (HttpContext http, string actorId) =>
        {
            var body = await http.Request.ReadFromJsonAsync<LifecycleBody>(http.RequestAborted) ?? new LifecycleBody(false);
            await WriteAsync(http, RunAsync(http, auth, cs, agency, true, async (db, context, ct) =>
            {
                await using var q = new NpgsqlCommand("SELECT eisc_admin_set_disabled(@agency,@issuer,@actor,@disabled)", db);
                q.Parameters.AddWithValue("agency",agency); q.Parameters.AddWithValue("issuer",context.ActorId); q.Parameters.AddWithValue("actor",actorId); q.Parameters.AddWithValue("disabled",body.Disabled);
                return (await q.ExecuteScalarAsync(ct)) is true ? Results.Ok(new { actorId, disabled=body.Disabled }) : Results.NotFound();
            }));
        });

        app.MapPost("/api/admin/accounts/{actorId}/revoke-sessions", async (HttpContext http, string actorId) => await WriteAsync(http, RunAsync(http, auth, cs, agency, true, async (db, context, ct) =>
        {
            await using var q = new NpgsqlCommand("SELECT eisc_admin_revoke_sessions(@agency,@issuer,@actor)", db);
            q.Parameters.AddWithValue("agency",agency); q.Parameters.AddWithValue("issuer",context.ActorId); q.Parameters.AddWithValue("actor",actorId);
            return Results.Ok(new { actorId, revokedSessions=(int)(await q.ExecuteScalarAsync(ct) ?? 0) });
        })));

        app.MapPost("/api/admin/accounts", async (HttpContext http) =>
        {
            var body = await http.Request.ReadFromJsonAsync<ProvisionBody>(http.RequestAborted);
            if (body is null || body.Password.Length < 15 || body.Password.Length > 1024 || body.TotpSecretBase64.Length > 128)
            { http.Response.StatusCode = 400; return; }
            await WriteAsync(http, RunAsync(http, auth, cs, agency, true, async (_, context, ct) =>
            {
                byte[] secret;
                try { secret = Convert.FromBase64String(body.TotpSecretBase64); }
                catch (FormatException) { return Results.BadRequest(new { code = "invalid_totp_seed" }); }
                if (secret.Length != 20) return Results.BadRequest(new { code = "invalid_totp_seed" });
                var created = await authentication.ProvisionAccountAsync(context.ActorId, body.ActorId, body.Username, body.Role, body.Password, secret, ct);
                CryptographicOperations.ZeroMemory(secret);
                return created ? Results.Ok(new { actorId = body.ActorId }) : Results.Conflict(new { code = "account_exists" });
            }));
        });

        app.MapPost("/api/admin/accounts/{actorId}/reenroll", async (HttpContext http, string actorId) =>
        {
            var body = await http.Request.ReadFromJsonAsync<ProvisionBody>(http.RequestAborted);
            if (body is null || body.Password.Length < 15 || body.Password.Length > 1024 || body.TotpSecretBase64.Length > 128)
            { http.Response.StatusCode = 400; return; }
            await WriteAsync(http, RunAsync(http, auth, cs, agency, true, async (_, context, ct) =>
            {
                byte[] secret;
                try { secret = Convert.FromBase64String(body.TotpSecretBase64); }
                catch (FormatException) { return Results.BadRequest(new { code = "invalid_totp_seed" }); }
                if (secret.Length != 20) return Results.BadRequest(new { code = "invalid_totp_seed" });
                var ok = await authentication.ReenrollAccountAsync(context.ActorId, actorId, body.Username, body.Password, secret, ct);
                CryptographicOperations.ZeroMemory(secret);
                return ok ? Results.Ok(new { actorId }) : Results.NotFound();
            }));
        });
    }
}
