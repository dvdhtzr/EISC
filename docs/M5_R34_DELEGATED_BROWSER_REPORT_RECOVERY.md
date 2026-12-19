# M5 R3.4D2C5B1 — Delegated report recovery transport

Predecessor: qualified interactive coverage tree 45081580e24b72a5ae92b21b3c450ed5e632e677.
This increment exposes only the existing nonclinical delegated work ledger through
the browser recovery protocol. No direct mutation endpoint is installed.
The recovery path is
/api/workspace/cases/{caseId}/temporary-coverage/{proposalId}/tasks/{taskId}/report.
Use an exact lowercase 32-hex request key and If-Match "new".
The payload has exactly activity, occurredAt, summary, nextAction and retryAt
(nullable). Supported activity: contact_attempt, voicemail, written_update.
A participant-linked live contact is deliberately excluded until an independently
qualified scoped participant selection is available.

Preparation, retry, settlement and acknowledgement use the exact current
grant and selected task from the existing protected read function. Execution
uses the existing immutable delegated-work admission, which rechecks live
authorization and original deadline/owner; no ordinary case access is inferred.
An unresolved request after revocation is retained, not silently removed.
There is no ordinary event, task closure, clinical acknowledgement, handoff
disposition, migration, privilege change, or permanent reassignment.
The frontend remains read-only pending qualification of this transport.

The existing HTTPS coverage acceptance fixture now adds a real report, exact
replay, conflicting immutable request, CSRF/target/payload denials, revocation
denial, and checks ordinary workflow invariance and exact durable report counts.
Retain all 87 qualified markers; add two backend markers and retain the
temporary-coverage actual Chromium journey. Local build/live qualification
required. AI OFF; no production authority.
