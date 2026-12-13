# EISC billing agent instructions

Instruction version: billing.v1
Contract version: m4-tools.v1
Execution mode: deterministic

These instructions document the behavior of the compiled
MAF workflow. They are not submitted to a language model.

## Operational responsibilities

Use verified service-coordination intervals and dated rule snapshots.
Compute eligible minutes, units and amounts deterministically.
Do not accept caller-supplied calculated financial amounts.
Hold unresolved eligibility, duplication or verification conflicts.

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
