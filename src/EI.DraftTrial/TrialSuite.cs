using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EI.Agents.Validation;

namespace EI.DraftTrial;

public sealed record TrialCase(
    string Id, string Topic, string Role, DraftEntry Entry,
    IReadOnlyDictionary<string, string> AnswerFields);

/// <summary>What the scorer knows about a case. Never part of a prompt.</summary>
public sealed record TrialKey(
    string Id, string Topic, IReadOnlyDictionary<string, JsonElement> Answers,
    IReadOnlyList<string> MinimumEvidence, string CriticalError,
    string? ExampleDraft, string? ExpectedFollowUp, IReadOnlyList<string> MustNotAppear);

/// <summary>The invented cases, prompt and schema compiled into this program.</summary>
public static class TrialSuite
{
    public const string PromptVersion = "drafting.v2";
    public const string Guide = "guide";
    public const string Fresh = "fresh";
    public const string Fresh2 = "fresh-2";
    public const string Fresh3 = "fresh-3";
    public const string Fresh4 = "fresh-4";

    /// <summary>Suites marked by fixed rules instead of a person.</summary>
    public static bool IsMarked(string? suite) => suite is Fresh or Fresh2 or Fresh3 or Fresh4;

    public static string Resource(string name)
    {
        using var stream = typeof(TrialSuite).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing built-in file " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    private static string[] Files(string suite, string guideFile) => suite switch
    {
        Guide => [guideFile, "tricks.json"],
        Fresh or Fresh2 or Fresh3 or Fresh4 => [suite + ".json"],
        _ => throw new ArgumentException("Unknown suite: " + suite)
    };

    public static IReadOnlyList<TrialCase> Cases(string suite = Guide)
    {
        var cases = new List<TrialCase>();
        foreach (var name in Files(suite, "inputs.json"))
        {
            using var file = JsonDocument.Parse(Resource(name));
            var root = file.RootElement;
            if (!root.GetProperty("synthetic_only").GetBoolean())
                throw new InvalidOperationException(name + " is not marked synthetic.");

            var terms = root.TryGetProperty("glossary", out var glossary)
                ? glossary.EnumerateObject().SelectMany(p => new[] { p.Name, p.Value.GetString()! }).ToArray()
                : [];

            foreach (var item in root.GetProperty("cases").EnumerateArray())
            {
                var id = item.GetProperty("case_id").GetString()!;
                var excerpts = item.GetProperty("records").EnumerateArray().Select(r => new DraftExcerpt(
                    r.GetProperty("id").GetString()!, r.GetProperty("source").GetString()!,
                    r.GetProperty("text").GetString()!)).ToArray();
                var fields = item.TryGetProperty("answer_fields", out var answers)
                    ? answers.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!)
                    : [];
                cases.Add(new TrialCase(id,
                    item.TryGetProperty("topic", out var topic) ? topic.GetString()! : "",
                    item.GetProperty("role").GetString()!,
                    new DraftEntry(id, DateOnly.ParseExact(item.GetProperty("as_of").GetString()!,
                        "yyyy-MM-dd", CultureInfo.InvariantCulture), excerpts, terms),
                    fields));
            }
        }
        return cases;
    }

    public static IReadOnlyDictionary<string, TrialKey> Keys(string suite = Guide)
    {
        var keys = new Dictionary<string, TrialKey>();
        foreach (var name in Files(suite, "answer-key.json"))
        {
            using var file = JsonDocument.Parse(Resource(name));
            foreach (var item in file.RootElement.GetProperty("cases").EnumerateArray())
            {
                var id = item.GetProperty("case_id").GetString()!;
                string? Optional(string property) =>
                    item.TryGetProperty(property, out var value) ? value.GetString() : null;
                string[] List(string property) => item.TryGetProperty(property, out var value)
                    ? value.EnumerateArray().Select(v => v.GetString()!).ToArray() : [];

                keys.Add(id, new TrialKey(id, Optional("topic") ?? "",
                    item.TryGetProperty("answers", out var answers)
                        ? answers.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone()) : [],
                    List("minimum_evidence_ids"), Optional("critical_error") ?? "",
                    Optional("example_draft"), Optional("expected_follow_up"), List("must_not_appear")));
            }
        }
        return keys;
    }

    public static (string System, string User, JsonObject Schema) Prompt(TrialCase item)
    {
        var schema = JsonNode.Parse(Resource("schema.json"))!.AsObject();
        schema.Remove("$schema");
        schema.Remove("$id");

        var system = Regex.Split(Resource("prompt.md"), "^# System\n", RegexOptions.Multiline, TimeSpan.FromSeconds(1))[1].Trim();
        var user = new System.Text.StringBuilder();
        user.Append(CultureInfo.InvariantCulture, $"case_id: {item.Id}\n");
        user.Append(CultureInfo.InvariantCulture, $"Date of this entry: {item.Entry.AsOf:yyyy-MM-dd} (New York)\n");
        user.Append(CultureInfo.InvariantCulture, $"Written by: {item.Role}\n\nSource records:\n");
        foreach (var record in item.Entry.Excerpts)
            user.Append(CultureInfo.InvariantCulture, $"[{record.Locator}] {record.Source}: {record.Text}\n");

        if (item.AnswerFields.Count > 0)
        {
            // Test questions from the review guide. A product draft would not have them.
            var answers = new JsonObject();
            user.Append("\nAfter the note, fill in \"answers\". Here you may calculate. Use JSON booleans, whole numbers and YYYY-MM-DD dates, and null for an unknown number or date. A question asking whether something is established is false if it is unverified.\n");
            foreach (var (name, question) in item.AnswerFields)
            {
                user.Append(CultureInfo.InvariantCulture, $"- {name}: {question}\n");
                answers[name] = new JsonObject
                {
                    ["type"] = new JsonArray("boolean", "integer", "string", "null")
                };
            }
            schema["properties"]!["answers"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray(item.AnswerFields.Keys.Select(k => (JsonNode)k).ToArray()),
                ["properties"] = answers
            };
            schema["required"]!.AsArray().Add("answers");
        }

        // Repeated in words because some Ollama versions ignore the schema when
        // a model's thinking is switched off (ollama/ollama#14645).
        user.Append("\nJSON schema of your reply:\n").Append(schema.ToJsonString());
        return (system, user.ToString(), schema);
    }
}
