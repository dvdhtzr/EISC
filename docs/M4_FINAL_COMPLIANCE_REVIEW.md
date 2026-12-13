# M4 final compliance review

Reviewed implementation:
9239300fb3f7b86f005bba616f66cbf8593791a6

Accepted main:
519f025fd414c2e54688103d88bc34acc1d34b3a

## Confirmed implementation coverage

- Actual Microsoft Agent Framework deterministic executors.
- Trusted server-side CallContext and scoped repositories.
- Durable workflow admission, bounded recovery and fencing.
- Disabled drafting and no model invocation.
- HTTPS event-to-task and service-coordination billing.
- Independently verified operational evidence boundaries.
- Versioned instructions and 29 locked tool contracts.
- Audit preflight and fail-closed administrative endpoints.

Earlier checkpoint passes are retained evidence, not a
substitute for fresh consolidated acceptance.

## Corrective batch

The source review identified four bounded gaps:

1. New authorization approvals must not be admitted
   against a closed case. Application checks and database
   triggers are added. Existing authorized receipt replay
   remains available.

2. Stage-task scheduling must resolve exact authorized
   replay before rejecting new writes against a closed case.

3. Administrative disabled-effect JSON invariants must
   reject missing properties, nulls and incorrect types.
   PostgreSQL CHECK expressions now explicitly require TRUE.

4. Three expired worker claims must produce an immutable
   needs_review outcome. The recovery-limit branch receives
   a live database qualification test.

No locked tool contract or business calculation is changed.

## Specification section 5.1 capability mapping

| Agent | Implementation and boundary |
|---|---|
| Intake | Combined verified case admission and initial assignment; deterministic referral scheduling |
| Evaluation | Evidence checklist, verified consent binding, packet eligibility decision and health follow-up |
| Staffing | Search, reported offer and family choice, independently verified first visit, replacement search |
| Documentation | Append and correction history, supported source binding, atomic derived follow-up |
| Billing | Combined deterministic grouping, rule selection, units and amount calculation |
| Revenue | Validation, hold/release, recorded submission and remittance, correction/reconciliation |
| Review | Verified plan version, signed change request, internal routing, approved authorization and prior-visit linkage |
| Transition | Planning, verified notification/transfer recording and guarded closure |
| Audit | Authorized audit-integrity preflight only; full packet, manifest and release deferred to M7 |
| Drafting | Disabled policy and disabled queue disposition; model and drafting tools reserved for M6 |

The mapping does not imply unrestricted production
capabilities. Supported scopes remain those defined in
the compiled workflows and their acceptance scenarios.

## Approved specification and roadmap decisions

### MAF decoration

Specification section 5.2 describes methods decorated
for MAF with JSON-schema inputs and outputs.

The implementation uses typed MAF Executor handlers,
explicit tool references, server-side identity binding
and compiled schema locks. It does not provide a generic
MAF function-tool invocation surface.

Approved clarification: typed deterministic MAF executors
with explicit, locked tool contracts are the accepted
non-model agent implementation pattern. Model-facing
MAF function tools remain required for M6 drafting.

The user explicitly approved this clarification on
2026-12-12. The specification is amended accordingly.
No authentication, authorization, transaction, audit,
schema or replay requirement is waived.

### Signed corpus installation

Specification section 10 requires signed offline corpus
installation. The original milestone roadmap does not
assign its complete implementation explicitly.

Approved allocation: implement and qualify the offline
signed corpus installer in M6 before model-backed drafting
qualification, with release verification in M8.

The user explicitly approved this allocation on
2026-12-12. The current endpoint remains fail closed
until the signed installer is qualified.

### Audit exports

Complete packet construction, manifest verification,
release and retention belong to M7 under the existing
approved roadmap. M4 exposes only the audited preflight.

## Retained limitations

- Shared trusted application runtime database principal.
- Controlled worker interruption-window recovery rather
  than operating-system process-kill qualification.
- Three allowlisted deterministic background operations.
- Conservative verified evidence and disclosure scopes.
- No external notification, claim or payment transmission.
- No production AI enablement or external connectivity.
- No claim of production readiness for the .NET 9 baseline.

## Acceptance disposition

M4 remains open.

Fresh runtime acceptance, existing mutation thresholds,
Linux socket tracing, all six required CI jobs and
explicit milestone acceptance remain mandatory.

No acceptance criterion has been waived.
## Compliance remediation checkpoint

Commit:
01f5d09e6e90d611efd18e0c3d2eda02f96ebd51

Passed:

- Closed-case authorization approval rejection.
- Independent authorization database guards.
- Exact authorized stage-task replay after closure.
- Bounded worker recovery exhaustion.
- Administrative JSON invariant enforcement.
- Locked tool contract regression.
- All prior live persistence acceptance gates.
- Historical preservation: 10000/10000.
- Tenant isolation: 1000/1000.

Both specification clarifications are approved.
There are no pending roadmap decisions from this review.

This does not certify every possible operational or security
scenario, nor production deployment readiness.

Fresh candidate qualification, mutation regression, Linux
socket tracing, six-job CI verification and explicit merge
authorization remain required.

M4 remains open.
