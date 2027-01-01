# Release checks and the filing limit

The second of five parts of M25, billing foundations, in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). It follows page 13 of the design.

## Four separate checks

The eligibility approval of a line no longer covers the credentials of the person who did the work. A supervisor
with the billing review of the case records four separate checks under **Record a check**, each with the document
they checked:

| Check | What the supervisor compares |
| --- | --- |
| Credentials | The credentials of the coordinator who did the counted work |
| Order | The order, that is the current authorization, for the day |
| Signatures | The signatures on the counted notes |
| Notes | That the counted notes are complete |

A check passes or fails. A failure needs a reason. A check belongs to the line as it was calculated: if the counted
activities or the authorization change, the checks must be recorded again. The newest check of each kind counts,
and the earlier ones stay in the history.

A line is validated and released only when all four passed. A missing check waits for a supervisor. A failed one
names who must fix it: an administrator documents credentials, and the coordinator gets a current order, signs or
completes the notes. Then a supervisor checks again. The approval of eligibility still confirms that the work is
not billed elsewhere and that the times do not conflict.

## The filing limit

The limit is a policy value, **Claim filing limit**, proposed and approved like the others under
[policy values](M19_POLICY_VALUES.md). It has two numbers: the days after the service day, such as 90, and the
days after a written acknowledgment of relief, such as 30. A new proposal starts at 90 and 30 days. With 90 days, a service on October 26 has January 24 as
its limit.

Each line shows its limit and the days left. When no value is approved for the day, the line says so and nothing is
held. The demo data and the test seed hold no filing limit, so their lines do not become late as time passes.

After the limit, validating, releasing or submitting the line holds it with `filing_limit_passed`, unless the
biller records relief on the line page. Relief needs:

- the documentation of the reason for filing late,
- the day the notice was sent to the fiscal agent,
- the day the written acknowledgment was received, and its reference.

The new limit is the relief days after the acknowledgment. The original limit stays on the line. A line has relief
at most once, and only before it is submitted. After the new limit too, the line is held with
`relief_limit_passed`.

## Records and security

Checks are billing review evidence (`revenue_evidence` of kind `release_check`), written by
`eisc_billing_review_record` like the other decisions. Relief is in `billing_filing_relief`, which keeps its
history and is closed to the web application's database login. The web application can call
`eisc_billing_line_filing` and `eisc_billing_filing_relief_record`. Only the biller assigned to the case records
relief, and each one writes an audit event. A repeated save is stored once. The reviewer export of a case holds its
checks and its relief.

## Upgrade

Apply migrations up to `20270123100000_ReleaseChecks`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

**Before billing again**, supervisors must record the four checks of every line that is not released yet. Lines
already released or submitted keep their state. No filing limit applies until one is approved.

Acceptance: `M25_RELEASE_CHECKS_PASS` (`--release-checks-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
