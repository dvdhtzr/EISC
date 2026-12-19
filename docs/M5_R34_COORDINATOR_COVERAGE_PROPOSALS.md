# R3.4D2B1 — Persisted ordinary coverage and reassignment proposals

Starting from qualified coverage rules (D2A), this migration defines a
proposal-only SQL boundary, not operational assignment authority. A separate
NOLOGIN group, eisc_coverage_operator, receives execute permission only on
eisc_submit_coverage_proposal. A trusted deployment owner must separately
bind an individual restricted login to a current enrolled supervisor. No
existing runtime or packet operator receives this power. The function also
requires a current case-level coordination_assignment supervisor scope.
Account lifecycle changes invalidate the binding permanently; revoked bindings
cannot be reinstated. No production login or supervisor scope is provisioned.

The caller supplies only exact requested identifiers, optimistic proposal
version, mode, end and reason. The database verifies current case ownership,
distinct persons, target eligibility, exact source assignment IDs and
known scoped open task IDs, rejecting overlaps, unknown task scope, stale
versions, incomplete permanent handovers and scope expansion. A temporary
proposal keeps the primary and bounded source ends; a permanent proposal
preserves the selected existing scope ends and gives the proposed successor
and old owner separately. The original referral date, approval assignment
IDs, task clocks, scope history and expected task version are derived
from database records, never supplied by the requester.
Known task mapping at this boundary: intake referral clock tasks require
intake, signed health evidence follow-up requires evaluation, and generic
coordinator follow-up requires events. Unknown task kinds hold the proposal
rather than widening the scope. A subsequent execution boundary must
revalidate the entire authoritative snapshot and scope policy, including
current substantive consent and case access, before applying anything.

Every receipt is explicitly proposal_only. Exact authorized replay returns
the immutable historical result even if the requested coverage interval
has subsequently elapsed; no implied current eligibility is conveyed.
A changed payload under the same request ID fails. Stale proposal versions
fail. Revoked scope or binding denies even exact replay. Neither proposals
nor replay modify assignments, primary coordinator, tasks, deadline dates,
consents or revenue. The new function does not expose clinical documents or
event content. Audit events record successful submissions and replays.

The dedicated persistence fixture reruns the 53 earlier backend regression
markers then exercises actual restricted login admission, exact snapshots and
replay, no operational mutation, proposal immutability and revocation with
persisted audit verification. Earlier browser and rule qualifications are
retained without a frontend change.

Pending: dedicated operator command and safe inspection/readback, actual
temporary and permanent assignment application with immutable ownership
history and revalidated authority, supervisor queue, late-referral routing
and integrated browser qualification. No production authority. AI OFF.
