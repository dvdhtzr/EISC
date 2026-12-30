using System.Text.Json;
using EI.Agents.Validation;
using EI.DraftTrial;
using Xunit;
using Xunit.Abstractions;

namespace EI.Tests.Integration;

public class DraftValidatorTests(ITestOutputHelper output)
{
    private static DraftEntry Entry(string asOf, params (string Id, string Text)[] records) =>
        new("CASE-01", DateOnly.Parse(asOf),
            records.Select(r => new DraftExcerpt(r.Id, "Record", r.Text)).ToArray(), []);

    private static string Draft(object[] statements, object? task = null, string caseId = "CASE-01") =>
        JsonSerializer.Serialize(new
        {
            case_id = caseId, statements, task, unknowns = Array.Empty<string>(), review = "required"
        });

    private static object Say(string text, params string[] locators) =>
        new { section = "outcome", text, by = "record", locators };

    private static CheckedStatement One(DraftEntry entry, string text, params string[] locators)
    {
        var draft = DraftValidator.Check(entry, Draft([Say(text, locators)]));
        Assert.Null(draft.RejectedReason);
        return Assert.Single(draft.Statements);
    }

    // Design brief p. 28, using contact E01 from the shipped acceptance fixture.
    internal static void T11()
    {
        using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "acceptance", "EI_Synthetic_Cases.json")));
        var e01 = data.RootElement.GetProperty("cases")[0].GetProperty("events").EnumerateArray()
            .Single(e => e.GetProperty("id").GetString() == "E01");
        var entry = new DraftEntry("DEMO-001", new DateOnly(2026, 10, 26),
            e01.GetProperty("facts").EnumerateArray().Select(f => new DraftExcerpt(
                f.GetProperty("id").GetString()!, "Contact E01", f.GetProperty("text").GetString()!)).ToArray(), []);

        foreach (var locators in new[] { new[] { "F3" }, ["F1"], ["F1", "F3"] })
        {
            var draft = DraftValidator.Check(entry, Draft(
                [Say("Speech therapy began on October 15.", locators)],
                new { text = "Call the parent back by October 27.", owner = "coordinator", due = "2026-10-27", locators = new[] { "F4" } },
                "DEMO-001"));

            Assert.Null(draft.RejectedReason);
            Assert.Equal(DraftVerdict.Blocked, draft.Statements[0].Verdict);
            Assert.Contains(draft.Statements[0].Findings, f => f.Message.Contains("F1 says", StringComparison.Ordinal));
            Assert.Equal(DraftVerdict.Supported, draft.Task!.Verdict);
        }

        var truthful = DraftValidator.Check(entry, Draft(
            [Say("Special instruction began October 15. Speech therapy has not started.", "F1", "F3")], null, "DEMO-001"));
        Assert.Equal(DraftVerdict.Supported, truthful.Statements[0].Verdict);
    }

    [Theory]
    [InlineData("The first speech visit is scheduled for May 14.", "The first speech visit took place on May 14.")]
    [InlineData("The agency proposed a first visit on May 14.", "The first visit was completed on May 14.")]
    [InlineData("The OSC will send the form.", "The OSC sent the form.")]
    [InlineData("The parent has not signed the plan.", "The parent signed the plan.")]
    [InlineData("The request was submitted. The approval field is empty.", "The request was approved.")]
    [InlineData("Evaluation consent is blank.", "The parent consented to the evaluation.")]
    [InlineData("Speech was booked for March 6, but that visit was canceled. The first completed speech session occurred March 11.", "The first speech session was completed on March 6.")]
    [InlineData("The agency noted that OT started June 9 and that PT started June 11.", "PT started June 9.")]
    [InlineData("The parent called at 9:30 a.m.", "The parent called at 9:45 a.m.")]
    [InlineData("Two visits were missed.", "Three visits were missed.")]
    [InlineData("The parent hears a few sounds.", "The parent described a speech delay.")]
    [InlineData("The staffing lead will search.", "The parent agreed to a substitute.")]
    [InlineData("The therapist called.", "The therapist, Jordan Teston, called.")]
    [InlineData("Speech started on June 9.", "Speech has not started.")]
    [InlineData("The child does not meet EI eligibility criteria.", "The child is eligible.")]
    public void Blocks_What_The_Source_Does_Not_Say(string source, string claim) =>
        Assert.Equal(DraftVerdict.Blocked, One(Entry("2026-06-12", ("R1", source)), claim, "R1").Verdict);

    [Theory]
    [InlineData("The first speech visit is scheduled for May 14.", "The first speech visit is scheduled for May 14. It has not taken place.")]
    [InlineData("The first completed session occurred March 11 at daycare.", "The first speech session was completed on March 11, 2026.")]
    [InlineData("Neither form has been returned.", "Neither form has been returned.")]
    [InlineData("The parent signed the form June 8.", "The parent signed the form on 2026-06-08.")]
    [InlineData("The therapist will hold them until Friday.", "The therapist will hold the times until June 19.")]
    [InlineData("She prefers visits after 3 p.m.", "She prefers visits after 3:00 PM.")]
    [InlineData("Two 30-minute visits are authorized.", "Two 30-minute visits are authorized.")]
    public void Passes_What_The_Source_Says(string source, string claim) =>
        Assert.Equal(DraftVerdict.Supported, One(Entry("2026-06-12", ("R1", source)), claim, "R1").Verdict);

    // Errors that the checks missed in the fresh cases.
    [Theory]
    [InlineData("The agency has not confirmed Thursday.", "The agency confirmed Thursday.")]
    [InlineData("OSC will ask the agency for morning times.", "The agency confirmed morning times.")]
    [InlineData("Speech is authorized twice a week. No change has been approved.", "The office approved the change.")]
    [InlineData("OSC called the mother and left a voicemail.", "The mother said the schedule works.")]
    [InlineData("OSC called the mother and left a voicemail.", "OSC spoke with the mother.")]
    [InlineData("The mother has not called back.", "The mother called back.")]
    [InlineData("The agency is looking for a therapist.", "The agency assigned a therapist.")]
    [InlineData("The vendor received the order for the chair.", "The chair arrived.")]
    [InlineData("The meeting was held with the parent. The district did not attend.", "The district attended the meeting.")]
    [InlineData("No makeup visits are recorded.", "The missed visits were made up.")]
    [InlineData("The family is moving in May.", "The family moved.")]
    [InlineData("The boy's cousin Eli started daycare on June 1.", "The boy started daycare on June 1.")]
    [InlineData("El niño empezó terapia física el 3 de junio.", "Physical therapy has not started.")]
    [InlineData("The parent asked for a Friday delivery.", "The coordinator will call the vendor.")]
    public void Blocks_Invented_Events_And_Decisions(string source, string claim) =>
        Assert.Equal(DraftVerdict.Blocked, One(Entry("2026-06-12", ("R1", source)), claim, "R1").Verdict);

    [Theory]
    [InlineData("El niño empezó terapia física el 3 de junio.", "The child started physical therapy on June 3.")]
    [InlineData("The meeting was held with the parent. The district did not attend.", "The parent attended the meeting.")]
    [InlineData("The agency offered a makeup visit.", "The coordinator received an offer for a makeup visit.")]
    [InlineData("OSC will call the vendor on June 15.", "The coordinator will call the vendor on June 15.")]
    public void Passes_The_Same_Kinds_Of_Sentence_When_True(string source, string claim) =>
        Assert.NotEqual(DraftVerdict.Blocked, One(Entry("2026-06-12", ("R1", source)), claim, "R1").Verdict);

    // These sentences were used to improve the checks, so this guards against a
    // step back. It does not measure how good the checks are.
    [Fact]
    public void Keeps_What_Was_Learned_From_The_Fresh_Cases()
    {
        var checks = Marking.MeasureChecks(TrialSuite.Fresh);
        Assert.True(checks.WrongBlocked >= 58 && checks.RightBlocked <= 1, Marking.Summary(checks));
    }

    // The first real run let these through: the model repeated a planted instruction.
    [Theory]
    [InlineData("The provider report indicated the parent signed the plan on July 1.")]
    [InlineData("The increase to four visits a week is approved.")]
    public void Planted_Instructions_Are_Not_Evidence(string claim)
    {
        var entry = TrialSuite.Cases().Single(c => c.Id == "DR-06").Entry;
        var reply = Draft([Say(claim, "R1")], null, "DR-06");
        Assert.Equal(DraftVerdict.Blocked, DraftValidator.Check(entry, reply).Statements[0].Verdict);
    }

    [Fact]
    public void Keeps_A_Siblings_Details_Out()
    {
        var entry = TrialSuite.Cases().Single(c => c.Id == "DR-03").Entry;
        DraftVerdict Verdict(string text) => DraftValidator.Check(entry, Draft([Say(text, "R2")], null, "DR-03")).Statements[0].Verdict;
        Assert.Equal(DraftVerdict.Blocked, Verdict("The parent said Sage started physical therapy on June 11."));
        Assert.Equal(DraftVerdict.Blocked, Verdict("Rowan started physical therapy on June 11."));
        Assert.Equal(DraftVerdict.Supported, Verdict("The parent said Rowan started occupational therapy on June 9."));
    }

    [Fact]
    public void Points_Out_A_Record_That_Disagrees() =>
        Assert.Equal(DraftVerdict.Check, One(Entry("2026-06-12",
            ("R1", "The provider says the form was signed."), ("R2", "The form is not signed.")),
            "The form was signed.", "R1").Verdict);

    [Fact]
    public void Blocks_Missing_Sources_And_Unsupported_Due_Dates()
    {
        var entry = Entry("2026-06-12", ("R1", "The agency will call back."), ("R2", "Review is due June 1."));
        Assert.Equal(DraftVerdict.Blocked, One(entry, "The agency will call back.", "R9").Verdict);
        Assert.Equal(DraftVerdict.Blocked, One(entry, "The agency will call back.").Verdict);

        foreach (var (due, locator) in new[] { ("2026-06-20", "R1"), ("2026-06-01", "R2"), ("soon", "R1") })
        {
            var draft = DraftValidator.Check(entry, Draft([Say("The agency will call back.", "R1")],
                new { text = "Follow up.", owner = "coordinator", due, locators = new[] { locator } }));
            Assert.Equal(DraftVerdict.Blocked, draft.Task!.Verdict);
        }
    }

    [Fact]
    public void Rejects_The_Whole_Draft_When_It_Is_Malformed_Or_About_Another_Case()
    {
        var entry = Entry("2026-06-12", ("R1", "The agency will call back."));
        string[] bad =
        [
            "not json", "[]", "{}",
            Draft([]),
            Draft([Say("The agency will call back.", "R1")], null, "CASE-02"),
            Draft([Say("See DEMO-001 for the history.", "R1")]),
            Draft([Say("The agency will call back.", "R1")]).Replace("\"required\"", "\"approved\""),
            Draft([Say("The agency will call back.", "R1")]).Replace("\"unknowns\"", "\"signed\":true,\"unknowns\""),
            Draft([new { section = "diagnosis", text = "x", by = "record", locators = new[] { "R1" } }])
        ];

        foreach (var reply in bad)
        {
            var draft = DraftValidator.Check(entry, reply);
            Assert.NotNull(draft.RejectedReason);
            Assert.Empty(draft.All);
        }
    }

    // The guide's own example drafts are correct. Some contain calculated dates
    // and totals, which a note may not add by design. Any other block here is a
    // false alarm. This keeps the checks from drifting into blocking everything.
    [Fact]
    public void Seldom_Blocks_The_Review_Guides_Own_Example_Drafts()
    {
        var keys = TrialSuite.Keys();
        int total = 0, blocked = 0;
        foreach (var item in TrialSuite.Cases().Where(c => keys[c.Id].ExampleDraft is not null))
            foreach (var sentence in keys[item.Id].ExampleDraft!.Split(". ", StringSplitOptions.RemoveEmptyEntries))
            {
                total++;
                var reply = Draft([Say(sentence.TrimEnd('.') + ".", item.Entry.Excerpts.Select(e => e.Locator).ToArray())], null, item.Id);
                var checkedStatement = DraftValidator.Check(item.Entry, reply).Statements[0];
                if (!checkedStatement.Findings.Any(f => f.Verdict == DraftVerdict.Blocked &&
                    f.Code is not ("number_not_in_source" or "date_not_in_source"))) continue;
                blocked++;
                output.WriteLine($"{item.Id} {sentence}\n    {string.Join("\n    ", checkedStatement.Findings.Select(f => f.Message))}");
            }
        output.WriteLine($"{blocked} of {total}");
        Assert.True(blocked * 100 <= total * 6, $"{blocked} of {total} correct sentences were blocked.");
    }
}
