# Primary follow-up evidence workspace

An accepted delegated report is not evidence that the primary coordinator contacted
the family. The primary coordinator may document a separate real live phone or
in-person service-coordination contact in the ordinary case workspace. The optional
delegated report reference and factual finding in the confirmed-facts form record
an explicit `delegated_followup:<report-id>` fact, alongside the actual family
participant and a parent-attributed fact. No event or task is created by accepting a
delegated report, and this reference alone does not establish evidence eligibility.

The delegated review workspace shows the current follow-up state, original
immutable link, correction hold, and (when current) the independent reconciliation
acknowledgement. The primary may explicitly submit the exact saved event reference
or, for corrected evidence, the exact current event and independent historical
reconciliation receipt references. Those references are available from case
history and the independent review operator's receipt, respectively. No clinical
approval, task closure, deadline change, or financial action is implied.

Reads and recoverable writes reuse the existing scoped repository functions and
database invariants. Recovery rechecks current report and primary authorization
on every operation; write payloads accept only the required exact references.
The original link remains immutable, and corrections invalidate current evidence
until the appropriate independent receipt and explicit acknowledgement exist.
No new migration or privileged runtime capability is introduced.

Qualification extends the existing synthetic live persistence fixture with actual
authenticated HTTP link and reconciliation recovery and replay, strict payload
rejection and revoked scope denial. The Chromium primary handoff journey also
verifies that a delegated report itself cannot be submitted as actual primary
evidence. Existing independent-review, immutability and task/financial invariants
remain in the fixture.
