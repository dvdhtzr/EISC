# Claim payments

After the submission of an evaluation claim or a visit claim, the biller records what the payer decided and paid, a
supervisor confirms each remittance, and confirmed remittances are matched to bank deposits. Before the submission, the
filing limit holds a claim that is late until the biller records relief. This is the second half of the fifth part of
M26 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), and completes M26. It follows page 14 of the design,
with the same rules as the coordination lines of M25. EISC sends nothing.

## The records

| Record | Who | What must hold |
| --- | --- | --- |
| Payer's decision | The biller of the case | The submission. Rejected, denied or partly paid keeps the payer's reason codes and wording as received, who must supply what is missing, and what is missing. Accepted or paid keeps reason codes only if the payer gave any. Not before the submission day and not in the future |
| Correction | The biller of the case | The latest decision is a rejection or a denial. Nothing else is recorded for the claim until it is corrected |
| Remittance | The biller of the case | A decision to pay (accepted, paid or partly paid). The day paid, the amount in cents, the amount allowed if given, and a remittance reference used once |
| Confirmation | A supervisor with the billing review of the case | The supervisor did not post the remittance, under any account of theirs, and names the remittance advice they checked |
| Filing relief | The biller of the case | Before the submission, with a filing limit in force for the day of service. The documented reason, the day the notice was sent (not before the day of service) and the day and reference of the payer's acknowledgment. Once per claim |

A claim counts as paid when its confirmed remittances reach the amount its approval fixed. Each record is kept once;
a repeated save returns the page, and the same record with other details is refused.

## The filing limit

The approved value **Claim filing limit** gives the days after the day of service (90 by default) and the days
after the acknowledgment of relief (30). When the limit has passed, the claim shows **Past its filing limit**, and it
is neither approved, released nor submitted until the biller records relief. If the limit passes again after the
relief, the claim cannot go on.

## Deposits

**Billing → Deposits** lists the confirmed remittances of claims beside those of coordination lines. A claim
remittance is on the route of its day of service: Medicaid, or municipal escrow. A deposit holds remittances of its own
route only, and is matched when they add up to its amount.

## Where

- **Claims of a case** (`/cases/<id>/claims`): under each submitted claim, the biller records the payer's decisions,
  corrections and remittances, and a supervisor with the billing review confirms remittances. The filing limit and
  any relief show before the submission.
- **Work queues:** a claim shows who acts next: the biller for a decision, a correction or relief, a supervisor for a
  remittance to confirm.

Every record keeps its history, writes an audit event, appears in the reviewer export, and is refused on a closed
case.

## Upgrade

Apply migrations up to `20270131100000_ClaimPayments`, then run `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M26_CLAIM_PAYMENTS_PASS` (`--claim-payments-only`, also part of the native matrix) and the interactive
walkthrough.
