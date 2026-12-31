# Changes to the plan

`/cases/<case ID>/changes` records what the family or a provider asks to change in the plan, where the
request was sent, what was decided and, after an approval, the official change. Parts 1 and 2 of M23 in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). Before, a request needed an offline command.

**Nothing changes until the official change is put in effect.** Neither a request, nor an approval, nor
the official plan and authorization once entered change the plan, a service or an authorization. The child
keeps receiving what is authorized until then (test T10).

## Who can use it

| Person | Can do |
| --- | --- |
| The coordinator of the case, with **Family plan** | Read, record requests and their steps, enter the official change and put it in effect |
| A supervisor with **Evidence review** on the case, other than the person who entered it | Compare the official change and decide |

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

## The official change

After an approval, the coordinator files the official plan and authorization on the documents page, and a
supervisor verifies them. The coordinator then enters, from those documents, the date it takes effect, the
frequency as written, visits a week, minutes, where or how, the place, and the authorization's end date and
units. Supplemental evaluations have no official change; they have their own authorization (below).

A supervisor who did not enter it opens both originals and compares them, side by side, with the request
and the family's signed consent to start the service. The page lists what differs: another date than the
family asked for, other visits a week, or no consent that counts today. Without such a consent the change
cannot be approved. A rejected change can be entered again.

On or after its date, the coordinator puts an approved change in effect. In one step:

- The plan gets a new version from that date, with the official plan as its document. Earlier versions and
  the visits and claims recorded under them stay as they were.
- The authorization gets a new version from that date, with its end date and units.
- The service takes its new schedule and the new authorization. The other services move to the new plan
  version unchanged.
- Claims of the service dated on or after that date that were made with the earlier authorization are
  listed under **Claims to check again**, on this page and in the reviewer export. This is how a backdated
  change is flagged. EISC changes no claim.

Before a call, the new plan version shows as verified by the supervisor who approved it.

Not in this part: staffing tasks that the change makes unnecessary are not closed on their own. Close them as
before. The plan's signing date is the day the change was put in effect, not the date on the document.

## In the queue

The coordinator's queue shows each request of their open cases that waits for something:

- **Follow the plan change request** until it is returned, denied or approved.
- **Tell the family about the change decision and their rights** after a return or a denial.
- **Enter the official plan change** after an approval, or after the supervisor rejected it.
- **Put the approved plan change in effect**, due on its date.

The supervisor's document review list counts official changes waiting under **Plan changes**.

## Records and security

`plan_change_request`, `plan_change_step`, `plan_change_official`, `plan_change_official_review`,
`plan_change_effect` and `plan_change_billing_flag` keep their history, are closed to the web application's
database login and are in the reviewer export. Each save writes an audit event; the review keeps what was
compared. The web application can call only `eisc_plan_change_read`, `_add`, `_record`, `_attention`,
`_enter_official`, `_review_official` and `_put_in_effect`. A repeated save
after a lost answer is one record. The older offline amendment records (`ifsp_amendment`) are unchanged.

## Upgrade

Apply migrations up to `20270114100000_OfficialPlanChanges`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M23_CHANGES_PASS` (`--changes-only`) and `M23_OFFICIAL_CHANGE_PASS` (`--official-only`), both
part of the native matrix, and two steps of the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).

## Supplemental evaluations

A request for a supplemental evaluation gets its own authorization instead of an official change (part 4 of
M23, guide case EI-12). On the plan changes page, the coordinator records when the justification was reported,
then enters the authorization from a verified letter: its number and date. A supervisor who did not enter it
opens the letter and approves or rejects it; after a rejection the coordinator can enter it again.

The evaluation is due 30 days after the date of the approved authorization, and from nothing else. Until then
the page says there is no due date: the request, a prescription or a reported justification start no clock.
Once approved, **Complete the supplemental evaluation** is in the coordinator's queue with that due date, until
the appointment (not before the authorization) and the completed evaluation (not in the future) are recorded.
Supplemental authorizations waiting for a supervisor count under **Plan changes** in the document review list.

`supplemental_authorization`, `supplemental_authorization_review` and `supplemental_evaluation_event` keep
their history, are closed to the web application's database login and are in the reviewer export. The web
application can call only `eisc_supplemental_enter`, `_review` and `_event`. Apply migrations up to
`20270116100000_SupplementalEvaluations` and rerun the provision script (`Update-EiscDatabase.ps1` does both).
Acceptance: `M23_SUPPLEMENTAL_PASS` (`--supplemental-only`, also in the native matrix) and one walkthrough step.
