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

/// <summary>The sentences for the second reader, and its question about a whole sentence.</summary>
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
}
