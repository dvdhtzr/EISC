# Service starts and visits

`/cases/<case ID>/service-visits` records, for each service of the current plan, the start-status form, provider
leave, missed visits and the visit that made up each one. It is part 5 of M23 in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), for guide cases EI-07, EI-09 and EI-11.

EISC records what people did. It files no form and sends nothing to a provider or the family.

## Who can use it

| Person | Can do |
| --- | --- |
| The coordinator of the case, with **Family plan** | Read and record everything on the page |
| A supervisor with **Evidence review** on the case | Read |

## Start-status form

The first completed visit is the one already verified from the attendance record (the first-visit task). The
form is recorded as a draft, then as filed with its receipt. A draft does not count as filed. Filing is refused
without a draft, without a verified first visit, or dated before that visit (EI-09: speech has a real first visit,
occupational therapy has none, so only speech can be filed).

## Provider leave

The provider, the first day, the last day when known, and what was said. Leave that has not begun is shown as
planned: it reports no interruption (EI-07).

## Missed and make-up visits

Each missed visit is recorded with its date (past, one a day per service) and why. A make-up visit is recorded
against the one missed visit it replaces, after it and not in the future, with the attendance record that shows
it. A report that the service resumed records who said so and when; it makes up no missed visit (EI-11).

## In the queue

The coordinator's queue, for open cases:

- **File the start-status form**, once the form is a draft and the first visit is verified.
- **Arrange the make-up visits**, while a service has missed visits that were not made up.

## Records and security

`service_start_status`, `provider_leave`, `service_visit_missed`, `service_visit_make_up` and `service_resumption`
keep their history, are closed to the web application's database login and are in the reviewer export. Each save
writes an audit event. The web application can call only `eisc_service_visits_read`, `_start`, `_leave`,
`_missed`, `_make_up` and `_resumed`. A repeated save after a lost answer is one record.

## Upgrade

Apply migrations up to `20270117100000_ServiceStartsAndVisits`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M23_SERVICE_VISITS_PASS` (`--service-visits-only`, also part of the native matrix) and one step of
the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
