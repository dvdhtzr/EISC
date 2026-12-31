# Notice and objection before the district is told

`/cases/<case ID>/transition` records the notice given to the parent before the school district (CPSE) is
notified, and any written objection. It is part 1 of M24 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md),
for acceptance tests 1 and 2 and guide case T07.

EISC records what people did. It notifies no district and sends nothing to the family.

## Who can use it

| Person | Can do |
| --- | --- |
| The coordinator of the case, with the **transition** assignment | Read and record |
| A supervisor with **Evidence review** on the case | Read |

The page opens from **Closing this case** on the case page, next to the closing steps.

## The rule

The district can be notified only once 30 full calendar days have passed since the latest notice. The day of the
notice does not count: a notice given on March 1 allows notification from April 1. A case with no notice on file
cannot be notified. A later notice starts the 30 days again.

A written objection blocks the notification and nothing else. The transition plan and closing the case go on, and
closing no longer waits for a notification, as with a verified opt-out (T07). An objection cannot be recorded once
the district was notified. A family that changes its mind is a matter for a later part; for now the objection stays.

The rule is checked on every path that records the notification: the closing page, the older workflow requests,
and the database itself, which refuses the record whoever writes it. The closing page lists the reason as a
blocker: no notice, the 30 days still running, or the objection.

A written opt-out verified on the Evidence page keeps working as before. The page shows it as an opt-out.

## Records and security

`transition_notice` and `transition_objection` keep their history, are closed to the web application's database
login and are in the reviewer export. Each save writes an audit event. The web application can call only
`eisc_transition_read`, `eisc_transition_notice`, `eisc_transition_objection` and
`eisc_transition_notification_gate`. A repeated save after a lost answer is one record.

## Upgrade

Apply migrations up to `20270118100000_TransitionNotice`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

A case that is waiting for its district notification needs a notice recorded first, 30 full days before the
notification. Cases already notified are not affected.

Acceptance: `M24_TRANSITION_NOTICE_PASS` (`--transition-notice-only`, also part of the native matrix) and one step of
the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
