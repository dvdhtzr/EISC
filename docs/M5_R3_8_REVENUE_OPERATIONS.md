# M5-R3.8 Deterministic Revenue Operations

Status: **LOCAL QUALIFICATION PASSED — FORMAL M5 CLOSEOUT PENDING**

This package advances the first R3.8 vertical slice without changing the
qualified M3 service-coordination calculation or its immutable history.

## Implemented in this slice

- Explicit activity identity for coordination, evaluation and direct service.
- Explicit unit basis so evaluation claims cannot use SC minute arithmetic.
- Verified effective-dated USD rate evidence and verified modifiers.
- Eligibility, signature, credentials, orders, authorization, service-date,
  duplicate, interval and timely-filing evidence gates.
- Deterministic claim states for received, rejected, accepted, denied,
  partial, paid, reversed, correction review, issue review and closed.
- Remittance recording that preserves the original calculated and remitted
  amounts and never performs a refund or automatic reversal.
- Adjustment reconciliation required before closing partial or correction
  issues.
- Manual transfer identity, content version, destination, attempt identity,
  receipt and uncertain-result reconciliation.

## Explicit non-effects

- No external claim submission.
- No payment, refund, notification or clinical/service effect.
- No AI or model invocation.
- No overwrite of accepted M3 revenue history.
- No relaxation of tenant, authorization, append-only or human-review
  boundaries.

## Required qualification

Local qualification completed on 2026-12-20. The focused R3.8 test suite
passed 54/54 tests. The full isolated acceptance harness also passed the
retained M2 live acceptance, ordinary M5 regression, split acceptance,
live persistence, browser/API, billing, recovery, staffing, evaluation,
AI-OFF and security-boundary checks.

The qualification was performed against synthetic data only. No external
claim submission, payment, notification, production deployment or AI call
was performed.

The qualification markers required from the focused slice are:

- `M5_R38_ACTIVITY_BOUNDARY_PASS`
- `M5_R38_EVIDENCE_GATE_PASS`
- `M5_R38_REMITTANCE_RECONCILIATION_PASS`
- `M5_R38_REVERSAL_HISTORY_PASS`
- `M5_R38_UNCERTAIN_TRANSFER_PASS`

The focused tests and retained regression evidence are reconciled locally;
the package remains subject to final M5 R4/R5 closeout review.
