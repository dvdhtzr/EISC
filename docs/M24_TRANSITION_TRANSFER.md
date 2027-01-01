# Documents sent to the district

The transition page (`/cases/<case ID>/transition`) records the parent's permission to send documents, each transfer
with its exact list, and each receipt. It is part 3 of M24 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md),
for acceptance test 3 and guide case EI-16. Who can use it is the same as for
[the notice and objection](M24_TRANSITION_NOTICE.md). EISC records what was sent and received. It sends nothing.

## Records

- **Permission.** What it covers (the transition forms, or the evaluation reports), the day it was signed, and who signed.
  The two are separate: permission for the forms does not cover the reports.
- **Transfer.** The day, how it was sent (for example the district's transfer system), and the exact list. Each document
  is a form or an evaluation report.
- **Receipt.** The transfer it answers, the day, its reference and the documents it lists. Each must be on that transfer.

## Rules

- A transfer that lists forms needs a forms permission signed on or before its day. One that lists evaluation reports
  needs the separate reports permission.
- A document is delivered only when a receipt lists it. A receipt for five forms leaves the evaluation reports on the
  same transfer undelivered (EI-16).
- A document a receipt already lists cannot go on a new transfer, so it is not sent twice. Names are compared without
  regard to capitals. An undelivered document can be sent again.
- Receipts are dated between the transfer and today; permissions and transfers between the referral and today.

## Records and security

`transition_permission`, `transition_transfer` and `transition_receipt` keep their history, are closed to the web
application's database login and are in the reviewer export. Each save writes an audit event. A repeated save after a
lost answer is one record.

## Upgrade

Apply migrations up to `20270120100000_TransitionTransfer`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M24_TRANSITION_TRANSFER_PASS` (`--transition-transfer-only`, also part of the native matrix) and one step of
the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
