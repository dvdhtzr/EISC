# Referrals in the browser

`/referrals` takes a referral from the paper document to an open case. It is the first of four
parts of M20 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). Before, a referral was
registered with a database script and its identity was reviewed with an offline command.

## Steps

1. **Enter.** A coordinator or supervisor files the referral document and types the child's name,
   birth date, EI number and referral date.
2. **Verify.** A supervisor opens the document, compares it with what was typed and decides.
   Whoever entered the referral cannot verify it, whichever account they use. **Verified** names
   the first coordinator. **Hold** creates nothing.
3. **Admit.** The first coordinator admits the referral. EISC creates the case, three assignments
   and the four intake deadlines together. If one of the four approved policy values is missing, it
   creates nothing and says so. The referral date is day one, so September 1 gives October 15.

Until the admission a supervisor can put a verified referral on hold, and then verify it again with
another coordinator. After it, use [reassignment](M13_SUPERVISION_SLICE.md).

What was typed cannot be edited. Put a referral with a mistake on hold and enter it again.

After the admission the coordinator [checks the assignment](M20_ASSIGNMENT_CHECK.md). Its deadline
is a fifth value. It does not stop the admission when it is missing.

## Similar records

The supervisor sees known children, and referrals without a decision, that have the same EI number,
or the same name and birth date. Coordinators do not see them, because they may be about another
child.

| Similar record | What is possible |
| --- | --- |
| Same EI number, other name or birth date | Only a hold |
| Same EI number on another referral without a decision | Neither is verified until the other is on hold |
| Same child, with an open case | Only a hold |
| Same child, whose case is closed | Verify as the same child. The new case belongs to the same person |
| Same name and birth date, other EI number | Verify after saying that it is a different child |
| Same name and birth date, EI number unknown | Only a hold |

EISC never merges two children. The database applies the rules of
[identity review](M5_R34_IDENTITY_REVIEW.md) when the supervisor verifies, and again at admission.

A former name counts as the same name. A name that nobody [corrected](M20_FAMILY_RECORD.md) in the
earlier case leads to a hold.

## Who sees what

- Coordinators see the referrals that they entered or that name them as first coordinator.
- Supervisors see all referrals. This gives no access to the case that follows.
- An admitted referral stays on the page for 30 days.

## Records and security

- `referral_entry` holds what was typed, `referral_entry_opening` who opened the document and
  `referral_entry_review` each decision. They cannot be changed or emptied, and the web service
  cannot read or write them directly.
- A verified referral also creates the records that the admission always needed:
  `referral_admission_evidence` and `referral_identity_review`. A hold after that adds a review to
  them, which stops the admission.
- Two `referral_admission_evidence` records can now exist for one child and date, because naming
  another coordinator needs a new one. A child can still have only one open case.
- The reviewer export of the case holds all of them. It does not name the similar children.
- The offline command `referral-identity-review` works as before.

## Limits

- An EI number is required. A referral without one waits outside EISC.
- Addresses, caregivers and language are recorded after the admission, in the
  [family record](M20_FAMILY_RECORD.md).

## Upgrade

Apply migrations up to `20270101100000_ReferralEntry`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. Rebuild the web app
too.

Acceptance: `M20_REFERRALS_PASS` (`--referrals-only`, also part of the native matrix) and one step
of the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
