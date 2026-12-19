# R3.4D2A — Ordinary coordinator coverage and reassignment rules

Qualification starts from R3.4D1C's integrated exception browser candidate
`ec784214c9be5f42129d8d7a9de91315f88c0999` (53 previous backend
markers, 13 actual authenticated browser journeys, 383 persisted audit
entries independently verified). This boundary adds only a deterministic
proposal planner and focused tests. It does not persist assignments, grant
operator authority, or change any browser/API/SQL/clock implementation.

The planner consumes trusted case, account, assignment and task snapshots.
A future repository must obtain and lock these facts atomically; a request
must never supply its own authoritative role, scope, task clock or version.
The proposed dedicated supervisor scope is `coordination_assignment`.
It is not provisioned or authorized by these rules. Other supervisor,
clinical review and emergency access scopes do not authorize handovers.

Temporary coverage explicitly identifies source assignment IDs, a
different eligible coordinator, the exact covered work, a reason and a
finite end. It starts at the authoritative current time, never backdates,
cannot extend a source assignment, cannot transfer primary ownership, and
does not change any due date, task status or clinical authority. The output
identifies proposed scoped task coverage only; actual delegated task
execution remains pending.

Permanent reassignment identifies all current primary coordinator scopes
and all current open primary-owned tasks; it preserves finite source scope
ends, records proposed predecessor/target ownership and retains original
referral and task clocks. Closed work and tasks owned by other roles are
not moved. Future scheduled primary grants, overlapping coordinator grants,
unknown scope, incomplete work selection, stale or cross-case facts and
ineligible accounts fail closed for reconciliation. No automatic assignment,
clock extension, exception approval, task closure or emergency access occurs.

The initial ordinary scope allowlist is events, intake, evaluation,
staffing, plans, consents, transition and review. Every scope must be selected
from an exact existing current primary coordinator grant (never inferred).
The rule requires events because existing coordinator access requires it.
A later persistence boundary must separately check the actual minimum scope
needed per task, current consent/evidence limits, and revalidation on each
operation; authorization semantics of those scopes are unchanged.

Next: immutable coverage/reassignment receipts, restricted supervisory
operator binding, exact transactional grant/ownership handling and history
projection, followed by supervisory attention and actual browser qualification.
Late-referral routing remains a distinct subsequent requirement. No
production authority is approved. AI remains OFF.
