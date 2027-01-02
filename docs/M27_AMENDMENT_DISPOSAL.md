# Amendment and destruction requests, and approving a disposal

A parent may ask to amend a record, or to have the records destroyed. EISC records each request and the decision,
and an administrator approves the disposal of a closed case once it may be disposed of. This is the first half of the
third part of M27 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), from page 17 of the design
("Records need a lifecycle"; 34 CFR 303.410 and 303.416). Nothing is removed in this half: carrying out the
disposal, by a second person, with the disposal register that travels with backups, comes in the second half.

## The records

| Record | Who | What must hold |
| --- | --- | --- |
| Amendment request | The coordinator of the case, or a supervisor with its reviewer export | The day received (not in the future), who asked (not the child's name), the record they name and the change they ask for |
| Decision | The supervisor | Accepted, with what was changed and where (the change itself is made through the usual correction of that record), or refused, with the reason and the day the parent was told of the right to a hearing. Once per request |
| Destruction request | The coordinator or the supervisor | The day received, who asked and which records |
| Disposal approval | An administrator | The case is closed, every retention date has passed, and no legal hold is in place. The basis is the retention period or a destruction request of that case, with what was checked. Once per case |

EISC keeps records until their retention dates have passed (see [retention and holds](M27_RETENTION_HOLDS.md)), even
when a parent asks for them to be destroyed sooner. Counsel decides any exception outside EISC. A closed case still
takes requests. Each record is kept once; a repeated save returns the page, and the same record with other details is
refused.

## Where

- **Retention and holds** (`/cases/<id>/records`): amendment requests and decisions, destruction requests and the
  disposal status of the case.
- **Disposals** (`/admin/disposals`, administrators only): every closed case with its retention dates, what stands in
  the way of its disposal, any destruction request, and the approval. It shows case ids and dates, not names.

Every record keeps its history, writes an audit event (`amendment_request`, `amendment_accepted`,
`amendment_refused`, `destruction_request`, `disposal_approved`) and appears in the reviewer export.

## Upgrade

Apply migrations up to `20270203100000_AmendmentDisposal`, then run `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M27_AMENDMENT_DISPOSAL_PASS` (`--amendment-disposal-only`, also part of the native matrix) and the
interactive walkthrough.
