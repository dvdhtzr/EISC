# Delivered visits

Coordinators record each therapy visit from the provider's signed session note. Providers have no login for now,
so the note is the record: who gave the visit, when it started, how many minutes it lasted and how it was delivered.
This is the second of five parts of M26 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), and follows
page 14 of the design. Nothing is billed yet. Visit claims come in part 4 and check each visit against the
authorization, the verified session note and, where the rate needs one, the caregiver log.

## Therapy providers

Under `/billing-authority` an administrator records each therapy provider with the service they give, their name
and their provider number. A provider number names one provider at a time. A provider is ended like the other
records, with a last day and a reference.

## Recording a visit

On `/cases/<id>/service-visits`, under each service, choose **Record a delivered visit**.

- **From the session note.** File the note under Documents first, as a signed session note. Then choose the
  provider, the day, the start time, the minutes and the delivery, and pick the note. The provider must give this
  service. A note backs one visit, and two visits of a service cannot overlap. The note counts once a supervisor
  verifies it as a session note. The page shows whether it waits, is verified or was rejected.
- **The caregiver log.** When it arrives, file it under Documents and add it to the visit.
- **A parent's report.** Kept with who reported it and what they said, and marked on the page as never billed.
- **A visit recorded by mistake** is withdrawn with a reason. It stays on record and is never billed.

Every record keeps its history, appears in the reviewer export with the provider of each visit, and can be read,
not changed, once the case is closed. A repeated save returns the page; the same record with other details is refused.

## Upgrade

Apply migrations up to `20270127100000_DeliveredVisits`, then run `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M26_DELIVERED_VISITS_PASS` (`--delivered-visits-only`, also part of the native matrix) and the
interactive walkthrough.
