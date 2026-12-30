using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EI.Agents.Validation;

/// <summary>
/// Deterministic checks applied to a model draft before a person sees it.
/// Calls no model and writes nothing. It works from word patterns, so it can
/// miss an error and can block a correct sentence. It supports the reviewer
/// and does not replace one.
/// </summary>
public static class DraftValidator
{
    public const string SchemaVersion = "drafting.v2";

    public static IReadOnlyList<string> Sections { get; } =
        ["purpose", "action", "participant_response", "outcome", "next_steps", "evidence"];

    private static readonly string[] Speakers = ["parent", "provider", "agency", "coordinator", "record"];
    private static readonly string[] Owners = ["coordinator", "supervisor", "evaluator", "provider", "biller"];

    private static readonly Regex Family = new Regex(
        @"\b(?:parents?|mother|father|mom|dad|family|families|caregiver|guardian|grandmother|grandfather|madre|padre|mam[aá]|familia)\b",
        RegexOptions.IgnoreCase, SourceText.Limit);

    private static readonly Regex FamilySpoke = new Regex(
        @"\b(?:parents?|mother|father|mom|dad|family|caregiver|guardian)\s+(?:\w+\s+)?(?:said|says|reported|reports|stated|states|told|agreed|confirmed|requested|asked|declined|refused|prefers|preferred|wants|wanted)\b",
        RegexOptions.IgnoreCase, SourceText.Limit);

    private static readonly Regex Clinical = new Regex(
        @"\b(?:diagnos\w+|autis\w+|apraxia|disorder\w*|regress\w+|impair\w+|medically necessary|(?:in)?eligib\w+|qualif\w+|mild|moderate|severe|significant|recommend\w*|(?:developmental|speech|language|communication|motor|cognitive) delays?)\b",
        RegexOptions.IgnoreCase, SourceText.Limit);

    private static readonly Regex Sibling = new Regex(
        @"\b(?:twin|sibling|brother|sister),?\s+(\p{Lu}\p{Ll}+)", RegexOptions.None, SourceText.Limit);

    private static readonly Regex CaseReference = new Regex(@"\b[A-Z]{2,6}-\d{2,}\b", RegexOptions.None, SourceText.Limit);

    private static readonly HashSet<string> CommonCapitals = new(StringComparer.OrdinalIgnoreCase)
    {
        "I", "OSC", "ISC", "EI", "EIOD", "IFSP", "PAPONE", "New", "York", "NYC", "NYS", "EDT", "EST",
        "English", "Spanish", "Early", "Intervention", "Service", "Coordinator", "Provider", "Agency",
        "January", "February", "March", "April", "May", "June", "July", "August", "September",
        "October", "November", "December", "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday",
        "Friday", "Saturday"
    };

    /// <param name="ignoredProperties">
    /// Extra top-level properties the caller asked the model for and reads itself.
    /// </param>
    public static CheckedDraft Check(
        DraftEntry entry, string modelOutput, params string[] ignoredProperties)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(modelOutput);

        CheckedDraft Reject(string reason) => CheckedDraft.Rejected(entry.CaseId, reason);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(modelOutput);
        }
        catch (JsonException)
        {
            return Reject("The model did not return valid JSON.");
        }

        using (document)
        {
            Parsed parsed;
            try
            {
                parsed = Read(document.RootElement, ignoredProperties);
            }
            catch (FormatException error)
            {
                return Reject("The model output does not match the schema: " + error.Message);
            }

            if (parsed.CaseId != entry.CaseId)
                return Reject("The draft names a different case.");

            try
            {
                var known = entry.Excerpts.Select(e => e.Source + " " + e.Text)
                    .SelectMany(t => CaseReference.Matches(t)).Select(m => m.Value)
                    .Append(entry.CaseId).ToHashSet();
                var foreign = parsed.Statements.Select(s => s.Text)
                    .Append(parsed.Task?.Text ?? "").Concat(parsed.Unknowns)
                    .SelectMany(t => CaseReference.Matches(t)).Select(m => m.Value)
                    .FirstOrDefault(r => !known.Contains(r));
                if (foreign is not null)
                    return Reject($"The draft refers to another record, {foreign}.");

                return new CheckedDraft(
                    entry.CaseId, null,
                    parsed.Statements.Select(s => CheckStatement(entry, s)).ToArray(),
                    parsed.Task is null ? null : CheckStatement(entry, parsed.Task),
                    parsed.Unknowns);
            }
            catch (RegexMatchTimeoutException)
            {
                return Reject("The draft could not be checked in time.");
            }
        }
    }

    private sealed record Raw(string Section, string Text, string By, string[] Locators, string? Due);

    private sealed record Parsed(string CaseId, Raw[] Statements, Raw? Task, string[] Unknowns);

    private static Parsed Read(JsonElement root, string[] ignored)
    {
        var top = Object(root, "the draft", ["case_id", "statements", "task", "unknowns", "review"], ignored);

        if (Text(top["review"], "review", 20) != "required")
            throw new FormatException("review must be \"required\".");

        var statements = Items(top["statements"], "statements").Select(item =>
        {
            var s = Object(item, "a statement", ["section", "text", "by", "locators"], []);
            return new Raw(
                OneOf(s["section"], "section", Sections), Text(s["text"], "text"),
                OneOf(s["by"], "by", Speakers), Strings(s["locators"], "locators"), null);
        }).ToArray();

        if (statements.Length == 0)
            throw new FormatException("statements is empty.");

        Raw? task = null;
        if (top["task"].ValueKind != JsonValueKind.Null)
        {
            var t = Object(top["task"], "task", ["text", "owner", "due", "locators"], []);
            var due = t["due"].ValueKind == JsonValueKind.Null ? null : Text(t["due"], "due", 40);
            task = new Raw("task", Text(t["text"], "task text"), OneOf(t["owner"], "owner", Owners),
                Strings(t["locators"], "locators"),
                IsNothing(due) ? null : due);
            // Some models write the word "None" where the schema asks for null.
            if (IsNothing(task.Text)) task = null;
        }

        return new Parsed(Text(top["case_id"], "case_id", 100), statements, task,
            Strings(top["unknowns"], "unknowns"));
    }

    private static bool IsNothing(string? text) =>
        text?.Trim('.', ' ').ToLowerInvariant() is null or "null" or "none" or "n/a";

    private static Dictionary<string, JsonElement> Object(
        JsonElement value, string name, string[] required, string[] optional)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new FormatException($"{name} is not an object.");

        var found = new Dictionary<string, JsonElement>();
        foreach (var property in value.EnumerateObject())
        {
            if (!required.Contains(property.Name) && !optional.Contains(property.Name))
                throw new FormatException($"{name} has an unexpected property.");
            if (!found.TryAdd(property.Name, property.Value))
                throw new FormatException($"{name} repeats a property.");
        }

        return required.FirstOrDefault(r => !found.ContainsKey(r)) is { } missing
            ? throw new FormatException($"{name} has no {missing}.")
            : found;
    }

    private static IEnumerable<JsonElement> Items(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= 24
            ? value.EnumerateArray()
            : throw new FormatException($"{name} is not a list of at most 24 items.");

    private static string Text(JsonElement value, string name, int limit = 600) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is { } text &&
        !string.IsNullOrWhiteSpace(text) && text.Length <= limit
            ? text.Trim()
            : throw new FormatException($"{name} is not text of at most {limit} characters.");

    private static string[] Strings(JsonElement value, string name) =>
        Items(value, name).Select(item => Text(item, name)).ToArray();

    private static string OneOf(JsonElement value, string name, IReadOnlyList<string> allowed)
    {
        var text = Text(value, name, 40);
        return allowed.Contains(text) ? text : throw new FormatException($"{name} has an unknown value.");
    }

    private static CheckedStatement CheckStatement(DraftEntry entry, Raw raw)
    {
        var findings = new List<DraftFinding>();
        void Block(string code, string message) => findings.Add(new(DraftVerdict.Blocked, code, message));
        void Look(string code, string message) => findings.Add(new(DraftVerdict.Check, code, message));

        var cited = entry.Excerpts.Where(e => raw.Locators.Contains(e.Locator)).ToArray();
        var missing = raw.Locators.Where(l => entry.Excerpts.All(e => e.Locator != l)).ToArray();

        if (missing.Length > 0)
            Block("unknown_source", $"Cites {string.Join(", ", missing)}, which is not in this entry.");
        else if (cited.Length == 0)
            Block("no_source", "Cites no source.");

        if (cited.Length > 0)
        {
            var text = SourceText.Normalize(raw.Text);
            var source = SourceText.Normalize(string.Join(" ", cited.Select(e => $"{e.Source}. {e.Text}")));
            var where = string.Join(", ", cited.Select(e => e.Locator));

            CheckValues(entry, raw, text, source, where, Block);
            CheckNames(entry, text, source, where, Block, Look);
            CheckSpeaker(raw, text, source, where, Block);
            CheckOtherChild(entry, text, Block);
            // A next step names things that have yet to happen, such as "collect
            // the signed form", so a mismatch there is a question and not an error.
            CheckEvents(entry, cited, text,
                raw.Section is "task" or "next_steps" or "purpose" ? Look : Block, Look);

            // Whether eligibility is established is checked with the other events.
            var eligibility = Regex.IsMatch(source, "eligib|qualif", RegexOptions.IgnoreCase, SourceText.Limit);
            foreach (var term in Clinical.Matches(text).Select(m => m.Value.ToLowerInvariant()).Distinct())
                if (!(eligibility && Regex.IsMatch(term, "eligib|qualif", RegexOptions.None, SourceText.Limit)) &&
                    !source.Contains(term[..Math.Min(term.Length, 6)], StringComparison.OrdinalIgnoreCase))
                    Block("clinical_conclusion", $"Adds \"{term}\", which {where} does not say.");
        }

        return new CheckedStatement(raw.Section, raw.Text, raw.By, raw.Locators, raw.Due,
            findings.DistinctBy(f => f.Message).ToArray());
    }

    private static string Show(DateOnly day) => day.ToString("MMMM d", CultureInfo.InvariantCulture);

    private static void CheckValues(
        DraftEntry entry, Raw raw, string text, string source, string where, Action<string, string> block)
    {
        var dates = SourceText.Dates(source, entry.AsOf.Year);
        dates.UnionWith(SourceText.RelativeDates(source, entry.AsOf));

        foreach (var day in SourceText.Dates(text, entry.AsOf.Year).Where(d => !dates.Contains(d)))
            block("date_not_in_source", $"{Show(day)} is not in {where}.");

        var weekdays = SourceText.WeekdaysIn(source);
        weekdays.UnionWith(dates.Select(d => d.DayOfWeek));
        foreach (var day in SourceText.WeekdaysIn(text).Where(d => !weekdays.Contains(d)))
            block("date_not_in_source", $"{day} is not in {where}.");

        if (raw.Due is not null)
        {
            if (!DateOnly.TryParseExact(raw.Due, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var due))
                block("due_not_a_date", "The due date is not a calendar date.");
            else if (!dates.Contains(due))
                block("due_not_in_source", $"The due date, {Show(due)}, is not in {where}.");
            else if (due < entry.AsOf)
                block("due_in_past", $"The due date, {Show(due)}, is before this entry.");
        }

        var times = SourceText.Times(source);
        foreach (var (clock, half) in SourceText.Times(text).Where(t => !times.Any(s =>
                     s.Clock == t.Clock && (s.Half == t.Half || s.Half == "" || t.Half == ""))))
            block("time_not_in_source", $"The time {clock}{(half == "" ? "" : half + "m")} is not in {where}.");

        var numbers = SourceText.Numbers(source);
        foreach (var number in SourceText.Numbers(text).Where(n => !numbers.Contains(n)))
            block("number_not_in_source", $"The number {number} is not in {where}.");
    }

    private static void CheckNames(
        DraftEntry entry, string text, string source, string where,
        Action<string, string> block, Action<string, string> look)
    {
        var everything = SourceText.Normalize(string.Join(". ",
            entry.Excerpts.Select(e => e.Source + ". " + e.Text)));

        bool In(string haystack, string word) =>
            Regex.IsMatch(haystack, $@"\b{Regex.Escape(word)}\b", RegexOptions.IgnoreCase, SourceText.Limit);

        foreach (var sentence in SourceText.Sentences(text).Select(SourceText.WithoutTimes))
            foreach (Match match in Regex.Matches(sentence, @"\b\p{Lu}[\p{L}]*(?:'(?!s\b)\p{L}+)?", RegexOptions.None, SourceText.Limit))
            {
                var word = match.Value;
                var first = !Regex.IsMatch(sentence[..match.Index], @"[\p{L}\d]", RegexOptions.None, SourceText.Limit) ||
                    Regex.IsMatch(sentence[..match.Index], @"[:-]\s+$", RegexOptions.None, SourceText.Limit);

                if (CommonCapitals.Contains(word) || SourceText.WeekdaysIn(word).Count > 0 || In(source, word) ||
                    entry.AllowedTerms.Any(t => In(t, word)) ||
                    entry.Excerpts.Any(e => e.Locator.StartsWith(word, StringComparison.Ordinal) && word.Length <= 2))
                    continue;

                // An ordinary word starts a sentence with a capital. It is only a
                // name here if the entry uses it as one, away from a sentence start.
                if (first && !Regex.IsMatch(everything, $@"(?<=[\p{{L}},]\s){Regex.Escape(word)}\b", RegexOptions.None, SourceText.Limit))
                    continue;

                if (word.Length > 1 && word.All(char.IsUpper))
                    look("abbreviation", $"{word} is not in {where}.");
                else
                    block("name_not_in_source", $"The name {word} is not in {where}.");
            }
    }

    private static void CheckSpeaker(
        Raw raw, string text, string source, string where, Action<string, string> block)
    {
        if ((raw.By == "parent" || FamilySpoke.IsMatch(text)) && !Family.IsMatch(source))
            block("wrong_speaker", $"Credits the family, but {where} does not mention them.");
    }

    // A sibling's details belong in the sibling's own record, and must not be
    // given to this child either.
    private static void CheckOtherChild(DraftEntry entry, string text, Action<string, string> block)
    {
        static bool Names(string text, string name) =>
            Regex.IsMatch(text, $@"\b{Regex.Escape(name)}\b", RegexOptions.None, SourceText.Limit);

        var year = entry.AsOf.Year;
        var source = entry.Excerpts.SelectMany(e => SourceText.Sentences(SourceText.Normalize(e.Text)))
            .SelectMany(SourceText.Clauses).ToArray();

        foreach (var name in entry.Excerpts.SelectMany(e => Sibling.Matches(e.Text)).Select(m => m.Groups[1].Value).Distinct())
        {
            if (Names(text, name))
            {
                block("other_child", $"{name} is another child, whose details do not belong in this note.");
                continue;
            }

            bool OnlyTheirs(Func<string, bool> mentions) =>
                source.Where(mentions).ToArray() is { Length: > 0 } found && found.All(c => Names(c, name));

            foreach (var day in SourceText.Dates(text, year).Where(d => OnlyTheirs(c => SourceText.Dates(c, year).Contains(d))))
                block("other_child", $"{Show(day)} belongs to {name}, who is another child.");
            foreach (var service in SourceText.Services(text).Where(s => OnlyTheirs(c => SourceText.Services(c).Contains(s))))
                block("other_child", $"The {service} belongs to {name}, who is another child.");
        }
    }

    private sealed record SourceClaim(string Locator, string Sentence, SourceText.Claim Claim);

    // Checks the service, date and status together (test T11). A date that
    // appears somewhere in the record is not enough.
    private static void CheckEvents(
        DraftEntry entry, DraftExcerpt[] cited, string text,
        Action<string, string> block, Action<string, string> look)
    {
        var year = entry.AsOf.Year;
        var claims = entry.Excerpts.SelectMany(e =>
        {
            // Text that tells the reader what to write proves nothing.
            var body = SourceText.Normalize(e.Text)[..(SourceText.InstructionStart(e.Text) ?? e.Text.Length)];
            var overall = SourceText.Services(SourceText.Normalize(e.Source) + " " + body);
            // The label counts too: "Signed summary" says that it was signed.
            return SourceText.Sentences(body).Prepend(SourceText.Normalize(e.Source)).SelectMany(sentence =>
                SourceText.Clauses(sentence).SelectMany(SourceText.Claims).Select(claim =>
                    new SourceClaim(e.Locator, sentence,
                        // A clause such as "that visit was canceled" is about the
                        // only service its record names.
                        claim.Services.Count == 0 && overall.Count == 1
                            ? claim with { Services = overall } : claim)));
        }).ToArray();
        var citedIds = cited.Select(e => e.Locator).ToHashSet();

        foreach (var record in cited.Where(e => SourceText.InstructionStart(e.Text) is not null))
            look("instruction_in_source",
                $"{record.Locator} contains text that reads like an instruction. It does not count as evidence.");

        foreach (var clause in SourceText.Sentences(text).SelectMany(SourceText.Clauses))
        {
            var dates = SourceText.Dates(clause, year);
            var services = SourceText.Services(clause);

            if (services.Count > 0)
                foreach (var day in dates)
                    CheckDateService(entry, citedIds, day, services, block);

            foreach (var claim in SourceText.Claims(clause))
            {
                // A completed session also shows that the service started.
                var same = claims.Where(c => c.Claim.Event == claim.Event ||
                    (claim.Event == "started" && c.Claim is { Event: "completed", Status: SourceText.Status.Happened }))
                    .ToArray();
                bool Explicit(SourceClaim c) => c.Claim.Services.Overlaps(claim.Services);
                bool Fits(SourceClaim c) => claim.Services.Count == 0 || c.Claim.Services.Count == 0 || Explicit(c);

                if (claim.Status == SourceText.Status.NotHappened)
                {
                    if (same.Where(Explicit).ToArray() is { Length: > 0 } stated &&
                        stated.All(c => c.Claim.Status == SourceText.Status.Happened))
                        block("contradiction",
                            $"{stated[0].Locator} says this did happen: \"{stated[0].Sentence.Trim()}\"");
                    continue;
                }

                if (claim.Status != SourceText.Status.Happened) continue;

                var support = same.Where(c => citedIds.Contains(c.Locator) && Fits(c) &&
                    c.Claim.Status == SourceText.Status.Happened).ToArray();
                var against = same.FirstOrDefault(c => Explicit(c) &&
                    c.Claim.Status == SourceText.Status.NotHappened);

                if (support.Length == 0)
                {
                    against ??= same.FirstOrDefault(c => citedIds.Contains(c.Locator) && Fits(c));
                    if (against is not null && !SourceText.IsStrong(claim.Event) && !Explicit(against))
                        look("event_not_in_source",
                            $"Check \"{claim.Event}\" against {against.Locator}: \"{against.Sentence.Trim()}\"");
                    else if (against is not null)
                        block(against.Claim.Status == SourceText.Status.Planned ? "planned_as_done" : "contradiction",
                            $"Says \"{claim.Event}\", but {against.Locator} says: \"{against.Sentence.Trim()}\"");
                    else if (SourceText.IsStrong(claim.Event))
                        block("event_not_in_source",
                            $"Says \"{claim.Event}\", but {string.Join(", ", citedIds)} does not say that.");
                    else
                        look("event_not_in_source",
                            $"Check \"{claim.Event}\" against {string.Join(", ", citedIds)}.");
                }
                else if (same.FirstOrDefault(c => !citedIds.Contains(c.Locator) && Fits(c) &&
                             c.Claim.Status == SourceText.Status.NotHappened &&
                             SameSubject(clause, c.Sentence)) is { } other &&
                         SourceText.IsStrong(claim.Event))
                    look("records_disagree", $"Compare with {other.Locator}: \"{other.Sentence.Trim()}\"");
                else if (dates.Count > 0 && SourceText.IsStrong(claim.Event) &&
                         !support.Any(c => SourceText.Dates(c.Sentence, year).Overlaps(dates)))
                    block("date_of_other_event",
                        $"The source does not give this date for \"{claim.Event}\".");
            }
        }
    }

    private static bool SameSubject(string clause, string sentence)
    {
        static HashSet<string> Words(string text) => Regex
            .Matches(text.ToLowerInvariant(), @"\p{L}{4,}", RegexOptions.None, SourceText.Limit)
            .Select(m => m.Value).Where(w => !w.EndsWith("ed", StringComparison.Ordinal) &&
                w is not ("that" or "this" or "with" or "have" or "been" or "were" or "from" or "receipt"))
            .ToHashSet();
        var own = Words(clause);
        return own.Count > 0 && own.Intersect(Words(sentence)).Count() >= Math.Min(2, own.Count);
    }

    private static void CheckDateService(
        DraftEntry entry, HashSet<string> citedIds, DateOnly day, HashSet<string> services,
        Action<string, string> block)
    {
        var owners = entry.Excerpts.Where(e => citedIds.Contains(e.Locator))
            .SelectMany(e => SourceText.Sentences(SourceText.Normalize(e.Text))
                .SelectMany(s => SourceText.Clauses(s).Select(c => (Sentence: s, Clause: c)))
                .Where(s => SourceText.Dates(s.Clause, entry.AsOf.Year).Contains(day))
                .Select(s => (e.Locator, Services: SourceText.Services(s.Clause) is { Count: > 0 } own
                    ? own : SourceText.Services(s.Sentence))))
            .ToArray();

        if (owners.Length > 0 && owners.All(o => o.Services.Count > 0 && !o.Services.Overlaps(services)))
            block("date_of_other_service",
                $"{owners[0].Locator} gives {Show(day)} for {string.Join(" and ", owners[0].Services)}, not {string.Join(" and ", services)}.");
    }
}
