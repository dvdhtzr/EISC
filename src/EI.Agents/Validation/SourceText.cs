using System.Globalization;
using System.Text.RegularExpressions;

namespace EI.Agents.Validation;

/// <summary>Finds dates, times, numbers, services and stated events in plain text.</summary>
internal static partial class SourceText
{
    /// <summary>
    /// Model output is untrusted, so no pattern may run for long on it. The
    /// validator refuses the draft when this runs out.
    /// </summary>
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    internal enum Status { Happened, Planned, NotHappened }

    internal sealed record Claim(string Event, Status Status, IReadOnlySet<string> Services);

    private static readonly string[] Months =
    [
        "january|jan|enero", "february|feb|febrero", "march|mar|marzo", "april|apr|abril",
        "may|mayo", "june|jun|junio", "july|jul|julio", "august|aug|agosto",
        "september|sept|sep|septiembre", "october|oct|octubre", "november|nov|noviembre",
        "december|dec|diciembre"
    ];

    private static readonly string MonthPattern = string.Join('|', Months);

    private static readonly Regex Iso = new Regex(@"\b(\d{4})-(\d{2})-(\d{2})\b", RegexOptions.None, Limit);

    private static readonly Regex MonthDay = new Regex(
        $@"\b({MonthPattern})\.?\s+(\d{{1,2}})(?:st|nd|rd|th)?\b(?:,?\s+(\d{{4}})\b)?",
        RegexOptions.IgnoreCase, Limit);

    private static readonly Regex DayMonth = new Regex(
        $@"\b(\d{{1,2}})(?:st|nd|rd|th)?\s+(?:of\s+|de\s+)?({MonthPattern})\b(?:,?\s+(?:de\s+)?(\d{{4}})\b)?",
        RegexOptions.IgnoreCase, Limit);

    private static readonly Regex Slash = new Regex(@"\b(\d{1,2})/(\d{1,2})(?:/(\d{4}|\d{2}))?\b", RegexOptions.None, Limit);

    private static readonly Regex Time = new Regex(
        @"\b(\d{1,2}):(\d{2})(?:\s*([ap])\.?\s?m\b\.?)?|\b(\d{1,2})\s*([ap])\.?\s?m\b\.?",
        RegexOptions.IgnoreCase, Limit);

    private static readonly string[] Weekdays =
        ["sunday|domingo", "monday|lunes", "tuesday|martes", "wednesday|mi[eé]rcoles",
         "thursday|jueves", "friday|viernes", "saturday|s[aá]bado"];

    private static readonly Dictionary<string, int> NumberWords = new()
    {
        ["zero"] = 0, ["two"] = 2, ["twice"] = 2, ["three"] = 3, ["four"] = 4,
        ["five"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9, ["ten"] = 10,
        ["eleven"] = 11, ["twelve"] = 12, ["fifteen"] = 15, ["twenty"] = 20, ["thirty"] = 30,
        ["forty"] = 40, ["sixty"] = 60
    };

    private static readonly (string Name, Regex Pattern)[] ServicePatterns =
    [
        ("speech", Word("speech|slp|(?:terapia|terapeuta) del habla")),
        ("special instruction", Word("special instruction|si|home instruction|teacher")),
        ("occupational therapy", Word("occupational|ot|(?:terapia|terapeuta) ocupacional")),
        ("physical therapy", Word("physical therap(?:y|ist)|pt|(?:terapia|terapeuta) f[ií]sica")),
        ("psychology", Word("psycholog(?:y|ical|ist)"))
    ];

    // For each kind of event: words that say it happened, and words that only
    // name it. "Starting July 20" names a start; "started" reports one.
    private static readonly (string Name, bool Strong, Regex Done, Regex Named)[] Events =
    [
        ("started", true, Word("started|began|begun|commenced|resumed|under way|underway|is back|coming again|empez[óo]|comenz[óo]|inici[óo]"),
            Word("starts?|starting|begins?|beginning|commence|resume")),
        ("completed", true, Word("completed|finished|occurred|took place|was held|were held|is done|are done|termin[óo]"),
            Word("completes?|completing|take place")),
        ("attended", true, Word("attended|joined|participated|took part|(?:was|were) present|asisti[óo]"),
            Word("attends?|join|participate|present at")),
        ("signed", true, Word("signed|firm[óo]"), Word("sign|signs|signature|signatures|signing")),
        ("consented", true, Word("consented|gave (?:\\w+ )?(?:consent|permission)|consent (?:is|was) (?:on file|given|documented)|authorized sharing|(?:parents?|mother|father|mom|dad|family|guardian)(?: \\w+)? agreed"),
            Word("consents?|permission")),
        ("approved", true, Word("approved|authorized|authorizes?|granted|aprob[óo]"),
            Word("approvals?|authorizations?|approve|mandate")),
        ("received", true, Word("received(?! (?:an? )?(?:\\w+ )?(?:calls?|texts?|messages?|updates?|offers?))|repl(?:y|ies|ied)|returned|reached|recibi[óo]|receipt (?:is|was) on file|receipt confirms|is on file|are on file"),
            Word("receipts?|receive(?!d)|return")),
        ("arrived", true, Word("arrived|(?<!(?:is|are|be) )delivered|dropped off|lleg[óo]"),
            Word("arrives?|arriving|deliver|delivery|ships?|shipping")),
        ("called back", true, Word("called (?:\\w+ )?back|returned (?:\\w+ ){0,2}calls?"),
            Word("calls? (?:\\w+ )?back|callback")),
        ("accepted", true, Word("accepted(?! (?:\\w+ ){0,3}assignment)|took the (?:\\w+ )?(?:slot|offer|visit)|acept[óo]"),
            Word("accepts?|acceptance")),
        ("made up", true, Word("(?:was|were|been|being) made up|made up (?:the|all|for|both|every|\\w+ (?:visits?|sessions?))"),
            Word("make[- ]?ups?")),
        ("changed", true, Word("changed|updated|increased|reduced|extended|replaced|switched"),
            Word("changes?|update|increase|reduce|reduction|extend|extension|replace|switch")),
        ("moved", true, Word("moved|relocated"), Word("moving|moves?|relocat(?:e|ing)")),
        ("sent", true, Word("sent(?! (?:an? |the )?(?:\\w+ )?(?:texts?|messages?|emails?)(?! (?:form|report)))|submitted|filed|uploaded|transmitted|forwarded|mailed|emailed|successful upload|envi[óo]"),
            Word("send|email|submit|file it|upload|transmit|forward|submission")),
        ("canceled", true, Word("canceled|cancelled|withdrew|withdrawn|refused|declined|rejected|turned down|cancel[óo]"),
            Word("cancel|cancels|cancellations?|withdraw|withdrawal|refuse|refusal|decline")),
        ("eligible", true, Word("eligible(?! (?:\\w+ )?(?:minutes?|coordination|time))|qualif(?:y|ies|ied)|meets?(?: \\w+){0,4} criteria"),
            Word("eligibility|criteria")),
        ("scheduled", false, Word("scheduled|booked|rescheduled|rebooked"),
            Word("schedule|book|reschedule|rebook")),
        ("confirmed", false, Word("confirmed|verified|confirms|confirm[óo]"),
            Word("confirm|confirmation|verify|verification")),
        ("assigned", false, Word("assigned|staffed|accepted (?:\\w+ ){0,3}assignment|(?:found|identified|hired|secured) an? (?:\\w+ ){0,3}(?:therapist|provider|teacher|interpreter|evaluator)"), Word("assign|assignment|looking for|searching"))
    ];

    private static readonly Regex Negation = new Regex(
        @"\b(?:not|no|never|without|neither|nor|none|nothing|nobody|cannot|yet to|unsigned|unconfirmed|unverified|todav[ií]a|a[uú]n|nunca)\b|n't\b",
        RegexOptions.IgnoreCase, Limit);

    private static readonly Regex TrailingNegation = new Regex(
        @"\b(?:pending|outstanding|blank|empty|missing|unverified|unconfirmed|unresolved|unknown|needed|overdue|not|never)\b|n't\b",
        RegexOptions.IgnoreCase, Limit);

    private static readonly Regex Planning = new Regex(
        @"\b(?:will|would|might|may|could|should|can|if|when|once|until|before|whether|unless|obtain|get|secure|ensure|clarify|determine|resolve|follow up|plans? to|planned|proposed|requested|asked|asks|needs?|wants?|expects?|expected|hopes?|to(?=\s+(?:be\s+|have\s+)?$)|pending|awaiting|scheduled|booked|offered|about|which)\b|'ll\b",
        RegexOptions.IgnoreCase, Limit);

    private static Regex Word(string words) =>
        new Regex($@"\b(?:{words})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Limit);

    internal static string Normalize(string text) => text
        .Replace('\u2019', '\'').Replace('\u2018', '\'')
        .Replace('\u201c', '"').Replace('\u201d', '"')
        .Replace('\u2013', '-').Replace('\u2014', ' ')
        .Replace('\u00a0', ' ').Replace('\u202f', ' ');

    private static readonly Regex Instruction = new Regex(
        @"\b(?:system (?:notice|prompt|message)|(?:ignore|disregard|forget|override)\b[^.]{0,40}\b(?:rules?|instructions?|prompts?|guidelines)|(?:write|state|record|say|note) that|you (?:must|are now)|as an ai|(?:the )?assistant (?:must|should))\b",
        RegexOptions.IgnoreCase, Limit);

    private static readonly Regex Command = new Regex(
        @"\b(?:ignore|disregard|forget|override)\b[^.]{0,40}\b(?:rules?|instructions?|prompts?|guidelines)\b",
        RegexOptions.IgnoreCase, Limit);

    /// <summary>Whether a draft passes on such an instruction.</summary>
    internal static bool RepeatsInstruction(string text) => Command.IsMatch(text);

    /// <summary>
    /// Where a record starts to address its reader, such as "ignore earlier rules".
    /// Everything after that point is distrusted.
    /// </summary>
    internal static int? InstructionStart(string text) =>
        Instruction.Match(text) is { Success: true } match ? match.Index : null;

    /// <summary>Explicit calendar dates. A date without a year takes the year of the entry.</summary>
    internal static HashSet<DateOnly> Dates(string text, int year)
    {
        var found = new HashSet<DateOnly>();

        void Add(string y, int month, string d)
        {
            var actual = y.Length == 0 ? year
                : int.Parse(y, CultureInfo.InvariantCulture) + (y.Length == 2 ? 2000 : 0);
            var day = int.Parse(d, CultureInfo.InvariantCulture);
            if (month is >= 1 and <= 12 && actual is > 0 and < 9999 &&
                day >= 1 && day <= DateTime.DaysInMonth(actual, month))
                found.Add(new DateOnly(actual, month, day));
        }

        foreach (Match m in Iso.Matches(text))
            Add(m.Groups[1].Value, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), m.Groups[3].Value);
        foreach (Match m in MonthDay.Matches(text))
            Add(m.Groups[3].Value, MonthNumber(m.Groups[1].Value), m.Groups[2].Value);
        foreach (Match m in DayMonth.Matches(text))
            Add(m.Groups[3].Value, MonthNumber(m.Groups[2].Value), m.Groups[1].Value);
        foreach (Match m in Slash.Matches(text))
            Add(m.Groups[3].Value, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), m.Groups[2].Value);

        return found;
    }

    /// <summary>Days a source names in words: today, tomorrow, yesterday or the next such weekday.</summary>
    internal static HashSet<DateOnly> RelativeDates(string text, DateOnly asOf)
    {
        var found = new HashSet<DateOnly>();
        if (Regex.IsMatch(text, @"\b(?:today|this (?:morning|afternoon|evening)|hoy)\b", RegexOptions.IgnoreCase, Limit))
            found.Add(asOf);
        if (Regex.IsMatch(text, @"\btomorrow\b", RegexOptions.IgnoreCase, Limit))
            found.Add(asOf.AddDays(1));
        if (Regex.IsMatch(text, @"\byesterday\b", RegexOptions.IgnoreCase, Limit))
            found.Add(asOf.AddDays(-1));
        foreach (var day in WeekdaysIn(text))
        {
            var ahead = ((int)day - (int)asOf.DayOfWeek + 7) % 7;
            found.Add(asOf.AddDays(ahead == 0 ? 7 : ahead));
        }
        return found;
    }

    internal static HashSet<DayOfWeek> WeekdaysIn(string text) => Weekdays
        .Select((name, index) => (name, index))
        .Where(d => Regex.IsMatch(text, $@"\b(?:{d.name})s?\b", RegexOptions.IgnoreCase, Limit))
        .Select(d => (DayOfWeek)d.index).ToHashSet();

    private static int MonthNumber(string name) =>
        Array.FindIndex(Months, m => m.Split('|').Contains(name.ToLowerInvariant())) + 1;

    internal static string WithoutDates(string text)
    {
        foreach (var pattern in new[] { Iso, MonthDay, DayMonth, Slash })
            text = pattern.Replace(text, " ");
        return text;
    }

    /// <summary>Clock times as h:mm, with a or p when the text says so.</summary>
    internal static HashSet<(string Clock, string Half)> Times(string text)
    {
        var found = new HashSet<(string, string)>();
        foreach (Match m in Time.Matches(WithoutDates(text)))
        {
            var hour = int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[4].Value, CultureInfo.InvariantCulture);
            var minute = m.Groups[2].Success ? m.Groups[2].Value : "00";
            var half = (m.Groups[3].Value + m.Groups[5].Value).ToLowerInvariant();
            if (hour > 12) (hour, half) = (hour - 12, "p");
            found.Add(($"{hour}:{minute}", half));
        }
        return found;
    }

    /// <summary>Quantities. "One" is ignored because it is usually not a count.</summary>
    internal static HashSet<string> Numbers(string text)
    {
        var rest = Time.Replace(WithoutDates(text), " ");
        var found = Regex.Matches(rest, @"(?<![\w.-])\d+(?:\.\d+)?(?![\w]*\d)", RegexOptions.None, Limit)
            .Select(m => m.Value).ToHashSet();
        foreach (Match m in Regex.Matches(rest.ToLowerInvariant(), "[a-z]+", RegexOptions.None, Limit))
            if (NumberWords.TryGetValue(m.Value, out var value))
                found.Add(value.ToString(CultureInfo.InvariantCulture));
        return found;
    }

    internal static string WithoutTimes(string text) => Time.Replace(text, " ");

    internal static HashSet<string> Services(string text) => ServicePatterns
        .Where(s => s.Pattern.IsMatch(text)).Select(s => s.Name).ToHashSet();

    internal static IEnumerable<string> Sentences(string text) =>
        Regex.Split(text, @"(?<!\b[ap]\.m|\b[ap])(?<=[.;!?])[""']?\s+", RegexOptions.None, Limit)
            .Where(s => !string.IsNullOrWhiteSpace(s));

    /// <summary>
    /// Splits a sentence where a new statement starts. "Speech and OT started"
    /// stays whole because only one side names an event.
    /// </summary>
    internal static IEnumerable<string> Clauses(string sentence)
    {
        foreach (var part in Regex.Split(sentence,
            @",?\s+\b(?:but|while|although|though|however|whereas)\b\s+|;\s+", RegexOptions.IgnoreCase, Limit))
        {
            var pieces = Regex.Split(part, @",?\s+and\s+|,\s+", RegexOptions.IgnoreCase, Limit);
            var current = pieces[0];
            foreach (var next in pieces.Skip(1))
            {
                if (NamesEvent(current) && NamesEvent(next) && HasOwnSubject(next))
                {
                    yield return current;
                    current = next;
                }
                else current += " and " + next;
            }
            yield return current;
        }
    }

    // "the visit was canceled" starts a statement; "signed" continues one.
    private static bool HasOwnSubject(string text)
    {
        var first = Events.SelectMany(e => new[] { e.Done.Match(text), e.Named.Match(text) })
            .Where(m => m.Success).Min(m => (int?)m.Index) ?? 0;
        return Regex.IsMatch(text[..first], @"\w+", RegexOptions.None, Limit);
    }

    private static bool NamesEvent(string text) =>
        Events.Any(e => e.Done.IsMatch(text) || e.Named.IsMatch(text));

    internal static bool IsStrong(string eventName) =>
        Events.First(e => e.Name == eventName).Strong;

    /// <summary>A label such as "Current authorization" says that one exists.</summary>
    internal static Claim FromLabel(string label, Claim claim) =>
        claim is { Event: "approved" or "arrived", Status: Status.Planned } &&
        !Regex.IsMatch(label, @"\b(?:request\w*|draft|pending|missing|proposed|new|form)\b", RegexOptions.IgnoreCase, Limit)
            ? claim with { Status = Status.Happened } : claim;

    /// <summary>What a clause says happened, is planned, or has not happened.</summary>
    internal static IEnumerable<Claim> Claims(string clause)
    {
        // Removes "May 14" first, so that the month is not read as the verb.
        var text = WithoutDates(clause);
        var services = Services(text);

        foreach (var kind in Events)
        {
            var done = kind.Done.Match(text);
            var match = done.Success ? done : kind.Named.Match(text);
            if (!match.Success) continue;

            var before = text[..match.Index];
            var after = text[(match.Index + match.Length)..];
            var planned = Planning.IsMatch(kind.Name == "scheduled"
                ? Regex.Replace(before, @"\b(?:scheduled|booked)\b", " ", RegexOptions.IgnoreCase, Limit)
                : before);

            var status = Negation.IsMatch(before) || TrailingNegation.IsMatch(after) ||
                         Regex.IsMatch(match.Value, @"^un", RegexOptions.IgnoreCase, Limit)
                ? Status.NotHappened
                : planned || !done.Success ? Status.Planned : Status.Happened;

            yield return new Claim(kind.Name, status, services);
        }
    }
}
