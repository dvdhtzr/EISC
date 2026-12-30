using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EI.Agents.Validation;

namespace EI.DraftTrial;

/// <summary>
/// One sentence or follow-up task put to the model. Right is null for a drafted
/// one not known to be wrong.
/// </summary>
public sealed record RereadItem(
    string Suite, string CaseId, string Text, IReadOnlyList<string> Locators, bool? Right, bool Drafted = false,
    bool IsTask = false, string? Due = null);

/// <summary>The sentences for the second reader, and its question about a whole sentence.</summary>
public static class Rereading
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    public static IReadOnlyList<RereadItem> Labeled(params string[] suites) =>
        [.. (suites.Length > 0 ? suites : [TrialSuite.Fresh, TrialSuite.Fresh2]).SelectMany(suite => Marking.Keys(suite).Values
            .SelectMany(k => k.Sentences).Select(s => new RereadItem(suite, s.CaseId, s.Text, s.Locators, s.Right)))];

    /// <summary>Follow-up tasks labeled by hand. They cite every record, so only what they ask for is judged.</summary>
    public static IReadOnlyList<RereadItem> LabeledTasks(params string[] suites)
    {
        using var file = JsonDocument.Parse(TrialSuite.Resource("task-labels.json"));
        return [.. suites.SelectMany(suite =>
        {
            var cases = TrialSuite.Cases(suite).ToDictionary(c => c.Id);
            return file.RootElement.GetProperty("suites").GetProperty(suite).EnumerateArray().Select(t =>
            {
                var id = t.GetProperty("case_id").GetString()!;
                return new RereadItem(suite, id, t.GetProperty("text").GetString()!,
                    [.. cases[id].Entry.Excerpts.Select(e => e.Locator)], t.GetProperty("right").GetBoolean(), IsTask: true,
                    Due: t.TryGetProperty("due", out var due) ? due.GetString() : null);
            }).ToArray();
        })];
    }

    /// <summary>The different sentences and tasks of a finished run. Its drafts often repeat one.</summary>
    public static IReadOnlyList<RereadItem> Drafted(TrialRun run)
    {
        var suite = run.Suite ?? TrialSuite.Guide;
        var cases = TrialSuite.Cases(suite).ToDictionary(c => c.Id);
        using var file = JsonDocument.Parse(TrialSuite.Resource("draft-errors.json"));
        var errors = file.RootElement.GetProperty("suites").TryGetProperty(suite, out var known)
            ? known.EnumerateArray().Select(e => (Case: e.GetProperty("case_id").GetString(), Pattern: e.GetProperty("pattern").GetString()!,
                IsTask: e.TryGetProperty("task", out var task) && task.GetBoolean())).ToArray() : [];
        bool Wrong(string id, string text, bool isTask) =>
            errors.Any(e => e.Case == id && e.IsTask == isTask && Regex.IsMatch(text, e.Pattern, RegexOptions.IgnoreCase, Limit));

        return [.. run.Responses.Where(r => cases.ContainsKey(r.CaseId)).SelectMany(r =>
        {
            var draft = Trial.Check(cases[r.CaseId], r);
            return draft.All.Select(s => (Statement: s, IsTask: ReferenceEquals(s, draft.Task))).Select(x =>
                new RereadItem(suite, r.CaseId, x.Statement.Text, x.Statement.Locators,
                    Wrong(r.CaseId, x.Statement.Text, x.IsTask) ? false : null, true, x.IsTask, x.Statement.Due));
        }).DistinctBy(i => (i.CaseId, i.Text, i.IsTask))];
    }

    public static (string System, string User, JsonObject Schema) Prompt(TrialCase item, string sentence)
    {
        var system = Regex.Split(TrialSuite.Resource("reread.md"), "^# System\n", RegexOptions.Multiline, Limit)[1].Trim();
        var user = new StringBuilder();
        user.Append(CultureInfo.InvariantCulture, $"Date of the note: {item.Entry.AsOf:yyyy-MM-dd} (New York)\n\nSource records:\n");
        foreach (var record in item.Entry.Excerpts)
            user.Append(CultureInfo.InvariantCulture, $"[{record.Locator}] {record.Source}: {record.Text}\n");
        user.Append(CultureInfo.InvariantCulture, $"\nSentence to check:\n{sentence}\n");

        static JsonObject Text() => new() { ["type"] = "string" };
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("record_words", "difference", "supported"),
            ["properties"] = new JsonObject
            {
                ["record_words"] = Text(),
                ["difference"] = Text(),
                ["supported"] = new JsonObject { ["type"] = "boolean" }
            }
        };
        user.Append("\nJSON schema of your reply:\n").Append(schema.ToJsonString());
        return (system, user.ToString(), schema);
    }

    internal static bool Blocked(TrialCase item, RereadItem sentence)
    {
        if (sentence.IsTask) return TaskBlocked(item, sentence);
        var reply = JsonSerializer.Serialize(new
        {
            case_id = item.Id,
            statements = new[] { new { section = "outcome", text = sentence.Text, by = "record", locators = sentence.Locators } },
            task = (object?)null, unknowns = Array.Empty<string>(), review = "required"
        });
        var draft = DraftValidator.Check(item.Entry, reply);
        return draft.RejectedReason is not null || draft.All.Any(s => s.Verdict == DraftVerdict.Blocked);
    }

    // A draft needs a statement, so the first record stands in. Only the task's verdict counts.
    private static bool TaskBlocked(TrialCase item, RereadItem task)
    {
        var first = item.Entry.Excerpts[0];
        var draft = DraftValidator.Check(item.Entry, JsonSerializer.Serialize(new
        {
            case_id = item.Id,
            statements = new[] { new { section = "outcome", text = first.Text, by = "record", locators = new[] { first.Locator } } },
            task = new { text = task.Text, owner = "coordinator", due = task.Due, locators = task.Locators },
            unknowns = Array.Empty<string>(), review = "required"
        }));
        return draft.RejectedReason is not null || draft.Task?.Verdict == DraftVerdict.Blocked;
    }
}
