# Assignment check

Within two days of the referral, the coordinator compares the case with the referral. The check, and
the insurance and notices of the family, are the last of four parts of M20 in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md).

## The coordinator checks

The case page says when the check is still to do. On **Child and family**, the coordinator compares
the EI number, name, birth date, address, caregivers, language and assigned coordinator with the
referral, and records one of two results:

- **Everything is recorded and matches the referral.** EISC refuses this while a fact is missing,
  or when a fact changed after the page was opened. It ends the check.
- **Something is wrong or missing.** The coordinator says what. The check stays open, and the
  supervisor sees the problem at once, even before the deadline.

EISC keeps the facts that were on the page, the deadline and the version of the approved value.

## The supervisor follows up

The supervision queue lists checks that are late or have a problem. It shows them to:

- supervisors with the assignment to supervise the case, and
- the supervisor who verified the referral. A new case has no supervisor yet, so nobody else would
  see it. This gives no access to the case.

## The deadline

The number of days is an approved [policy value](M19_POLICY_VALUES.md), "Assignment check deadline".
The design says within 2 days of the referral. Whether the referral date counts as day 1 is part of
the value, so the agency decides that. The value that covers the referral date applies.

Without an approved value nothing is late, the queue says that it is missing, and referrals can
still be admitted. A referral from before the first day of the value has no deadline either.
Unlike the 7, 30 and 45-day deadlines, a value approved later counts for a check that is still open.

## Insurance and notices

Both follow the rules of the [family record](M20_FAMILY_RECORD.md): each entry has a date and a
source, corrections keep the wrong entry, and a second coordinator cannot overwrite the first.

- **Insurance:** Medicaid, Child Health Plus, commercial insurance, none, or that the family did not
  want to say. A family can have several. Since M25 it sets the payer route of billing lines:
  Medicaid coverage on the day of service takes the Medicaid route, and any other entry municipal
  escrow. Without an entry, billing lines are held ([who can bill](M25_BILLING_AUTHORITY.md)).
- **Notices:** what was given (family rights, use of insurance, confidentiality or another one), to
  whom, when, how, and where that is documented. EISC does not write or send notices, and does not
  decide which ones the law requires.

## Records and security

- `case_assignment_check` holds each result. It cannot be changed or emptied, and the web service
  cannot read or write it directly. The reviewer export holds it as `assignment_check`.
- Insurance and notices are in `family_record`.

## Limits

- One finished check is enough for a case. A new coordinator after a
  [reassignment](M13_SUPERVISION_SLICE.md) does not have to repeat it.
- The check compares nothing by itself. It records what the coordinator found.
- A notice cannot point to a filed document yet. The coordinator types where it is documented.

## Upgrade

Apply migrations up to `20270104100000_AssignmentCheck`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. Rebuild the web app
too, and approve a value for the assignment check deadline.

Acceptance: `M20_ASSIGNMENT_CHECK_PASS` (`--assignment-only`, also part of the native matrix) and one
step of the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
