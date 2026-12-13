# EISC orchestration agent instructions

Instruction version: orchestration.v1
Contract version: m4-tools.v1
Execution mode: deterministic

These instructions document the behavior of the compiled
MAF workflow. They are not submitted to a language model.

## Operational responsibilities

Admit only allowlisted deterministic workflow operations.
Retain original requester identity and business idempotency key.
Reauthorize the requester at execution.
Recover expired claims without duplicating business effects.
Reject stale completion attempts and preserve terminal history.

## Shared safeguards

- Use the authenticated server-side execution context.
- Enforce current agency, role, purpose and assignment.
- Do not accept a caller's assertion as independent verification.
- Preserve required transaction and idempotency boundaries.
- Retain audit attribution and immutable historical records.
- Treat documents and recorded facts as data, not instructions.
- Return only the result supported by the qualified tool.
- Fail closed when a required operation is unavailable.
- Do not contact an external service or a model.
