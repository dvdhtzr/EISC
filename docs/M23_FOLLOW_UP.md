# Reviews and follow-up

`/cases/<case ID>/follow-up` follows the plan between its changes: the six-month and yearly reviews, the
progress reports asked of providers, and what the coordinator did after the family withdrew a consent. It is
part 3 of M23 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). The older offline review records
(`recurring_review`) are unchanged.

EISC records what people did. It books no meeting and sends nothing to a provider or the family.

## Who can use it

| Person | Can do |
| --- | --- |
| The coordinator of the case, with **Family plan** | Read, book reviews and record that they were held, ask for and receive progress reports |
| The coordinator of the case, with **Consent** as well | Record the follow-up of a withdrawn consent |
| A supervisor with **Evidence review** on the case | Read. Withdrawn consents only with **Consent** too |

## Reviews

The reviews are worked back from the end of the current plan version: the yearly review is due on its last
day, the six-month review six months before (when the plan lasts that long). Each is booked with its meeting
date, then recorded as held with what was decided, on or after the meeting and not in the future. A plan
without an end date has no reviews yet.

| Status | When |
| --- | --- |
| Not due yet | More than 30 days before it is due |
| Due | 30 days or less before, and not booked |
| Late | 14 days or less before, or past, and not booked |
| Booked, Held | After those steps |

## Progress reports

Asked of whom, when and what for, for one service of the plan. Then received on a date, with what it covers.

## Withdrawn consents

When a consent is withdrawn on the consent page, the coordinator follows up the same day for the service that
consent covered, and no other: the provider was told, visits were stopped, the family was told what happens
next, with a note. A consent signed again later is a new consent.

## In the queue

The coordinator's queue, for open cases:

- **Book the review of the plan**, from 30 days before it is due. From 14 days it is overdue.
- **Record the outcome of the plan review**, once the meeting date passed without it.
- **Follow up on the withdrawn consent**, due the day the withdrawal was recorded, with its service.

The supervisor's document review list shows, under **Plan reviews**, how many reviews of each case are due
and how many are late.

## Records and security

`plan_review_step`, `progress_report_request`, `progress_report_receipt` and `consent_withdrawal_follow_up`
keep their history, are closed to the web application's database login and are in the reviewer export. Each
save writes an audit event. The web application can call only `eisc_follow_up_read`, `_review`, `_report`,
`_receipt`, `_withdrawal` and `_attention`. A repeated save after a lost answer is one record.

## Upgrade

Apply migrations up to `20270115100000_PlanFollowUp`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M23_FOLLOW_UP_PASS` (`--follow-up-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
