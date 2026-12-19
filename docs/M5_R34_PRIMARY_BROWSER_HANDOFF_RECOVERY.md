# M5 R3.4D2C5C1 — Primary delegated handoff recovery transport

Qualified predecessor: c49294b84cb21084647b37a9f91959e998c0717e (90 markers).
GET /api/workspace/cases/{caseId}/delegated-reports/{reportId}/handoff
returns only the exact historical report and immutable handoff via the
existing primary authorization function. It requires the original and
current primary, active ordinary event scope and applicable intake scope.
The delegate, unrelated case and revoked primary scope are denied.

Submission uses the same exact logical path in the existing browser
recovery prepare/execute protocol; no direct POST is installed.
A lowercase 32-hex request key, If-Match "new", and exactly decision and
finding are required. Dispositions are received_for_followup and
needs_correction. The historical read guard is reused during all recovery
scope checks; business execution rechecks authority and preserves the
immutable report-bound disposition. Conflicting decisions cannot replace
the recorded handoff. No task closure, event, milestone, consent, billing,
assignment or provenance change is implied.

The real HTTPS fixture authenticates the synthetic primary and recipient
separately, verifies recipient and unrelated-case denial, no-store
historical read, CSRF and payload rejection, durable correction hold,
exact replay, conflicting disposition and current primary scope loss.
The database fixture checks the exact single new handoff and unchanged
ordinary workflow state. All 90 predecessor markers retained plus three
new primary handoff transport markers. Existing Chromium report-entry
journey remains required. A dedicated primary review interface and scoped
report discovery remain future increments. No schema or runtime privilege
changes. AI OFF.
