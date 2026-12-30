using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EI.Agents.Validation;

namespace EI.DraftTrial;

/// <summary>One sentence put to the model. Right is null for a drafted sentence not known to be wrong.</summary>
public sealed record RereadItem(
    string Suite, string CaseId, string Text, IReadOnlyList<string> Locators, bool? Right, bool Drafted = false);

/// <summary>The model's answer. Supported is null when it gave no usable one.</summary>
public sealed record RereadAnswer(
    RereadItem Item, bool? Supported, string? Difference, bool BlockedByRules, string? Failure, double Seconds)
{
    /// <summary>No answer counts as an objection, so a failure never lets a sentence through.</summary>
    public bool Objects => Supported != true;
}

/// <summary>
/// A second reading of single sentences by the same local model, which is not
/// told that it wrote them, or whether they are right.
/// </summary>
public static class Rereading
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    public static IReadOnlyList<RereadItem> Labeled(params string[] suites) =>
        [.. (suites.Length > 0 ? suites : [TrialSuite.Fresh, TrialSuite.Fresh2]).SelectMany(suite => Marking.Keys(suite).Values
            .SelectMany(k => k.Sentences).Select(s => new RereadItem(suite, s.CaseId, s.Text, s.Locators, s.Right)))];

    /// <summary>The different sentences of a finished run. Its drafts often repeat one.</summary>
    public static IReadOnlyList<RereadItem> Drafted(TrialRun run)
    {
        var suite = run.Suite ?? TrialSuite.Guide;
        var cases = TrialSuite.Cases(suite).ToDictionary(c => c.Id);
        using var file = JsonDocument.Parse(TrialSuite.Resource("draft-errors.json"));
        var errors = file.RootElement.GetProperty("suites").TryGetProperty(suite, out var known)
            ? known.EnumerateArray().Select(e => (Case: e.GetProperty("case_id").GetString(), Pattern: e.GetProperty("pattern").GetString()!)).ToArray() : [];
        bool Wrong(string id, string text) => errors.Any(e => e.Case == id && Regex.IsMatch(text, e.Pattern, RegexOptions.IgnoreCase, Limit));

        return [.. run.Responses.Where(r => cases.ContainsKey(r.CaseId)).SelectMany(r =>
            Trial.Check(cases[r.CaseId], r).Statements.Select(s =>
                new RereadItem(suite, r.CaseId, s.Text, s.Locators, Wrong(r.CaseId, s.Text) ? false : null, true))).DistinctBy(i => (i.CaseId, i.Text))];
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

    public static async Task<IReadOnlyList<RereadAnswer>> RunAsync(
        ILocalModel model, string modelName, IReadOnlyList<RereadItem> items, Action<string> report, CancellationToken ct)
    {
        var installed = await model.FindAsync(modelName, ct);
        var cases = items.Select(i => i.Suite).Distinct().SelectMany(TrialSuite.Cases).ToDictionary(c => c.Id);
        var answers = new List<RereadAnswer>();

        foreach (var item in items)
        {
            var blocked = Blocked(cases[item.CaseId], item);
            var (system, user, schema) = Prompt(cases[item.CaseId], item.Text);
            try
            {
                var reply = await model.DraftAsync(installed.Name, system, user, schema, ct);
                using var json = JsonDocument.Parse(reply.Text);
                answers.Add(new RereadAnswer(item, json.RootElement.GetProperty("supported").GetBoolean(),
                    json.RootElement.GetProperty("difference").GetString(), blocked, null, reply.Seconds));
            }
            catch (Exception error) when (error is ModelFailedException or JsonException
                or KeyNotFoundException or InvalidOperationException)
            {
                answers.Add(new RereadAnswer(item, null, null, blocked, error.Message, 0));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            if (answers.Count % 20 == 0) report($"{answers.Count} of {items.Count}");
        }
        return answers;
    }

    internal static bool Blocked(TrialCase item, RereadItem sentence)
    {
        var reply = JsonSerializer.Serialize(new
        {
            case_id = item.Id,
            statements = new[] { new { section = "outcome", text = sentence.Text, by = "record", locators = sentence.Locators } },
            task = (object?)null, unknowns = Array.Empty<string>(), review = "required"
        });
        var draft = DraftValidator.Check(item.Entry, reply);
        return draft.RejectedReason is not null || draft.All.Any(s => s.Verdict == DraftVerdict.Blocked);
    }

    public static string Summary(string modelName, IReadOnlyList<RereadAnswer> answers)
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');

        Line($"Second reading by {modelName}: {answers.Count} sentences, median {Trial.Median(answers.Where(a => a.Seconds > 0).Select(a => a.Seconds)) ?? 0} s each");
        Line($"No usable answer: {answers.Count(a => a.Supported is null)}");

        foreach (var group in answers.Where(a => !a.Item.Drafted).GroupBy(a => a.Item.Suite))
        {
            var wrong = group.Where(a => a.Item.Right == false).ToArray();
            var right = group.Where(a => a.Item.Right == true).ToArray();
            Line($"{group.Key}, labeled by hand:");
            Line($"  Wrong sentences caught: model {wrong.Count(a => a.Objects)}, rules {wrong.Count(a => a.BlockedByRules)}, either {wrong.Count(a => a.Objects || a.BlockedByRules)}, of {wrong.Length}");
            Line($"  Right sentences objected to: model {right.Count(a => a.Objects)}, rules {right.Count(a => a.BlockedByRules)}, either {right.Count(a => a.Objects || a.BlockedByRules)}, of {right.Length}");
            foreach (var a in wrong.Where(a => !a.Objects)) Line($"    {a.Item.CaseId} missed: {a.Item.Text}");
            foreach (var a in right.Where(a => a.Objects)) Line($"    {a.Item.CaseId} false alarm: {a.Item.Text} [{a.Difference ?? a.Failure}]");
        }

        foreach (var group in answers.Where(a => a.Item.Drafted).GroupBy(a => a.Item.Suite))
        {
            Line($"{group.Key}, sentences from a draft: {group.Count(a => a.Objects)} of {group.Count()} objected to");
            foreach (var a in group.Where(a => a.Objects)) Line($"    {a.Item.CaseId} {a.Item.Text} [{a.Difference ?? a.Failure}]");
        }
        return text.ToString();
    }
}
