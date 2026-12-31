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

## Limits

- One plan for each case. Changes and a second version are milestone M23.
- An authorization that arrives after the approval cannot be added yet. That is the next part of M21.
- The page records the signed plan. It does not collect signatures or write the official form.

## Upgrade

Apply migrations up to `20270105100000_PlanEntry`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too. Coordinators need **Family plan** before
they can enter a plan.

Acceptance: `M21_PLAN_PASS` (`--plan-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
