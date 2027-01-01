# Billing and reconciliation workflow

The billing calculation, holds, submission, payments and corrections existed before
M14, but a real case could not get past "Calculated": nothing in EISC could record
the reviewed evidence that each step needs. This page describes what M14 changed.

EISC still sends no claim and moves no money. Every step records what a person did
outside EISC.

## Who does what

| Step | Biller | Supervisor |
| --- | --- | --- |
| Calculate a day | picks a day with billable activity | confirms the time of each activity first |
| Hold or release | validates, holds, releases | approves eligibility |
| Submit | records the submission | approves units and amount |
| Deliver | records each delivery and its outcome | |
| Payment | posts the remittance, reconciles | confirms the remittance |
| Reversal | records money that the payer took back | confirms the reversal |
| Correction | records the corrected line | confirms the signed correction |
| Difference | closes the review | accepts it, or states it is settled |

The biller works in the billing queue. The supervisor opens **Billing review** for a
case from the supervision queue. An administrator grants both on
[Case assignments](M5_CASE_ACCESS_ADMINISTRATION.md) (`billing` and `billing_review`).

The most important rules:

- Units, amounts and times always come from the server's records. Nobody types them,
  except the amount on a remittance or reversal, which the supervisor confirms.
- A supervisor cannot confirm an activity they recorded, or decide on a line they
  worked on, even through a second account of the same person.
- An approval counts only for the calculation it was given for. A decision about a
  difference counts only for the revision that the supervisor saw.
- A second delivery is possible only after the first was rejected. If nobody knows
  whether a claim arrived, that must be settled first, so no claim is sent twice.
- A remittance, reversal or claim reference can be recorded once.
- Corrections and reversals never change the earlier record.

**Changed boundary:** before M14, nothing in EISC could write billing evidence. Now a
signed-in supervisor can. The web service's database role still cannot insert
evidence. It can run one function, `eisc_billing_review_record`, which checks the
supervisor, the case assignment and their independence itself, and writes the audit
history.

**Evidence without an upload:** the supervisor names the document they checked (a call
log, a remittance advice) and confirms what it shows. EISC stores that reference, the
note, the person and the time. It does not store a copy of the document.

## Queue and line pages

The queue shows for each line what was calculated, submitted, paid and reversed, the
difference, and who has to do what next, with totals. Below it are the days with
billable activity that have no billing line, and why a day cannot be calculated yet.

A line shows its deliveries, payments, reversals, corrections and every earlier step.
It also shows whether the latest audit export of the case includes the last change.
Audit exports of a case now contain the history of its billing lines.

## Interrupted saves

All billing steps and decisions use the existing submission recovery. A retry after a
lost answer returns the original result and changes nothing twice.

Since M25, a line is also held when nobody may bill its day: see [who can bill](M25_BILLING_AUTHORITY.md).
It also needs four separate release checks, and relief once its filing limit has passed: see
[release checks](M25_RELEASE_CHECKS.md). The eligibility approval no longer covers credentials.
The payer's decisions and their reason codes are recorded too, and a rejected or denied claim is delivered again
only after its correction: see [payer outcomes](M25_PAYER_OUTCOMES.md). Bank deposits are matched to confirmed
remittances: see [deposits](M25_DEPOSITS.md). A supervisor splits an activity about several siblings between
them: see [sibling time](M25_SIBLING_TIME.md).

## Limits

- Time shared by several children is confirmed only through a split between them, so
  an unsplit shared day stays on hold.
- A day stays on hold when it contains an activity that the billing policy neither
  counts nor excludes.
- EISC does not submit a corrected claim again. The correction is settled with the
  payer, and a supervisor closes it.
- A billed activity that was corrected twice before billing recorded the first
  correction needs review by hand.
- Demo Mode has one identity, which cannot approve its own claims. A synthetic biller
  and reviewer therefore prepare DEMO-001 lines at several stages, and the demo
  identity reviews DEMO-002.

## Upgrade

Apply migration `20261229200000_BillingReconciliation`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. The
demo data appears after `Initialize-EiscDemoDatabase.ps1`.

Acceptance: `M14_CANDIDATE_DAY_PASS`, `M14_SUBMISSION_DELIVERY_PASS`,
`M14_REMITTANCE_REVERSAL_PASS`, `M14_CORRECTION_CLOSURE_PASS`,
`M14_SUPERVISOR_REVIEW_PASS` and `M14_AUDIT_LINKAGE_PASS`. They run with
`--demo-mode-only` and in the native matrix.
