# R3.4D4 — Permanent coordinator reassignment

Since [M13](M13_SUPERVISION_SLICE.md) a supervisor can also do this in the browser,
under the same rules. The rest of this page describes the original offline step.

A recorded permanent coverage proposal may now be activated by the same
dedicated, restricted coverage operator, using `coverage-reassign` in
EI.Ingest. Enter the exact case ID, proposal ID, and
`ACTIVATE REASSIGNMENT <proposal ID>` in the protected terminal.
No credentials are accepted in command arguments.

Activation is a single database transaction. It rechecks current supervisor
scope and enrollment, target enrollment and independence, the latest proposal
version, complete current assignment intervals and open task snapshots.
Old grants end at the transfer instant; successor grants preserve their
original finite ends and scope. Only exact open primary tasks change owner.
Referral date, due dates, deadline bases, creation metadata, unrelated work,
clinical evidence and existing closure authority are not changed. Immutable
receipts preserve the prior and successor ownership, original grant metadata
and the exact transfer instant. Replay returns the original receipt without
repeating mutations, subject to current original supervisory authorization.
Current event-scope authorization remains mandatory even for historical reads.

This is a deliberately bounded administrative operation, not a general
handover of primary-specific evidence. It holds cases with active temporary
coverage, any delegated work or referral exception report, pending browser
mutation for either coordinator, changed snapshots, overlapping or scheduled
authority, or unmapped open task kinds. Historical delegated and exception
evidence still requires an explicit reconciliation design before those cases
can transfer. This does not grant new clinical scope, authorize production
operation, or turn on AI. No general browser activation action is introduced.

Synthetic restricted-login acceptance covers admission and stale holds,
atomic ownership and clock preservation, historical reads under current
scope, replay, revoked operator access and receipt/audit immutability.
