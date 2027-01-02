# Claim steps

A supervisor approves an evaluation claim or a visit claim, and the biller releases it and records its submission.
This is the first half of the fifth part of M26 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), and
follows page 14 of the design. Payer decisions, remittances, deposits and the filing limit for these claims are in
[the second half](M26_CLAIM_PAYMENTS.md). EISC sends nothing.

Evaluation and visit claims have steps of their own, not coordination billing lines: a coordination line is one per
child and day, counted from minutes into units, and the design keeps testing time and visits out of that calculator.

## The steps

| Step | Who | What must hold |
| --- | --- | --- |
| Approval | A supervisor with the billing review of the case | Nothing holds the claim, it has an amount, and the supervisor did not open it or record its visit, under any account of theirs |
| Release | The biller of the case | An approval, and the records still give the amount it fixed |
| Submission | The biller of the case | The release. The day it was submitted outside EISC, not before the release and not in the future, and the payer's claim reference, used for one claim only |

The approval fixes the amount, the rate, the modifier and the day of service. If the records change before the
release (the child moved, a rate changed, a hold came back), the claim shows **Changed since its approval** and needs
a new approval. Each step is recorded once; a repeated save returns the page. A released claim cannot be withdrawn.

## Where

- **Billing work queue:** the biller sees **Evaluation and visit claims** for the cases they bill, with each claim's
  state and who acts next.
- **Supervision work queue:** a supervisor with a billing review sees **Claims to review** for those cases.
- **Claims of a case** (`/cases/<id>/claims`): the biller opens, withdraws, releases and records submissions; a
  supervisor with the billing review of the case reads it and approves.

Every step keeps its history, writes an audit event, appears in the reviewer export, and is refused on a closed case.

## Upgrade

Apply migrations up to `20270130100000_ClaimSteps`, then run `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M26_CLAIM_STEPS_PASS` (`--claim-steps-only`, also part of the native matrix) and the interactive
walkthrough.
