# Parent inspection requests

A parent may ask to inspect the early intervention record of their child. EISC records each request, shows when it
is due, and closes it only when a supervisor records its delivery through a reviewer export made for parent
inspection. This is the first part of M27 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), from page 17
of the design ("Records need a lifecycle"). EISC sends nothing.

## The records

| Record | Who | What must hold |
| --- | --- | --- |
| Request | The coordinator of the case, or a supervisor with its reviewer export | Who asked (not the child's name), what they asked to see, the day it was received (not in the future), any meeting or hearing day after it, and whether mediation or an impartial hearing was asked for |
| Delivery | A supervisor with the reviewer export of the case | A reviewer export of this case with the purpose **Parent inspection**, prepared on or after the day the request was received. The day and the way it was delivered, not before the export, and what was withheld and why, if anything. Once per request |
| Dispute | The coordinator or the supervisor | The day it was received, not before the request, and what the parent disputes, as received |

A closed case still takes requests, deliveries and disputes, because its records are kept. Each record is kept once;
a repeated save returns the page, and the same record with other details is refused.

## The due date

The earliest of:

- 10 calendar days after the day the request was received;
- the day before the meeting or hearing, when one is set;
- five working days after the day it was received, when the parent asked for mediation or an impartial hearing.

Working days skip Saturdays and Sundays. EISC has no agency holiday calendar, so the due date it shows is never later
than the true one; count agency holidays yourself. These limits are fixed in the code, not policy values. A request
that is not delivered by its due date shows **Overdue**. A delivery after the due date is kept and marked late.

## Where

- **Inspection requests of a case** (`/cases/<id>/inspections`): linked from the coordinator's case page and from the
  reviewer exports of the case. The coordinator and the supervisor record requests and disputes; the supervisor
  records the delivery.
- **Inspection requests** in the menu (`/inspections`): every request not yet delivered on the cases the person may
  record them for, the soonest due first.
- **Reviewer exports** (`/cases/<id>/exports`): prepare the copy with the purpose **Parent inspection**.

Every record keeps its history, writes an audit event (`inspection_request`, `inspection_delivery`,
`inspection_dispute`), is refused to anyone without access to the case, and appears in the reviewer export.

## Upgrade

Apply migrations up to `20270201100000_InspectionRequests`, then run `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M27_INSPECTION_REQUESTS_PASS` (`--inspection-requests-only`, also part of the native matrix) and the
interactive walkthrough.
