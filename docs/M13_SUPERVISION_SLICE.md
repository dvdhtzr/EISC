# Evaluation, staffing and supervision workflow

Most of M13 existed before as evidence reviews and offline operator commands.
This page describes what M13 changed.

## Coverage and reassignment

A supervisor opens a case from the supervision queue and can:

- start temporary coverage of selected tasks until a chosen time, and end it early
- permanently reassign the case with all of its open tasks
- see why a case cannot be reassigned now, which delegated reports still wait for
  the primary coordinator, and the earlier decisions on the case

The coordinator sees the cases they cover on **Temporary coverage**. They no
longer need to be told the case ID.

The rules are those of the [coverage](M5_R34_TEMPORARY_COVERAGE_ACTIVATION.md) and
[reassignment](M5_R34_PERMANENT_REASSIGNMENT.md) operator commands, which still
work. Both now run the same database functions. The most important ones:

- The supervisor needs the `coordination_assignment` case assignment. An
  administrator grants it on [Case assignments](M5_CASE_ACCESS_ADMINISTRATION.md).
- Nobody decides on a case they coordinate, or assigns it to themselves.
- A decision is refused if the case changed after the supervisor opened it.
- Reassignment is refused while coverage is active, and always when the case has
  delegated reports or a referral exception.
- Deadlines and the referral date never change.

**Changed boundary:** before M13 only a separate offline database login could
activate coverage or a reassignment. Now a signed-in supervisor can too. The web
service's database role still cannot read or write these records directly. It can
run four functions, which check the supervisor themselves and write the audit
history. Decisions made in the browser have no operator login recorded.

## First-visit task

A service without a first-visit task now offers **Open first-visit task**. The
service-start dates must be recorded first, because the deadline is the earlier of
the two ordinary start limits. The task closes only after a supervisor verified
the visit. A reassignment moves these tasks too. Temporary coverage does not
include them, because they need staffing access.

## Evaluation queue

The queue shows the packet deadline, who follows up missing health evidence, and
what is still outstanding before the packet can be reviewed. The evaluation page
lists the same items.

## Interrupted saves

Supervisor decisions and first-visit tasks use the existing submission recovery.
A retry after a lost answer returns the original result and changes nothing twice.

## Limits

- A case without a primary coordinator still has no assignment screen.
- Evaluation and staffing evidence is still verified with the offline review
  commands.
- Demo Mode has one identity, so the covering coordinator's screen stays empty there.

## Upgrade

Apply migration `20261229150000_SupervisionWorkflow`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. The
demo case DEMO-002 appears after `Initialize-EiscDemoDatabase.ps1` prepares a new
demo database.

Acceptance: `M13_TEMPORARY_COVERAGE_PASS`, `M13_REASSIGNMENT_PASS`,
`M13_FIRST_VISIT_TASK_PASS` and `M13_EVALUATION_QUEUE_PASS`. They run with
`--demo-mode-only` and in the native matrix. The operator commands are covered by
`--coordinator-coverage-proposal-only`.
