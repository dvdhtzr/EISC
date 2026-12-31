# Case assignment administration

`/admin/assignments` lets an administrator grant and end the ten case
assignments that closing, evaluating, supervising and billing a case need. Before this page they could only be set
in the database.

| Scope | Who can hold it | Why it is needed |
| --- | --- | --- |
| `plans` | the case's assigned coordinator | read the plan and [enter the signed one](M21_FAMILY_PLAN.md) (added by M21) |
| `transition` | the case's assigned coordinator | record the plan and notification, close the case |
| `staffing` | the case's assigned coordinator | close first-visit tasks |
| `documents_review` | an independent supervisor | verify the evidence |
| `consents` | the case's assigned coordinator | read and [enter consents, refusals and withdrawals](M21_CONSENT.md) (added by M21) |
| `consents` | an independent supervisor | together with `documents_review`: approve an [entered consent](M21_CONSENT.md), and [verify service-start dates](M19_DECISION_MAKERS.md), which may reveal consent (added by M19) |
| `consents` | an evaluator who is not the coordinator's own person | together with `evaluation`: file and read the consent documents of the [evaluation packet](M22_EVALUATION_PACKET.md) (added by M22). The supervisor who decides on them needs it too |
| `coordination_assignment` | an independent supervisor | see the case in the supervision queue, [cover or reassign it](M13_SUPERVISION_SLICE.md) (added by M13) |
| `evaluation` | an evaluator who is not the coordinator's own person | see the case in the evaluation queue and work on its evaluation (added after M16) |
| `billing` | a biller who is not the coordinator's own person | [calculate and record the case's claims](M14_BILLING_SLICE.md) (added by M14) |
| `billing_review` | an independent supervisor | [confirm activity, approve claims and payments](M14_BILLING_SLICE.md) (added by M14) |
| `audit_export` | an independent supervisor | [prepare, open and download reviewer exports](M18_REVIEWER_EXPORT.md) (added by M18) |

## Rules

- Only a current `admin` account can use the page, and it opens one case at a
  time by exact ID. It shows account IDs and assignments, not the child's name
  or records.
- Administrators cannot grant access to themselves, or on a case that they
  coordinate, even through a second account of the same person.
- A reviewer cannot be the coordinator's own person or hold a coordinator
  assignment on the case.
- Granting needs an open case, except for `audit_export`, because reviews often come
  after a case is closed. An assignment lasts until it is ended.
- No other scope or role can be granted or ended here.
- Every read, grant and end is in the audit history. The administrator is
  recorded as the approver.

Ending `documents_review` has a side effect: evidence that supervisor verified
stops counting for tasks and closing until they are assigned again.

Several evaluators can hold `evaluation` on one case. Ending it for a member of a
reviewed evaluation team means the team needs a new review, even if the same person is
assigned again. The team review also accepts only people whose identity is verified,
and accounts created in the browser are not until an administrator
[records an identity check](M10_ACCOUNT_ADMINISTRATION.md#verifying-an-evaluators-identity).

## Security

The web application's database role still cannot write or change assignments
directly beyond referral admission. It can only run three functions
(`eisc_case_access_read`, `_grant` and `_end`), which check these rules
themselves. This page cannot create evidence. A supervisor verifies it on the
[Evidence page](M19_EVIDENCE.md) or with the separate offline reviewer login.

Requests: `GET` and `POST /api/admin/cases/{id}/assignments`, and
`POST /api/admin/cases/{id}/assignments/{assignmentId}/end`. They use the same
`/api/admin` prefix as the planned M10 account pages. This page does not create
accounts or change roles.

## Upgrade

Apply migrations up to `20270109100000_PacketEntry`, then rerun
`deploy/sql/provision-runtime-role.sql`.

Acceptance: `M5_CASE_ACCESS_ADMINISTRATION_PASS` (`--referral-clock-only`) and
`M5_CASE_ACCESS_BROWSER_BOUNDARY_PASS` (full suite).
