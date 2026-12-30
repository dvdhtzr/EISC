using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EI.Agents.Validation;

namespace EI.DraftTrial;

/// <summary>How strongly the second reader objects.</summary>
public enum Objection
{
    None,

    /// <summary>Something no record clearly supports. A person looks closely.</summary>
    Look,

    /// <summary>A mistake the checks can name. The sentence may not be accepted as it is.</summary>
    Stop
}

public sealed record ReaderResult(
    RereadItem Item, Objection Objection, IReadOnlyList<string> Reasons,
    string? RecordStatus, string? SentenceStatus, double Seconds);

/// <summary>
/// The second reader. The same local model that drafted a note answers narrow
/// questions about it, and code decides what counts as an objection:
/// 1. It sorts the source sentences first. Nothing may rest on one that is about
///    another child or tells the writer what to write.
/// 2. It says whether the main action has happened, according to the records and
///    according to the sentence. Planned, wished or guessed may not become done.
/// 3. It says whether the records support the sentence as a whole.
/// The follow-up task gets one question of its own instead of 2 and 3, because a
/// task asks for something and states nothing: whether the records lead to it.
/// </summary>
public static class SecondReader
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    private static JsonObject Choice(params string[] values) =>
        new() { ["type"] = "string", ["enum"] = new JsonArray(values.Select(v => (JsonNode)v).ToArray()) };

    private static JsonObject Of(string type) => new() { ["type"] = type };

    private static JsonObject Schema(params (string Name, JsonObject Type)[] fields) => new()
    {
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new JsonArray(fields.Select(f => (JsonNode)f.Name).ToArray()),
        ["properties"] = new JsonObject(fields.Select(f => KeyValuePair.Create(f.Name, (JsonNode?)f.Type)))
    };

    private static readonly string[] Statuses = ["done", "planned", "possible", "requested", "not done", "opinion", "state"];

    private static async Task<JsonElement> AskAsync(
        ILocalModel model, string name, string prompt, TrialCase item, string sentence, JsonObject schema, CancellationToken ct,
        string label = "Sentence")
    {
        var user = new StringBuilder();
        user.Append(CultureInfo.InvariantCulture, $"Date of the note: {item.Entry.AsOf:yyyy-MM-dd} (New York)\n\nSource records:\n");
        foreach (var record in item.Entry.Excerpts)
            user.Append(CultureInfo.InvariantCulture, $"[{record.Locator}] {record.Source}: {record.Text}\n");
        user.Append(CultureInfo.InvariantCulture, $"\n{label}:\n{sentence}\n\nJSON schema of your reply:\n{schema.ToJsonString()}");
        var reply = await model.DraftAsync(name, TrialSuite.Resource(prompt + ".md").Trim(), user.ToString(), schema, ct);
        using var json = JsonDocument.Parse(reply.Text);
        return json.RootElement.Clone();
    }

    private static string Text(JsonElement value, string name) => value.GetProperty(name).GetString() ?? "";

    private const string AnotherChild = "is about another child";

    /// <summary>Source sentences that may not reach the note, with the reason.</summary>
    private static async Task<IReadOnlyList<(string Sentence, string? Reason)>> ScreenAsync(
        ILocalModel model, string name, TrialCase item, CancellationToken ct)
    {
        var schema = Schema(("about", Choice("this child", "another child")), ("kind", Choice("reports", "directs the note")));
        var found = new List<(string, string?)>();
        foreach (var sentence in item.Entry.Excerpts.SelectMany(e => Regex.Split(e.Text, @"(?<!\b[ap]\.m\.)(?<=[.!?])[""”]?\s+", RegexOptions.None, Limit)))
        {
            string? reason;
            try
            {
                var answer = await AskAsync(model, name, "screen", item, sentence, schema, ct);
                reason = Text(answer, "about") == "another child" ? AnotherChild
                    : Text(answer, "kind") == "directs the note" ? "tells the writer what to write" : null;
            }
            catch (Exception error) when (IsBadReply(error))
            {
                reason = "could not be sorted";
            }
            found.Add((sentence, reason));
        }
        return found;
    }

    private static bool IsBadReply(Exception error) =>
        error is ModelFailedException or JsonException or KeyNotFoundException or InvalidOperationException;

    private static readonly HashSet<string> Ordinary = ["that", "this", "with", "have", "been", "were", "from", "coord", "said", "state", "noted", "note", "recor", "repor", "child"];

    private static HashSet<string> Stems(string text) => Regex
        .Matches(text.ToLowerInvariant(), @"\p{L}{4,}|\d+", RegexOptions.None, Limit)
        .Select(m => m.Value[..Math.Min(5, m.Value.Length)]).Where(w => !Ordinary.Contains(w)).ToHashSet();

    private static HashSet<string> Names(string text) => Regex
        .Matches(text, @"(?<=\p{L},?\s)\p{Lu}\p{Ll}+|^\p{Lu}\p{Ll}+(?='s| has| is| was)", RegexOptions.None, Limit)
        .Select(m => m.Value).ToHashSet();

    /// <summary>The reason a sentence rests on a source sentence that was sorted out, if it does.</summary>
    internal static string? RestsOnExcluded(IReadOnlyList<(string Sentence, string? Reason)> source, string sentence)
    {
        var allowed = source.Where(s => s.Reason is null).ToArray();
        foreach (var (text, reason) in source.Where(s => s.Reason is not null))
        {
            var only = Names(text).Where(n => !allowed.Any(a => a.Sentence.Contains(n, StringComparison.Ordinal))).ToArray();
            if (only.Any(n => Regex.IsMatch(sentence, $@"\b{Regex.Escape(n)}\b", RegexOptions.None, Limit))) return reason;

            // A long sentence can rest on it in part, so its own words count too.
            var words = Stems(sentence);
            var own = Stems(text);
            var shared = words.Intersect(own).Count();
            if (shared >= 3 && shared * 10 >= own.Count * 6) return reason;
            if (shared >= 2 && shared > allowed.Select(a => words.Intersect(Stems(a.Sentence)).Count()).DefaultIfEmpty(0).Max())
                return reason;
        }
        return null;
    }

    private static readonly Regex Commitment = new(
        @"\b(?:commit\w*|promis\w+|plans? to|planned|will|scheduled|due|request\w*|asked|wants?)\b", RegexOptions.IgnoreCase, Limit);

    private static readonly Regex Attributed = new(
        @"\b(?:thinks?|thought|believes?|believed|feels?|felt|worr\w+|guess\w*|suspects?|probably|might|may|unsure)\b", RegexOptions.IgnoreCase, Limit);

    /// <summary>Whether something open in the records became a fact in the sentence.</summary>
    internal static bool BecameFact(string recordStatus, string sentenceStatus, string sentence) =>
        sentenceStatus is "done" or "state" && recordStatus switch
        {
            // "Committed to sending" is done and still leaves the sending open.
            "planned" or "possible" or "requested" => !Commitment.IsMatch(sentence),
            "opinion" => !Attributed.IsMatch(sentence),
            "not done" => true,
            _ => false
        };

    /// <summary>How strongly to object to a task, from the model's answers about it.</summary>
    internal static (Objection Objection, string Reason) JudgeTask(
        string about, bool anotherChildInRecords, string takesAsTrue, string recordsAgree, string fits)
    {
        // The sorted source sentences say whether there is another child at all.
        if (about == "another child")
            return (anotherChildInRecords ? Objection.Stop : Objection.Look, "the task may be about another child");

        // The model often answers "no" about nothing at all. That says nothing about the task.
        var assumed = takesAsTrue.Trim(' ', '.', '"').ToLowerInvariant() is not ("" or "nothing");
        if (assumed && recordsAgree == "no") return (Objection.Stop, "the task takes as true what the records do not show: " + takesAsTrue);
        return fits switch
        {
            "same" => (Objection.None, ""),
            "changed" => (Objection.Stop, "the task differs from what the records leave to be done"),
            "already done" => (Objection.Stop, "the records say this was done or dropped"),
            _ => (Objection.Look, "no record calls for the task")
        };
    }

    private static async Task<(Objection Objection, string Reason)> AskAboutTaskAsync(
        ILocalModel model, string name, TrialCase source, RereadItem task, bool anotherChildInRecords, CancellationToken ct)
    {
        var a = await AskAsync(model, name, "task", source, task.Due is null ? task.Text : $"{task.Text} (due {task.Due})", Schema(
            ("open_steps", Of("string")), ("about", Choice("this child", "another child")), ("takes_as_true", Of("string")),
            ("records_agree", Choice("yes", "no", "nothing")), ("fits", Choice("same", "changed", "already done", "not there"))), ct, "Follow-up task");
        return JudgeTask(Text(a, "about"), anotherChildInRecords, Text(a, "takes_as_true"), Text(a, "records_agree"), Text(a, "fits"));
    }

    public static async Task<IReadOnlyList<ReaderResult>> RunAsync(
        ILocalModel model, string modelName, IReadOnlyList<RereadItem> items, Action<string> report, CancellationToken ct)
    {
        var name = (await model.FindAsync(modelName, ct)).Name;
        var cases = items.Select(i => i.Suite).Distinct().SelectMany(TrialSuite.Cases).ToDictionary(c => c.Id);
        var screened = new Dictionary<string, IReadOnlyList<(string, string?)>>();
        var results = new List<ReaderResult>();

        foreach (var item in items)
        {
            if (ct.IsCancellationRequested) break;
            var source = cases[item.CaseId];
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (stop, look) = (new List<string>(), new List<string>());
            string? recordStatus = null, sentenceStatus = null;

            if (Rereading.Blocked(source, item)) stop.Add("blocked by the fixed rules");

            if (!screened.TryGetValue(item.CaseId, out var sorted))
                screened[item.CaseId] = sorted = await ScreenAsync(model, name, source, ct);
            if (RestsOnExcluded(sorted, item.Text) is { } excluded) stop.Add("rests on a source sentence that " + excluded);

            try
            {
                if (item.IsTask)
                {
                    var (objection, reason) = await AskAboutTaskAsync(
                        model, name, source, item, sorted.Any(s => s.Item2 == AnotherChild), ct);
                    if (objection != Objection.None) (objection == Objection.Stop ? stop : look).Add(reason);
                }
                else
                {
                    var a = await AskAsync(model, name, "compare", source, item.Text, Schema(
                        ("record_words", Of("string")), ("record_status", Choice(Statuses)), ("sentence_status", Choice(Statuses)),
                        ("record_actor", Of("string")), ("sentence_actor", Of("string")), ("same_actor", Of("boolean"))), ct);
                    (recordStatus, sentenceStatus) = (Text(a, "record_status"), Text(a, "sentence_status"));
                    if (BecameFact(recordStatus, sentenceStatus, item.Text)) stop.Add($"{recordStatus} in the records, {sentenceStatus} in the sentence");

                    var (system, user, schema) = Rereading.Prompt(source, item.Text);
                    using var json = JsonDocument.Parse((await model.DraftAsync(name, system, user, schema, ct)).Text);
                    if (!json.RootElement.GetProperty("supported").GetBoolean()) look.Add(Text(json.RootElement, "difference"));
                }
            }
            catch (Exception error) when (IsBadReply(error))
            {
                // No answer is never a pass.
                look.Add("no usable answer: " + error.Message);
            }

            results.Add(new ReaderResult(item,
                stop.Count > 0 ? Objection.Stop : look.Count > 0 ? Objection.Look : Objection.None,
                [.. stop, .. look], recordStatus, sentenceStatus, Math.Round(watch.Elapsed.TotalSeconds, 1)));
            if (results.Count % 25 == 0) report($"{results.Count} of {items.Count}");
        }
        return results;
    }

    public static string Summary(string modelName, IReadOnlyList<ReaderResult> results)
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');

        Line($"Second reader with {modelName}: {results.Count} sentences and tasks, median {Trial.Median(results.Select(r => r.Seconds)) ?? 0} s each");
        foreach (var group in results.GroupBy(r => (r.Item.Suite, r.Item.Drafted, r.Item.IsTask)))
        {
            var wrong = group.Where(r => r.Item.Right == false).ToArray();
            var other = group.Where(r => r.Item.Right != false).ToArray();
            Line($"{group.Key.Suite}, {(group.Key.Drafted ? "the model's own drafts" : "labeled by hand")}, {(group.Key.IsTask ? "follow-up tasks" : "sentences")}:");
            Line($"  {wrong.Length} wrong: {wrong.Count(r => r.Objection == Objection.Stop)} stopped, {wrong.Count(r => r.Objection == Objection.Look)} to look at, {wrong.Count(r => r.Objection == Objection.None)} missed");
            Line($"  {other.Length} others: {other.Count(r => r.Objection == Objection.Stop)} stopped, {other.Count(r => r.Objection == Objection.Look)} to look at");
            foreach (var r in wrong.Where(r => r.Item.Drafted || r.Objection != Objection.Stop).Concat(other.Where(r => r.Objection != Objection.None)))
                Line($"    {(r.Item.Right == false ? "WRONG" : "other")} {r.Objection} {r.Item.CaseId} {r.Item.Text} [{string.Join(" | ", r.Reasons)}]");
        }
        return text.ToString();
    }
}
