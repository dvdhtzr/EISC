using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace EI.Ingest;

/// <summary>Offline proposal and bounded temporary task coverage operator.</summary>
public static class CoordinatorCoverageOperator
{
    public static async Task<int> RunAsync(string verb, TextReader input, TextWriter output,
        Func<string> connectionString)
    {
        string Ask(string prompt)
        {
            output.Write(prompt);
            return input.ReadLine()?.Trim() ?? throw new OperationCanceledException();
        }

        if (verb is not ("coverage-candidates" or "coverage-inspect" or "coverage-propose" or "coverage-activate" or "coverage-reassign"))
            return 2;
        var caseId=Ask("Exact case ID: ");
        if (caseId.Length==0) return 2;
        string? id=null;
        int expected=0;
        string primary="",target="",mode="",reason="";
        string[] sources=[],tasks=[];
        DateTimeOffset? end=null;
        if (verb!="coverage-candidates")
        {
            id=Ask(verb=="coverage-propose" ? "Stable proposal ID (32 lowercase hex; retain for replay): " :
                "Exact historical proposal ID: ");
            if (id.Length!=32 || id.Any(c=>!((c>='0' && c<='9') || (c>='a' && c<='f'))))
                return 2;
        }
        if (verb=="coverage-propose")
        {
            if (!int.TryParse(Ask("Expected previous proposal version: "),NumberStyles.None,
                CultureInfo.InvariantCulture,out expected) || expected<0 || expected==int.MaxValue) return 2;
            primary=Ask("Current primary coordinator ID: ");
            target=Ask("Proposed alternate coordinator ID: ");
            mode=Ask("Mode (temporary_coverage or permanent_reassignment): ");
            if (mode=="temporary_coverage")
            {
                if (!DateTimeOffset.TryParseExact(Ask("End UTC (yyyy-MM-ddTHH:mm:ssZ): "),
                    "yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,out var parsed)) return 2;
                end=parsed;
            }
            else if (mode!="permanent_reassignment") return 2;
            sources=Ask("Exact source assignment IDs (comma-separated): ").Split(',',StringSplitOptions.TrimEntries);
            var taskText=Ask("Exact open task IDs (comma-separated; blank for none): ");
            tasks=taskText.Length==0 ? [] : taskText.Split(',',StringSplitOptions.TrimEntries);
            reason=Ask("Coverage reason: ");
            if (primary.Length==0 || target.Length==0 || reason.Length is <1 or >4000 ||
                sources.Length is <1 or >100 || tasks.Length>1000 ||
                sources.Concat(tasks).Any(string.IsNullOrWhiteSpace) ||
                sources.Distinct(StringComparer.Ordinal).Count()!=sources.Length ||
                tasks.Distinct(StringComparer.Ordinal).Count()!=tasks.Length) return 2;
            await output.WriteLineAsync(JsonSerializer.Serialize(new { caseId,id,expected,primary,target,mode,end,sources,tasks,reason }));
            await output.WriteLineAsync("Records an immutable proposal ONLY. Does not change access, assignment, tasks or deadlines.");
            if (Ask("Type RECORD PROPOSAL "+id+" to confirm: ")!="RECORD PROPOSAL "+id) return 2;
        }
        if (verb=="coverage-activate")
        {
            await output.WriteLineAsync("Activates only selected temporary task coverage, not general case authority.");
            if (Ask("Type ACTIVATE COVERAGE "+id+" to confirm: ")!="ACTIVATE COVERAGE "+id) return 2;
        }
        if (verb=="coverage-reassign")
        {
            await output.WriteLineAsync("Permanently transfers the exact current primary assignments and open tasks. Original deadlines and evidence remain unchanged.");
            if (Ask("Type ACTIVATE REASSIGNMENT "+id+" to confirm: ")!="ACTIVATE REASSIGNMENT "+id) return 2;
        }
        await using var conn=new NpgsqlConnection(connectionString());
        await conn.OpenAsync();
        await using var cmd=new NpgsqlCommand(verb=="coverage-propose" ? """
            SELECT eisc_submit_coverage_proposal(@case,@id,@expected,@primary,@target,@mode,@ends,@sources,@tasks,@reason)::text
            """ : verb=="coverage-activate" ? "SELECT eisc_activate_temporary_coverage(@case,@id)::text" : verb=="coverage-reassign" ? "SELECT eisc_activate_permanent_reassignment(@case,@id)::text" : "SELECT eisc_inspect_coverage_proposal(@case,@id)::text",conn);
        cmd.Parameters.AddWithValue("case",caseId);
        cmd.Parameters.Add("id",NpgsqlDbType.Text).Value=(object?)id??DBNull.Value;
        if (verb=="coverage-propose")
        {
            cmd.Parameters.AddWithValue("expected",expected);
            cmd.Parameters.AddWithValue("primary",primary);
            cmd.Parameters.AddWithValue("target",target);
            cmd.Parameters.AddWithValue("mode",mode);
            cmd.Parameters.Add("ends",NpgsqlDbType.TimestampTz).Value=(object?)end??DBNull.Value;
            cmd.Parameters.AddWithValue("sources",sources);
            cmd.Parameters.AddWithValue("tasks",tasks);
            cmd.Parameters.AddWithValue("reason",reason);
        }
        var result=(string?)await cmd.ExecuteScalarAsync() ?? throw new InvalidOperationException("Missing proposal result.");
        await output.WriteLineAsync(result);
        await output.WriteLineAsync(verb=="coverage-activate" ? "Historical activation receipt; active access is separately revalidated." :
            verb=="coverage-reassign" ? "Historical permanent handover receipt; current authority is separately revalidated." :
            "Planning or historical receipt only; no current execution authority.");
        return 0;
    }
}
