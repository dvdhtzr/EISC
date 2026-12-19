# M5 R3.6 — IFSP amendments and recurring reviews

R3.6 adds an append-only, tenant-scoped projection boundary for IFSP
amendment records and recurring review records. Each record binds to the
exact plan identifier and version in force when it was recorded. A successor
plan is therefore visible as a successor and never rewrites earlier history.

Amendments carry an explicit request kind, disposition, reason, rights
follow-up, and optional external receipt or evidence references. `pending`,
`returned`, and `denied` decisions remain holds. Even `approved` is only an
explicit human decision record; it does not create authorization, service
activation, billing, submission, eligibility, or clinical authority.

Recurring reviews carry an explicit six-month or annual due date and one of
`scheduled`, `held`, or `completed`. An overdue current-plan review remains a
hold until an explicit completion record exists. Missing or conflicting
evidence is not converted into completion.

The evaluation workspace projects the current plan, immutable amendment
history, due dates, overdue state, hold reasons, and completion times. It
always reports that automatic effects are disabled.

Canonical live marker reserved for focused qualification:
`M5_R36_IFSP_AMENDMENTS_AND_RECURRING_REVIEWS_PASS`.
