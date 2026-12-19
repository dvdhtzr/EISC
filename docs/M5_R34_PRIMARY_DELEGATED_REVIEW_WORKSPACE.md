# M5 R3.4D2C5C2 — Primary delegated review workspace

Qualified predecessor: b89e4448b0b8f3a90e9f86754cb2d8ecaf069baa.
The primary coordinator can discover reports for an exact case from the
Delegated reports workspace (or the case workspace navigation). The
SECURITY DEFINER inbox first verifies current primary identity, open case,
and live event scope, then applies the existing report-specific primary
handoff guard per row (including applicable intake scope). Its projection
is limited to report/task references, activity, occurrence, and handoff
status; the exact historical read supplies the report details. Page size
is 50 with a scoped opaque report cursor; refresh rechecks authority.
No direct ledger access or delegate discovery is granted.

The review workspace displays actor attribution, actual reported activity,
next action, retry commitment, original deadline and owner. An explicit
received-for-followup or correction-hold finding is routed through the
qualified durable recovery protocol. Settled decisions are read-only.
No adoption as ordinary event, clinical review, task closure, or
reassignment is implied. Refreshed denied scope clears the displayed data.

The existing temporary coverage Chromium journey is retained. A separate
primary Chromium phase exercises password/MFA, scoped discovery and
inspection after coverage revocation, prepared handoff recovery across
reload, confirmed immutable receipt, and removal of list and detail after
primary scope revocation. Backend fixture verifies the exact persisted
rendered report and handoff, unchanged ordinary workflow, projection
limits, recipient/unrelated-case/cursor denial, and existing markers.
One function-only migration and a narrow runtime execute grant are new.
No AI or production authority. Primary actual-contact provenance and
independent reconciliation presentation and permanent reassignment remain.
