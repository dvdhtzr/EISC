# M5 R3.7 — transition and closure foundation

This bounded R3.7 increment adds an append-only, tenant-scoped,
RLS-protected transition evidence boundary. It records explicit human
evidence for age-three and potential preschool eligibility calculations,
notification and conference windows, written objections, packet-transfer
authority and receipts, district responses, placement and start evidence,
EI exit evidence, and remaining clinical and financial responsibilities.

The boundary deliberately records evidence and holds only. It does not
calculate clinical eligibility, create placement or signature authority,
submit packets, activate services, create billing, or close a case
automatically. Written objection is a distinct evidence kind and can be
recorded as blocking notification while leaving other transition work
available for explicit human handling. Unknown transfer outcomes remain
unknown until a separate reconciliation receipt is recorded.

The table is append-only, tenant-scoped, protected by RLS, and writes an
audit-chain entry for each new evidence record. Exact request replay returns
the original evidence identity; conflicting replay is rejected. Transfer
authority and transfer receipt have independent required fields, including
the exact packet version.

Focused marker:
`M5_R37_TRANSITION_AND_CLOSURE_FOUNDATION_PASS`.

The follow-on readiness increment adds a protected readiness projection and
conditional closure guard. It computes explicit age-three and late-referral
facts, validates notification and conference boundary evidence, retains
written-objection and unknown-transfer holds, requires district and actual
start/exit evidence, and refuses closure for unresolved financial work,
continuation without verified eligibility/election, or overlapping
unauthorized-service evidence. Existing M4 cases without an R3.7 transition
stream retain their prior closure behavior; once an R3.7 stream exists, the
guard is mandatory. The projection is read-only evidence and has no
automatic clinical, eligibility, placement, transfer, billing, submission,
signature, service or production effect.

Focused markers:
`M5_R37_TRANSITION_READINESS_AND_CLOSURE_GUARDS_PASS`.
