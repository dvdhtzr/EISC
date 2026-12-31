# Changes to the plan

`/cases/<case ID>/changes` records what the family or a provider asks to change in the plan, where the
request was sent and what was decided. It is the first of five parts of M23 in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). Before, a request needed an offline command.

**A request changes nothing.** Not even an approval changes the plan, a service or an authorization. The
child keeps receiving what is authorized until the official change is entered (part 2 of M23, test T10).

## Who can use it

| Person | Can do |
| --- | --- |
| The coordinator of the case, with **Family plan** | Read, record requests and their steps |
| A supervisor with **Evidence review** on the case | Read |

Coordinators arrive from the case and the family plan. A coordinator without **Family plan** is told so.

## A request

What should change (visits a week, another provider, another place or way of visiting, or a supplemental
evaluation), the service or, for an evaluation, the discipline, who asked and when, why, what the child
receives now, what they ask for, what matters most to the family and from when. One request for each
service can wait for a decision at a time.

## Its steps

| Step | Can follow | Needs |
| --- | --- | --- |
| Submitted for review | The request | A reference, such as the EIOD number |
| Pending | Submitted | |
| Returned, Denied | Submitted or pending | The reason given, and the rights follow-up, such as mediation or a hearing |
| Approved | Submitted or pending | The reference of the decision |
| Family told about the decision | Returned or denied | How the family was told |

Each step has a date, which is not in the future or before the request, and is final. A returned request
is asked again as a new one.

## In the queue

The coordinator's queue shows each request of their open cases that waits for something:

- **Follow the plan change request** until it is returned, denied or approved.
- **Tell the family about the change decision and their rights** after a return or a denial.
- **Enter the official plan change** after an approval.

## Records and security

`plan_change_request` and `plan_change_step` are new. Both keep their history, are closed to the web
application's database login and are in the reviewer export. Each save writes an audit event. The web
application can call only `eisc_plan_change_read`, `_add`, `_record` and `_attention`. A repeated save
after a lost answer is one record. The older offline amendment records (`ifsp_amendment`) are unchanged.

## Upgrade

Apply migrations up to `20270113100000_PlanChanges`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M23_CHANGES_PASS` (`--changes-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
