# Entering the signed family plan

`/cases/<case ID>/plan` is where the coordinator enters the plan that the family signed, and where a
supervisor approves it. It is the first of four parts of M21 in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). Before, plans and services could only be added
with a script.

## Steps

1. The coordinator files the signed plan under [Documents](M19_DOCUMENTS.md) as a **family plan**, and
   a supervisor verifies that it is one.
2. The coordinator enters the outcomes, the services with the family's answer, the first
   authorizations and the dates. This has no effect yet.
3. A supervisor opens the original, compares it and approves or rejects the entry.
4. The approval creates the plan, the accepted services and their authorizations together, or nothing.

After a rejection the coordinator can enter the plan again, starting from the rejected entry.

## Who can use it

| Person | Can do |
| --- | --- |
| The coordinator of the case, with **Family plan** | Read, enter |
| A supervisor with **Evidence review** on the case | Read, approve, reject |

An administrator grants **Family plan** on
[Case assignments](M5_CASE_ACCESS_ADMINISTRATION.md). A referral does not give it, because EISC already
kept plans apart from the rest of the case. Whoever entered a plan cannot approve it, whichever account
they use. The same holds for the coordinator of the case.

## Rules

- **A declined service is the family's answer.** It stays in the entry and never becomes a service, so
  it cannot be staffed, scheduled or billed.
- **An approved plan is not a start.** It records no visit and opens or closes no task. The
  [first-visit task](M13_SUPERVISION_SLICE.md) works as before.
- **An authorization can be missing.** The service is created, and staffing stays blocked.
- **An authorization number is used once** in the agency.
- The plan counts from the start of the day it was signed, in the time zone of the agency. It cannot be
  signed before the referral or in the future, or take effect before it is signed.
- Service coordination has no weekly visits. It counts as authorized.

## Records and security

- `plan_entry` holds what was entered, including declined services and outcomes. `plan_entry_review`
  holds the decision and names the plan. Neither can be changed or emptied, and the web service cannot
  read or write them directly. Both are in the reviewer export.
- The approval writes `plan`, `service` and `authorization`, which existed before. The web service still
  needs exact verified evidence to add a plan by itself.

## Offers before the plan

A therapist or agency sometimes offers visits before the plan meeting. The coordinator records that on the
same page with **Record an offer**: who offers, the service, the visits a week, the day and how they heard it.

- **An offer is a report.** It shows as *Reported, not verified*, and the page says that no visits are
  approved and no service has started. No supervisor approves it, because it has no effect.
- **It never becomes anything else.** The approved plan does not turn it into a service, a staffing offer or
  a start. The coordinator asks again and records the new answer under Staffing.
- **Only before the plan.** Once the case has a plan, new offers belong under Staffing. The earlier ones stay
  readable.
- An offer cannot be edited. **End offer** records that it was withdrawn or entered by mistake, and the
  offer stays in the history.

`early_offer` and `early_offer_end` hold these records, with the same protection as the plan entries, and
both are in the reviewer export.

## Limits

- One plan for each case. Change requests are recorded under [Plan changes](M23_CHANGES.md); a second version
  follows when an approved official change is put in effect.
- An authorization that arrives after the approval is [added on the same page](M21_CONSENT.md).
- The page records the signed plan. It does not collect signatures or write the official form.

## Upgrade

Apply migrations up to `20270107100000_EarlyOffers`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too. Coordinators need **Family plan** before
they can enter a plan.

Acceptance: `M21_PLAN_PASS` (`--plan-only`) and `M21_OFFERS_PASS` (`--offers-only`), both also part of
the native matrix, and one step of the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
