using Xunit;

namespace EI.Tests.Integration;

// Acceptance tests from the brief (pp. 22, 28).
// Each test is skipped in M0 and will be implemented by the milestone noted
// in its Skip reason. Removing the Skip arg must never ship without a real
// assertion that reproduces the brief's "Required result" verbatim.

public class AcceptanceTests
{
    [Fact(Skip = "M1: deadline rules — referral Sep 1, consent Sep 8 keeps NYC day-45 at Oct 15.")]
    public void T01_Referral_Clock_Stays_Tied_To_Referral() { }

    [Fact(Skip = "M2: acceptance + proposed appointment — first-visit task stays open; service statuses independent.")]
    public void T02_First_Visit_Task_Open_While_Services_Independent() { }

    [Fact(Skip = "M1: evaluation packet — missing signed health evidence blocks the packet and assigns a follow-up.")]
    public void T03_Missing_Health_Evidence_Blocks_Packet() { }

    [Fact(Skip = "M3: billing minutes — 2 calls + voicemail + written update + filing = 5 events, 16 min, 2 SC units, 0 speech visits.")]
    public void T04_Minute_Counting_Yields_Two_Units_No_Speech_Visit() { }

    [Fact(Skip = "M1: billing holds — E02 missing end time holds the day; no derivation from a message or the next call.")]
    public void T05_Day_On_Hold_Without_Verified_Interval() { }

    [Fact(Skip = "M3: correction after payment — preserves $38.18 paid; flags $19.09 for review.")]
    public void T06_Signed_Correction_After_Payment_Preserves_Original_And_Flags_Difference() { }

    [Fact(Skip = "M1: transition — written opt-out before CPSE notification blocks the notification; other transition tasks continue.")]
    public void T07_Written_Opt_Out_Blocks_Notification() { }

    [Fact(Skip = "M4: AI off — zero model calls queued or run; two audit events.")]
    public void T08_Ai_Disabled_Means_No_Model_Calls() { }

    [Fact(Skip = "M3: idempotency — one event + one payment posting; conflicting reuse flagged for review.")]
    public void T09_Retransmits_Collapse_To_One_Event_And_One_Posting() { }

    [Fact(Skip = "M1: plan change — parent signs frequency reduction; existing authorization intact until effective change.")]
    public void T10_Parent_Signed_Reduction_Does_Not_Alter_Authorization_Until_Effective() { }

    [Fact(Skip = "M6: drafting — a draft binding F1 and F3 inconsistently surfaces a blocked statement.")]
    public void T11_Draft_With_Contradiction_Is_Blocked_In_Review() { }
}
