# Sibling time

The last of five parts of M25, billing foundations, in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). It follows page 12 of the design.

## One activity about several siblings

When a coordinator's call or meeting concerns two or more siblings, the same activity is recorded in each child's
case, with the same start and end. Until now a supervisor could confirm such an activity only for one child, and the
calculation held the day, so that no minute is counted twice.

Now the billing review page says that the activity is **also recorded for** the sibling's case, and offers
**Split between the children** in place of **Confirm time**. The supervisor checks the source, enters each child's
minutes and confirms that they were about these children. The form starts with an even split and refuses shares that
do not add up to the activity's minutes.

A 20-minute call about two siblings, split evenly, gives each child 10 minutes. Each child's line counts only its own
share, and the shares add up to the call's minutes, so the call is never counted twice. An uneven split, such as 14
and 6 minutes, counts the same way.

## Rules

- The supervisor must hold the billing review of every child's case, and must not have recorded the activity.
- Every share is for another child, and each activity is the same: same person, kind, channel, start and end, in
  whole minutes.
- An activity that is already confirmed is not split, and a split activity is not confirmed again.
- The calculation checks the split again: the group must hold every overlapping billable activity of that person,
  each child once, with shares that add up to the minutes. Otherwise the day is held.
- A child's line and its receipt never show the other children.

## Records and security

A split is billing review evidence in each child's case: the confirmed time and the child's share
(`revenue_evidence` of kinds `interval` and `allocation`, with the group). It is written in one transaction through
`eisc_billing_review_record`, keeps its history, writes an audit event for each record and is part of each case's
reviewer export. A repeated save is stored once.

## Upgrade

No migration. Deploy the new application and rebuild the web app.

Acceptance: `M25_SIBLING_TIME_PASS` (`--sibling-time-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
