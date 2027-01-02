# The exposure record

When records of a case may have reached someone who should not have them, a supervisor opens an exposure. This is
the fourth part of M27 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), from page 17 of the design
("Incident drill"): stop access, identify the viewers, keep the disclosure log, report within one week (NYC), and keep
the receipts.

## Who

A supervisor with the case's reviewer export opens and works the exposure, under **Exposures** in the workspace. A
supervisor may not name their own account. Coordinators, billers and administrators cannot see exposures.

## Opening one

An exposure covers a case, or one reviewer export of the case. It records the day it was discovered (today or up to
a year back), what happened, and the accounts whose access stops. A case exposure names at least one account.

- The named accounts' current assignments to the case end at once. Each ended assignment is kept with the exposure.
  Closing the exposure does not restore them; an administrator grants them again.
- While an exposure of an export is open, nobody can open or download that export. The export page says why.

## Who acted on the records

The exposure page lists every account the audit history shows acting on the case or on any record of it (or, for an
export exposure, on the export): the roles, the number of events, and the first and last time. The audit history is
the disclosure log and is never changed.

## The deadline

The report is due a number of days after the discovery: seven unless an approved **Exposure report deadline** policy
value (1 to 30 days, NYC) says otherwise. The value used is kept with the exposure. The page shows the days left, and
an exposure not reported in time shows as overdue, or as reported late.

## Notifications and receipts

Each report to the authority and each notice to the family or another person is kept with its recipient, method,
day and summary. Each may have one receipt, with the day and the evidence. EISC sends nothing itself.

## Closing

Closing needs the report to the authority. After closing, nothing more can be added.

## Records

Every entry is kept unchanged: `exposure`, `exposure_access_stop`, `exposure_notification`, `exposure_receipt` and
`exposure_closure`. Each writes an audit event, and each is in the reviewer export of the case. An entry saved again
with the same id and content is saved once; with other content it is refused.

The test is `EI.Tests.Persistence --exposure-record-only`. Every value in it is invented.
