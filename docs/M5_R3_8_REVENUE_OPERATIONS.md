# M5-R3.8 Deterministic Revenue Operations

Status: **IMPLEMENTATION CANDIDATE — LOCAL QUALIFICATION PENDING**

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

The Windows checkout must run the focused unit tests and the retained M0-M5
regression gates before this package can be called qualified. The following
markers are required from the focused slice:

- `M5_R38_ACTIVITY_BOUNDARY_PASS`
- `M5_R38_EVIDENCE_GATE_PASS`
- `M5_R38_REMITTANCE_RECONCILIATION_PASS`
- `M5_R38_REVERSAL_HISTORY_PASS`
- `M5_R38_UNCERTAIN_TRANSFER_PASS`

The package remains an implementation candidate until those results are
persisted and reconciled with the existing retained evidence.
