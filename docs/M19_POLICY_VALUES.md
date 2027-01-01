# Policy values

`/policy-values` holds the deadlines, transition dates, billing rules, rates and signing
systems that EISC works with. It is for administrators and supervisors. This is the first
of four parts of M19 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md).

Since M26 it also holds the [rates of evaluations and visits, and the rate modifier](M26_CLAIM_RATES.md).

## Proposing and approving

1. An administrator or supervisor chooses **Propose a change** or **Propose a value**, and
   enters the value, its source and section, the dates, and whether it is invented for
   testing or approved by the agency.
2. The proposal has no effect.
3. A supervisor who is another person approves or declines it and says what they checked.
   EISC compares people, not accounts. The proposer can withdraw it.
4. An approval adds a new version. No earlier version is changed or removed.

EISC checks a value before it is saved, so that the rules that read it can use it. Day 45
after referral always stays 45 days. Only its source and dates can change.

## Which version applies

The newest version that covers a date applies on that date. If a version has an end date and
an earlier one runs longer, the earlier one applies again afterwards.

Two different rules cannot cover the same activity and date. Signing systems are separate
values, so there the limit is one rule for each system. To stop accepting a system, propose
a new version with **Signatures from this system are approved** switched off.

A proposal is refused if another version was approved after it was made. Withdraw it and
propose the change again.

## Effect on earlier work

- Recorded amounts and task deadlines do not change. Referral and evaluation packet
  deadlines use the values that were known when the case was opened.
  A value approved later does not give an older case a deadline.
- Transition dates, service-start dates and the deadline of an open
  [assignment check](M20_ASSIGNMENT_CHECK.md) are calculated when a page is opened, so a new version
  changes them for open cases too.
- A billing day that is not calculated yet uses the newest version for that day.
- The [claim filing limit](M25_RELEASE_CHECKS.md) is read whenever a line is opened or moved forward, so a new
  version changes the limit of lines that are not submitted yet.
- A billing line keeps the version it was calculated with. If a newer version covers its
  day before it is released or submitted, the line is held. EISC has no button to calculate it again.

Before this change, billing counted every version that covers a day. A second version of the
rate would have put all its days on hold, and a line at the new rate could not be released.
Now an older version of the same rule no longer counts. Two different rules still do.

## Records and security

The tables `policy_proposal` and `policy_proposal_decision` keep every proposal and decision
and cannot be changed. The web service cannot read or write them. It can run three functions
that check the role and the person, and write the audit history. A repeated save is stored once.

A reviewer export includes the proposal and approval of each rule that the records of the
case name. Values loaded by a script have none, and the page says so.

## Upgrade

Apply migrations up to `20261230160000_PolicyValueApproval`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. Rebuild the web
app too.

Acceptance: `M19_POLICY_VALUES_PASS` (`--policy-values-only`) and `M19_POLICY_BILLING_PASS`
(`--demo-mode-only`), both also part of the native matrix, and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).

In Demo Mode one person has every role. They can propose a value, but not approve it.
