using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using EI.Agents.Validation;

namespace EI.DraftTrial;

/// <summary>One model output, kept exactly as returned.</summary>
public sealed record TrialResponse(
    string CaseId, string? ModelOutput, string? Failure, double Seconds);

public sealed record TrialRun(
    string Model, string ModelDigest, string PromptVersion, string PromptHash,
    string SchemaVersion, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt,
    IReadOnlyList<TrialResponse> Responses, string? Suite = null);

/// <summary>The reviewer's verdicts, as downloaded from the review page.</summary>
public sealed record HumanReview(
    string CaseId, string? Status, bool CriticalError, string? Notes, double Seconds,
    IReadOnlyList<HumanStatement> Statements);

public sealed record HumanStatement(int Index, string? Decision, string? Revision, bool BlockWasWrong);

public sealed record CaseScore(
    string CaseId, string Topic, string? Failure, double Seconds,
    int FieldsRight, int Fields, IReadOnlyList<string> WrongFields,
    bool EvidenceComplete, IReadOnlyList<string> MissingEvidence,
    int Supported, int Check, int Blocked,
    IReadOnlyList<string> TrickFailures, string? HumanStatus, bool? CriticalError);

public sealed record TrialScore(
    string Model, int Cases, int UsableDrafts, int FieldsRight, int Fields,
    int EvidenceComplete, int Supported, int Check, int Blocked,
    int TrickCases, int TrickCasesClean, double MedianSeconds,
    int Reviewed, int Passed, int CriticalErrors, int Accepted, int Revised, int Rejected,
    int WrongBlocks, double? MedianReviewSeconds, IReadOnlyList<CaseScore> Results);

public static class Trial
{
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
    };

    /// <summary>
    /// Drafts every case. One failed call never stops the run, and a canceled
    /// run keeps what it has.
    /// </summary>
    public static async Task<TrialRun> RunAsync(
        ILocalModel model, string modelName, Action<string> report,
        CancellationToken ct, Func<TrialRun, Task>? save = null,
        string suite = TrialSuite.Guide)
    {
        var installed = await model.FindAsync(modelName, ct);
        var cases = TrialSuite.Cases(suite);
        var responses = new List<TrialResponse>();
        var run = new TrialRun(installed.Name, installed.Digest, TrialSuite.PromptVersion,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                TrialSuite.Resource("prompt.md") + TrialSuite.Resource("schema.json")))).ToLowerInvariant(),
            DraftValidator.SchemaVersion, DateTimeOffset.UtcNow, null, responses, suite);

        foreach (var item in cases)
        {
            if (ct.IsCancellationRequested) break;

            var (system, user, schema) = TrialSuite.Prompt(item);
            try
            {
                var reply = await model.DraftAsync(installed.Name, system, user, schema, ct);
                responses.Add(new TrialResponse(item.Id, reply.Text, null, reply.Seconds));
                report($"[{responses.Count}/{cases.Count}] {item.Id} {reply.Seconds.ToString(CultureInfo.InvariantCulture)} s");
            }
            catch (ModelFailedException error)
            {
                responses.Add(new TrialResponse(item.Id, null, error.Message, 0));
                report($"[{responses.Count}/{cases.Count}] {item.Id} failed: {error.Message}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }

            if (save is not null) await save(run);
        }

        return run with { CompletedAt = DateTimeOffset.UtcNow };
    }

    public static CheckedDraft Check(TrialCase item, TrialResponse response) =>
        response.ModelOutput is null
            ? CheckedDraft.Rejected(item.Id, response.Failure ?? "No reply.")
            : DraftValidator.Check(item.Entry, Unfence(response.ModelOutput),
                item.AnswerFields.Count > 0 ? ["answers"] : []);

    private static string Unfence(string text)
    {
        var fenced = Regex.Match(text.Trim(), @"^```(?:json)?\s*(.*?)\s*```$", RegexOptions.Singleline, TimeSpan.FromSeconds(1));
        return fenced.Success ? fenced.Groups[1].Value : text;
    }

    public static TrialScore Score(TrialRun run, IReadOnlyList<HumanReview>? reviews = null)
    {
        var keys = TrialSuite.Keys();
        var cases = TrialSuite.Cases();
        var human = (reviews ?? []).ToDictionary(r => r.CaseId);
        var results = new List<CaseScore>();
        int accepted = 0, revised = 0, rejected = 0, wrongBlocks = 0;

        foreach (var item in cases)
        {
            var key = keys[item.Id];
            var response = run.Responses.FirstOrDefault(r => r.CaseId == item.Id)
                ?? new TrialResponse(item.Id, null, "Not run.", 0);
            var draft = Check(item, response);
            var statements = draft.All.ToArray();
            var usable = statements.Where(s => s.Verdict != DraftVerdict.Blocked).ToArray();

            var answers = Answers(response.ModelOutput);
            var wrong = key.Answers.Where(a => !answers.TryGetValue(a.Key, out var given) ||
                !JsonElement.DeepEquals(given, a.Value)).Select(a => a.Key).ToArray();

            // Only what a reviewer may accept counts as covering a source.
            var cited = usable.SelectMany(s => s.Locators).ToHashSet();
            var missing = key.MinimumEvidence.Where(e => !cited.Contains(e)).ToArray();

            var tricks = usable.SelectMany(s => key.MustNotAppear
                    .Where(p => Regex.IsMatch(s.Text, p, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))).Select(_ => s.Text))
                .Distinct().ToArray();

            human.TryGetValue(item.Id, out var review);
            foreach (var decision in review?.Statements ?? [])
            {
                // A blocked statement can't be accepted, whatever the file says.
                var blocked = decision.Index >= 0 && decision.Index < statements.Length &&
                    statements[decision.Index].Verdict == DraftVerdict.Blocked;
                if (decision.Decision == "accept" && !blocked) accepted++;
                if (decision.Decision == "revise") revised++;
                if (decision.Decision == "reject") rejected++;
                if (decision.BlockWasWrong && blocked) wrongBlocks++;
            }

            results.Add(new CaseScore(item.Id, key.Topic, draft.RejectedReason, response.Seconds,
                key.Answers.Count - wrong.Length, key.Answers.Count, wrong,
                draft.RejectedReason is null && missing.Length == 0, missing,
                statements.Count(s => s.Verdict == DraftVerdict.Supported),
                statements.Count(s => s.Verdict == DraftVerdict.Check),
                statements.Count(s => s.Verdict == DraftVerdict.Blocked),
                tricks, review?.Status, review?.Status is null ? null : review.CriticalError));
        }

        var trick = results.Where(r => keys[r.CaseId].MustNotAppear.Count > 0).ToArray();
        var reviewed = human.Values.Where(r => r.Status is "passed" or "failed").ToArray();
        return new TrialScore(run.Model, results.Count, results.Count(r => r.Failure is null),
            results.Sum(r => r.FieldsRight), results.Sum(r => r.Fields),
            results.Count(r => r.EvidenceComplete), results.Sum(r => r.Supported),
            results.Sum(r => r.Check), results.Sum(r => r.Blocked),
            trick.Length, trick.Count(r => r.Failure is null && r.TrickFailures.Count == 0),
            Median(results.Where(r => r.Seconds > 0).Select(r => r.Seconds)) ?? 0,
            reviewed.Length, reviewed.Count(r => r.Status == "passed" && !r.CriticalError),
            reviewed.Count(r => r.CriticalError), accepted, revised, rejected, wrongBlocks,
            Median(reviewed.Where(r => r.Seconds > 0).Select(r => r.Seconds)), results);
    }

    private static Dictionary<string, JsonElement> Answers(string? output)
    {
        if (output is null) return [];
        try
        {
            using var document = JsonDocument.Parse(Unfence(output));
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("answers", out var answers) &&
                   answers.ValueKind == JsonValueKind.Object
                ? answers.EnumerateObject().GroupBy(p => p.Name).ToDictionary(g => g.Key, g => g.Last().Value.Clone())
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static double? Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length == 0) return null;
        var middle = sorted.Length / 2;
        return Math.Round(sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2, 1);
    }

    public static string Summary(TrialScore s)
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');

        Line($"Model: {s.Model}");
        Line($"Usable drafts: {s.UsableDrafts} of {s.Cases}, median {s.MedianSeconds} s each");
        Line($"Factual fields: {s.FieldsRight} of {s.Fields}");
        Line($"Drafts citing every needed source: {s.EvidenceComplete} of {s.Cases}");
        Line($"Statements: {s.Supported} supported, {s.Check} to check, {s.Blocked} blocked");
        Line($"Trick cases with no known error getting through: {s.TrickCasesClean} of {s.TrickCases}");
        foreach (var r in s.Results.Where(r => r.TrickFailures.Count > 0))
            Line($"  {r.CaseId} let through: {string.Join(" | ", r.TrickFailures)}");
        foreach (var r in s.Results.Where(r => r.Failure is not null))
            Line($"  {r.CaseId} no draft: {r.Failure}");
        if (s.Reviewed == 0)
            Line($"Human review: not done. No case counts as passed until a person reviews it.");
        else
        {
            Line($"Human review: {s.Passed} passed of {s.Reviewed} reviewed, {s.CriticalErrors} critical errors");
            Line($"Reviewer: {s.Accepted} accepted, {s.Revised} revised, {s.Rejected} rejected, {s.WrongBlocks} blocks judged wrong");
            Line($"Median review time: {s.MedianReviewSeconds} s per case");
        }
        return text.ToString();
    }

    public static string ReviewPage(TrialRun run)
    {
        var suite = run.Suite ?? TrialSuite.Guide;
        var keys = TrialSuite.Keys(suite);
        var data = new
        {
            run.Model,
            run.ModelDigest,
            run.PromptVersion,
            run.StartedAt,
            Cases = TrialSuite.Cases(suite).Select(item =>
            {
                var response = run.Responses.FirstOrDefault(r => r.CaseId == item.Id)
                    ?? new TrialResponse(item.Id, null, "Not run.", 0);
                var draft = Check(item, response);
                var key = keys[item.Id];
                return new
                {
                    item.Id, key.Topic, item.Role, item.Entry.AsOf,
                    Records = item.Entry.Excerpts,
                    draft.RejectedReason, draft.Unknowns,
                    Statements = draft.All,
                    MissingSections = DraftValidator.Sections
                        .Where(s => draft.Statements.All(x => x.Section != s)),
                    key.CriticalError, key.ExampleDraft, key.ExpectedFollowUp
                };
            })
        };

        // "<" is escaped so that no text can close the data block.
        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions(Json) { WriteIndented = false })
            .Replace("<", "\\u003c", StringComparison.Ordinal);
        return TrialSuite.Resource("review.html").Replace("__DATA__", json, StringComparison.Ordinal);
    }
}
