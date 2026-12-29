# R3.4D2C1 — Bounded temporary coverage activation

Since [M13](M13_SUPERVISION_SLICE.md) a supervisor can also do this in the browser,
under the same rules. The rest of this page describes the original offline step.
Baseline: 6f4e21f795bad93d48bde21433451bb5ebcf0ddb (60 markers, 197 agency audit entries).

The restricted interactive command coverage-activate requires the exact
case/proposal ID and explicit ACTIVATE COVERAGE confirmation. It consumes a
current immutable temporary proposal under the original current supervisor
binding. Revalidation checks the original case, primary, exact approval and
source intervals, current enrolled recipient, distinct identities, exact open
task snapshots, expiry and overlap. A stale proposal cannot create a new grant.
Activation starts now, not at proposal creation; replay returns the same
receipt only while authority remains valid. No ordinary assignment, ownership,
deadline, referral date, consent, revenue or clinical record is modified.

The append-only temporary assignment ledger confers selected nonclinical task
metadata access only. Ordinary events access exposes more than selected tasks,
so it is NOT granted. Allowed source scopes are events/intake and task types
initial contact, appointment, day-45, coordinator follow-up. Clinical/MDE work
and other scopes hold pending their own consent and authority review. A trusted
runtime repository identity reads only the exact active recipient coverage and
receives no general history access. Reads, activation and replay are audited.
Expiry and lifecycle/source/approval changes fail closed; account and exact
source/approval assignment changes append permanent invalidation. Existing
proposals remain proposal_only.

The live regression retains all sixty prior markers and adds confirmation,
stale/disabled/source-state holds, immutable activation, recipient-only task
metadata, ordinary history denial, overlap, lifecycle/source revocation, clinical
scope hold and actual elapsed expiry.
No browser/API route, delegated report/closure, consent authority or permanent
reassignment is added by this slice. These are subsequent boundaries.
Production authority is not provisioned. AI OFF.
