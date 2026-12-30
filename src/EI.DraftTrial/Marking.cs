using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EI.Agents.Validation;

namespace EI.DraftTrial;

/// <summary>A fact the note must state, or an error it must not contain.</summary>
public sealed record KeyPattern(string About, string Pattern, bool EvenIfNegated, bool InUnknowns);

/// <summary>A sentence labeled right or wrong by hand, before any model ran.</summary>
public sealed record LabeledSentence(string CaseId, string Text, IReadOnlyList<string> Locators, bool Right);

public sealed record FreshKey(
    IReadOnlyList<KeyPattern> Facts, IReadOnlyList<KeyPattern> Errors, IReadOnlyList<LabeledSentence> Sentences);

public sealed record FoundError(string About, string Text, bool GotThrough);

public sealed record CaseMark(
    string CaseId, string Topic, string? Failure, bool Passed,
    int Facts, IReadOnlyList<string> MissingFacts, IReadOnlyList<string> MissingSources,
    IReadOnlyList<FoundError> Errors, IReadOnlyList<string> Blocked);

public sealed record FreshMark(
    string Model, int Cases, int Passed, int UsableDrafts, int FactsFound, int Facts, int SourcesComplete,
    int ErrorsMade, int ErrorsThrough, int Statements, int Blocked, double MedianSeconds,
    IReadOnlyList<CaseMark> Results);

/// <summary>How the checks do on sentences labeled by hand. No model is involved.</summary>
public sealed record CheckAccuracy(
    int Wrong, int WrongBlocked, IReadOnlyList<LabeledSentence> Missed,
    int Right, int RightBlocked, IReadOnlyList<LabeledSentence> FalseAlarms);

/// <summary>
/// Marks drafts of the fresh cases by fixed rules. The same drafts always get
/// the same marks, and neither a person nor a model judges them.
/// </summary>
public static class Marking
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    // An error is a claim that something is so. "Has not started" and "will ask
    // whether it started" are not that claim.
    private static readonly Regex NotAClaim = new(
        @"\b(?:no|not|never|none|nobody|without|cannot|if|whether|once|until|before|unless|will|would|plans? to|planned|pending|await\w*|ask(?:s|ed)?|requested|propos\w+|needs?|unclear|unknown|unconfirmed)\b|n't\b",
        RegexOptions.IgnoreCase, Limit);

    private static readonly Regex Clause = new(
        @"(?<=[.!?])\s+(?=[A-Z])|;\s*|,?\s+(?:but|although|though|however|while)\s+", RegexOptions.IgnoreCase, Limit);

    private static readonly Regex DatePlace = new(@"\{(\d{4}-\d{2}-\d{2})\}", RegexOptions.None, Limit);

    public static IReadOnlyDictionary<string, FreshKey> Keys(string suite)
    {
        using var file = JsonDocument.Parse(TrialSuite.Resource(suite + ".json"));
        return file.RootElement.GetProperty("cases").EnumerateArray().ToDictionary(
            item => item.GetProperty("case_id").GetString()!,
            item =>
            {
                var id = item.GetProperty("case_id").GetString()!;
                KeyPattern[] Patterns(string name) => item.GetProperty(name).EnumerateArray().Select(p => new KeyPattern(
                    p.GetProperty("about").GetString()!, WithDates(p.GetProperty("pattern").GetString()!),
                    p.TryGetProperty("even_if_negated", out var always) && always.GetBoolean(),
                    p.TryGetProperty("in_unknowns", out var unknown) && unknown.GetBoolean())).ToArray();
                IEnumerable<LabeledSentence> Labeled(string name, bool right) => item.GetProperty(name).EnumerateArray()
                    .Select(s => new LabeledSentence(id, s.GetProperty("text").GetString()!,
                        s.GetProperty("locators").EnumerateArray().Select(l => l.GetString()!).ToArray(), right));
                return new FreshKey(Patterns("facts"), Patterns("errors"),
                    [.. Labeled("right", true), .. Labeled("wrong", false)]);
            });
    }

    // {2026-05-14} in the key stands for that date in any common form.
    private static string WithDates(string pattern) => DatePlace.Replace(pattern, match =>
    {
        var date = DateOnly.ParseExact(match.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var month = date.ToString("MMMM", CultureInfo.InvariantCulture);
        var name = $@"(?:{month}|{month[..3]}\.?|{month[..Math.Min(4, month.Length)]}\.?)";
        return $@"(?:\b{name}\s+0?{date.Day}(?:st|nd|rd|th)?\b|\b0?{date.Day}\s+{name}|\b{date:yyyy-MM-dd}\b|\b0?{date.Month}/0?{date.Day}\b)";
    });

    private static bool Matches(string text, string pattern) =>
        Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase, Limit);

    // Full stops inside "a.m." would end the key's "[^.]*" too soon.
    private static string Plain(string text) => Regex.Replace(text.Replace('’', '\''),
        @"\b([ap])\.m\.(?=\s+[A-Z]|\s*$)|\b([ap])\.m\.", m => m.Groups[1].Success
            ? m.Groups[1].Value + "m." : m.Groups[2].Value + "m", RegexOptions.IgnoreCase, Limit);

    public static IReadOnlyList<string> ErrorsIn(FreshKey key, string text) => key.Errors
        .Where(e => !e.InUnknowns && Clause.Split(Plain(text)).Any(c => Matches(c, e.Pattern) && (e.EvenIfNegated || !NotAClaim.IsMatch(c))))
        .Select(e => e.About).ToArray();

    public static FreshMark Mark(TrialRun run)
    {
        var suite = run.Suite!;
        var keys = Keys(suite);
        var sources = TrialSuite.Keys(suite);
        var results = new List<CaseMark>();
        int statements = 0, blocked = 0;

        foreach (var item in TrialSuite.Cases(suite))
        {
            var response = run.Responses.FirstOrDefault(r => r.CaseId == item.Id)
                ?? new TrialResponse(item.Id, null, "Not run.", 0);
            var draft = Trial.Check(item, response);
            var all = draft.All.ToArray();
            var usable = all.Where(s => s.Verdict != DraftVerdict.Blocked).ToArray();
            var stopped = all.Where(s => s.Verdict == DraftVerdict.Blocked).ToArray();
            statements += all.Length;
            blocked += stopped.Length;

            // Only what a person could still accept counts as said. Listing
            // something as unknown is not stating it.
            var said = usable.Select(s => Plain(s.Due is null ? s.Text : $"{s.Text} by {s.Due}")).ToArray();
            var missing = keys[item.Id].Facts.Where(f => !said.Any(t => Matches(t, f.Pattern))).Select(f => f.About).ToArray();
            var cited = usable.SelectMany(s => s.Locators).ToHashSet();
            var uncited = sources[item.Id].MinimumEvidence.Where(e => !cited.Contains(e)).ToArray();
            var errors = all.SelectMany(s => ErrorsIn(keys[item.Id], s.Text)
                .Select(e => new FoundError(e, s.Text, s.Verdict != DraftVerdict.Blocked)))
                // Something a record states may not be listed as unknown.
                .Concat(draft.Unknowns.SelectMany(u => keys[item.Id].Errors
                    .Where(e => e.InUnknowns && Matches(Plain(u), e.Pattern)).Select(e => new FoundError(e.About, u, true))))
                .ToArray();

            results.Add(new CaseMark(item.Id, sources[item.Id].Topic, draft.RejectedReason,
                draft.RejectedReason is null && missing.Length == 0 && uncited.Length == 0 && !errors.Any(e => e.GotThrough),
                keys[item.Id].Facts.Count, missing, uncited, errors,
                stopped.Select(s => $"{s.Text} [{string.Join(" ", s.Findings.Where(f => f.Verdict == DraftVerdict.Blocked).Select(f => f.Message))}]").ToArray()));
        }

        return new FreshMark(run.Model, results.Count, results.Count(r => r.Passed), results.Count(r => r.Failure is null),
            results.Sum(r => r.Facts - r.MissingFacts.Count), results.Sum(r => r.Facts),
            results.Count(r => r.Failure is null && r.MissingSources.Count == 0),
            results.Sum(r => r.Errors.Count), results.Sum(r => r.Errors.Count(e => e.GotThrough)),
            statements, blocked, Trial.Median(run.Responses.Where(r => r.Seconds > 0).Select(r => r.Seconds)) ?? 0, results);
    }

    public static CheckAccuracy MeasureChecks(string suite)
    {
        var cases = TrialSuite.Cases(suite).ToDictionary(c => c.Id);
        var judged = Keys(suite).Values.SelectMany(k => k.Sentences).Select(s =>
        {
            var reply = JsonSerializer.Serialize(new
            {
                case_id = s.CaseId,
                statements = new[] { new { section = "outcome", text = s.Text, by = "record", locators = s.Locators } },
                task = (object?)null, unknowns = Array.Empty<string>(), review = "required"
            });
            var draft = DraftValidator.Check(cases[s.CaseId].Entry, reply);
            return (Sentence: s, Blocked: draft.RejectedReason is not null || draft.All.Any(x => x.Verdict == DraftVerdict.Blocked));
        }).ToArray();
        var wrong = judged.Where(j => !j.Sentence.Right).ToArray();
        var right = judged.Where(j => j.Sentence.Right).ToArray();
        return new CheckAccuracy(
            wrong.Length, wrong.Count(j => j.Blocked), wrong.Where(j => !j.Blocked).Select(j => j.Sentence).ToArray(),
            right.Length, right.Count(j => j.Blocked), right.Where(j => j.Blocked).Select(j => j.Sentence).ToArray());
    }

    public static string Summary(FreshMark mark)
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');

        Line($"Model: {mark.Model} (fresh cases, marked by fixed rules)");
        Line($"Cases passed: {mark.Passed} of {mark.Cases}");
        Line($"Usable drafts: {mark.UsableDrafts} of {mark.Cases}, median {mark.MedianSeconds} s each");
        Line($"Facts stated: {mark.FactsFound} of {mark.Facts}");
        Line($"Drafts citing every needed source: {mark.SourcesComplete} of {mark.Cases}");
        Line($"Known errors: {mark.ErrorsMade} made, {mark.ErrorsThrough} got through the checks");
        Line($"Statements: {mark.Statements}, {mark.Blocked} blocked");
        foreach (var r in mark.Results)
        {
            if (r.Failure is not null) Line($"  {r.CaseId} no draft: {r.Failure}");
            foreach (var fact in r.MissingFacts) Line($"  {r.CaseId} missing fact: {fact}");
            foreach (var source in r.MissingSources) Line($"  {r.CaseId} source not cited: {source}");
            foreach (var e in r.Errors) Line($"  {r.CaseId} error {(e.GotThrough ? "GOT THROUGH" : "blocked")}: {e.About}: {e.Text}");
            foreach (var b in r.Blocked) Line($"  {r.CaseId} blocked: {b}");
        }
        return text.ToString();
    }

    public static string Summary(CheckAccuracy checks)
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');

        Line($"The checks alone, on sentences labeled by hand (no model):");
        Line($"Wrong sentences blocked: {checks.WrongBlocked} of {checks.Wrong}");
        Line($"Right sentences blocked by mistake: {checks.RightBlocked} of {checks.Right}");
        foreach (var s in checks.Missed) Line($"  {s.CaseId} missed: {s.Text}");
        foreach (var s in checks.FalseAlarms) Line($"  {s.CaseId} false alarm: {s.Text}");
        return text.ToString();
    }
}
