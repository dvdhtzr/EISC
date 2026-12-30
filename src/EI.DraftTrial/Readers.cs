using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using EI.Agents.Validation;

namespace EI.DraftTrial;

/// <summary>What each reader objected to in one sentence. Null means no objection.</summary>
public sealed record ReaderResult(RereadItem Item, IReadOnlyDictionary<string, string?> Objections, double Seconds);

/// <summary>
/// Several ways to have the local model reread a sentence, compared side by side.
/// The model answers narrow questions. Code decides what counts as an objection.
/// </summary>
public static class Readers
{
    public const string Rules = "R", Whole = "A", Compare = "C", CompareLoosely = "L",
        Suspect = "D", Screen = "S", Details = "E", DetailsStrict = "F";

    public static IReadOnlyList<(string Code, string Name)> All { get; } =
    [
        (Rules, "fixed rules"), (Whole, "whole sentence, yes or no (last night's)"),
        (Compare, "status and person compared"), (CompareLoosely, "the same, status in broad groups"),
        (Suspect, "looks for a small change"), (Screen, "source sentences sorted first"),
        (Details, "claim by claim, only contradictions"), (DetailsStrict, "claim by claim, also what is not there")
    ];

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
        ILocalModel model, string name, string prompt, TrialCase item, string sentence, JsonObject schema, CancellationToken ct)
    {
        var user = new StringBuilder();
        user.Append(CultureInfo.InvariantCulture, $"Date of the note: {item.Entry.AsOf:yyyy-MM-dd} (New York)\n\nSource records:\n");
        foreach (var record in item.Entry.Excerpts)
            user.Append(CultureInfo.InvariantCulture, $"[{record.Locator}] {record.Source}: {record.Text}\n");
        user.Append(CultureInfo.InvariantCulture, $"\nSentence:\n{sentence}\n\nJSON schema of your reply:\n{schema.ToJsonString()}");
        var reply = await model.DraftAsync(name, TrialSuite.Resource(prompt + ".md").Trim(), user.ToString(), schema, ct);
        using var json = JsonDocument.Parse(reply.Text);
        return json.RootElement.Clone();
    }

    private static string Text(JsonElement value, string name) => value.GetProperty(name).GetString() ?? "";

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
                reason = Text(answer, "about") == "another child" ? "about another child"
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

            var words = Stems(sentence);
            var shared = words.Intersect(Stems(text)).Count();
            if (shared >= 2 && shared > allowed.Select(a => words.Intersect(Stems(a.Sentence)).Count()).DefaultIfEmpty(0).Max())
                return reason;
        }
        return null;
    }

    // "Offered" and "possible" are close, and so are a fact and a finished action.
    private static string Broad(string status) => status switch
    {
        "done" or "state" => "true now",
        "planned" or "possible" or "requested" => "open",
        _ => status
    };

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
            var found = new Dictionary<string, string?>();

            async Task Ask(string[] codes, Func<Task> question)
            {
                try { await question(); }
                catch (Exception error) when (IsBadReply(error))
                {
                    foreach (var code in codes) found[code] = "no usable answer: " + error.Message;
                }
            }

            found[Rules] = Rereading.Blocked(source, item) ? "blocked" : null;

            if (!screened.TryGetValue(item.CaseId, out var sorted))
                screened[item.CaseId] = sorted = await ScreenAsync(model, name, source, ct);
            found[Screen] = RestsOnExcluded(sorted, item.Text);

            await Ask([Whole], async () =>
            {
                var (system, user, schema) = Rereading.Prompt(source, item.Text);
                using var json = JsonDocument.Parse((await model.DraftAsync(name, system, user, schema, ct)).Text);
                found[Whole] = json.RootElement.GetProperty("supported").GetBoolean() ? null : Text(json.RootElement, "difference");
            });

            await Ask([Compare, CompareLoosely], async () =>
            {
                var a = await AskAsync(model, name, "compare", source, item.Text, Schema(
                    ("record_words", Of("string")), ("record_status", Choice(Statuses)), ("sentence_status", Choice(Statuses)),
                    ("record_actor", Of("string")), ("sentence_actor", Of("string")), ("same_actor", Of("boolean"))), ct);
                var (was, now) = (Text(a, "record_status"), Text(a, "sentence_status"));
                var person = a.GetProperty("same_actor").GetBoolean() ? null
                    : $"{Text(a, "record_actor")} became {Text(a, "sentence_actor")}";
                found[Compare] = person ?? (was == now ? null : $"{was} became {now}");
                found[CompareLoosely] = person ?? (Broad(was) == Broad(now) ? null : $"{was} became {now}");
            });

            await Ask([Suspect], async () =>
            {
                var a = await AskAsync(model, name, "suspect", source, item.Text, Schema(
                    ("record_words", Of("string")), ("difference", Of("string")), ("changes_meaning", Of("boolean"))), ct);
                found[Suspect] = a.GetProperty("changes_meaning").GetBoolean() ? Text(a, "difference") : null;
            });

            await Ask([Details, DetailsStrict], async () =>
            {
                var a = await AskAsync(model, name, "details", source, item.Text, Schema(("claims", new JsonObject
                {
                    ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 6,
                    ["items"] = Schema(("claim", Of("string")), ("record_words", Of("string")),
                        ("result", Choice("same", "different", "not there")))
                })), ct);
                var claims = a.GetProperty("claims").EnumerateArray().Select(c => (Claim: Text(c, "claim"), Result: Text(c, "result"))).ToArray();
                found[Details] = claims.Where(c => c.Result == "different").Select(c => c.Claim).FirstOrDefault();
                found[DetailsStrict] = claims.Where(c => c.Result != "same").Select(c => $"{c.Claim} ({c.Result})").FirstOrDefault();
            });

            results.Add(new ReaderResult(item, found, Math.Round(watch.Elapsed.TotalSeconds, 1)));
            if (results.Count % 25 == 0) report($"{results.Count} of {items.Count}");
        }
        return results;
    }

    public static string Summary(string modelName, IReadOnlyList<ReaderResult> results)
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');
        string Marks(ReaderResult r) => string.Concat(All.Select(a => r.Objections[a.Code] is null ? "-" : a.Code));

        Line($"Readers compared with {modelName}: {results.Count} sentences, median {Trial.Median(results.Select(r => r.Seconds)) ?? 0} s for all readers together");
        foreach (var group in results.GroupBy(r => (r.Item.Suite, r.Item.Drafted)))
        {
            var wrong = group.Where(r => r.Item.Right == false).ToArray();
            var other = group.Where(r => r.Item.Right != false).ToArray();
            Line($"{group.Key.Suite}, {(group.Key.Drafted ? "Gemma's own drafts" : "labeled sentences")}: {wrong.Length} wrong, {other.Length} other");
            foreach (var (code, name) in All)
                Line($"  {code} {name}: caught {wrong.Count(r => r.Objections[code] is not null)} of {wrong.Length}, objected to {other.Count(r => r.Objections[code] is not null)} of {other.Length} others");
            foreach (var r in wrong) Line($"    WRONG {Marks(r)} {r.Item.CaseId} {r.Item.Text}");
            // Every objection to a sentence that is not known to be wrong, with its reasons.
            foreach (var r in other.Where(r => r.Objections.Any(o => o.Value is not null)))
                Line($"    other {Marks(r)} {r.Item.CaseId} {r.Item.Text}");
        }
        return text.ToString();
    }
}
