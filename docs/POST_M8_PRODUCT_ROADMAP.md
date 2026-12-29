# EISC Post-M8 Product Roadmap

## Purpose

M0-M8 closed the deterministic native Windows release scope. The next phase turns the qualified product foundation into a genuinely usable persisted application.

The current Demo Mode is intentionally synthetic. It is useful for visual orientation, but parts of its queue and authentication behavior are demo conveniences and must not be treated as proof that the persisted production workflow is complete.

AI remains disabled throughout this roadmap.

## M9 - Real local workspace foundation

Replace Demo Mode shortcuts with real persisted reads through PostgreSQL. Make the coordinator queue, case detail, evaluation, billing, supervision, and coverage routes work from persisted data. Replace unexplained authorization failures with explicit behavior and remove console errors from the primary walkthrough.

Exit criteria:

- DEMO-001 comes from PostgreSQL, not frontend constants.
- Every visible navigation item works or clearly states that it is not implemented.
- The primary coordinator walkthrough has no unexplained browser-console errors.

## M10 - Administrative identity and agency management

Provide an administrator workspace to create users, assign roles, associate users with agencies, enable or disable accounts, reset passwords, enroll or reset MFA, revoke sessions, and inspect administrative audit history.

The first administrator remains an offline operator/bootstrap concern. The browser must not create the first administrator. Passwords, TOTP secrets, and recovery material must never be displayed or logged.

Exit criteria include creating disposable role-specific users, signing in with them, verifying role restrictions, and confirming disabled accounts cannot sign in.

Implementation: [M10_ACCOUNT_ADMINISTRATION.md](M10_ACCOUNT_ADMINISTRATION.md). Its acceptance test covers these exit criteria.

## M11 - Safe disposable database lifecycle

Provide authorized local administration for database status, migration application, backup, restore, reset, DEMO-001 reseeding, blob cleanup, and database/blob consistency checks.

Reset must be unavailable in live/production mode, require explicit confirmation, stop or drain workers, create a pre-reset backup, and audit every reset/restore/seed action. Use disposable database identities where practical.

Exit criteria: reset, rebuild from migrations, reseed DEMO-001, reopen the queue, restore a backup, and verify database/blob consistency.

Implementation: [M11_DATABASE_LIFECYCLE.md](M11_DATABASE_LIFECYCLE.md). Its acceptance script covers these exit criteria.

## M12 - Real coordinator vertical slice

Complete the persisted coordinator workflow: open DEMO-001, review referral and services, record a contact, assign next action, complete first-visit work, handle missing health evidence, record corrections, and verify audit/idempotent replay behavior.

Every action must persist, survive refresh, reject stale or invalid writes clearly, and update the queue.

Implementation: [M12_COORDINATOR_SLICE.md](M12_COORDINATOR_SLICE.md).

## M13 - Evaluation, staffing, and supervision workflows

Complete evaluation packet review, evidence holds, staffing outreach, first-visit confirmation, temporary coverage, supervisor queues, reassignment, delegation, and interrupted-write recovery.

Role-specific views and cross-role handoffs must be persisted, authorized, and auditable.

Implementation: [M13_SUPERVISION_SLICE.md](M13_SUPERVISION_SLICE.md).

## M14 - Billing and reconciliation workflow

Complete synthetic financial operations: billable-event review, candidate units, hold/release, submission records, remittance, corrections, reversals, retransmission handling, reconciliation, and audit/export linkage.

No real claims or payment transmission is authorized.

Implementation: [M14_BILLING_SLICE.md](M14_BILLING_SLICE.md).

## M15 - Production-mode separation and hardening

Make Demo Mode technically local-only and visibly distinct. Reject unsafe configuration combinations. Require HTTPS and normal authentication outside Demo Mode. Separate demo, test, and live database profiles and requalify browser/API authorization.

Implementation: [M15_INSTALLATION_SEPARATION.md](M15_INSTALLATION_SEPARATION.md).

## M16 - Complete interactive acceptance

Run complete coordinator, evaluator, supervisor, billing, administrator, reset/restore, refresh/restart, session-expiry, accessibility, and error-state walkthroughs. AI remains disabled and unexplained console errors are release blockers.

Implementation: [M16_INTERACTIVE_ACCEPTANCE.md](M16_INTERACTIVE_ACCEPTANCE.md).

## Recommended sequence

Implement M9, then M10, then M11, followed by M12, M13, M14, M15, and M16. Do not expand into model-backed execution, external claims, real payment transmission, or production data processing without a new explicit scope decision.

## Definition of done for this roadmap

- All normal UI reads and writes use persisted, authorized data.
- Demo Mode is isolated from production behavior.
- Administrative destructive operations are disposable-only, confirmed, recoverable, and audited.
- Every milestone has repeatable Windows-native evidence.
- AI remains OFF.
