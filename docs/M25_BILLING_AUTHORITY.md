# Who can bill

`/billing-authority` holds who may bill for the agency. It is the first of five parts of M25, billing foundations,
in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), and follows page 12 of the design.

## What is recorded

An administrator records four kinds of facts, each with a first day, an optional last day, a reference and whether
it is invented for testing or approved by the agency:

| Record | What it says |
| --- | --- |
| Billing entity | The name and provider number of the entity that bills. One at a time |
| Provider agreement | The agreement under which the agency may bill |
| Enrollment for a payer route | The enrollment for Medicaid, or for municipal escrow. Both go through the fiscal agent |
| Coordinator enrollment | That a coordinator may be named as the person who delivered the service |

A login alone gives no right to bill. Records are never changed. To stop one, the administrator records its end,
which gives its last day. A record can be ended once, and only within its own period. Supervisors can read the page.

## The payer route

The route of a billing line comes from the child's insurance on the family page, on the day of service. Medicaid
coverage takes the Medicaid route. Any other recorded coverage, including none or declined, takes the municipal
escrow route. When no insurance was recorded for that day, the route is unknown.

## Holds

When a line is validated, released or submitted, EISC checks the day of service and holds the line when:

| Hold | Who must act |
| --- | --- |
| `billing_entity_required`, `billing_agreement_required` | An administrator, under Who can bill |
| `billing_enrollment_required` (none for the line's route) | An administrator, under Who can bill |
| `payer_route_unknown` | The coordinator, who records the child's insurance |
| `rendering_enrollment_required` | An administrator, who enrolls the coordinator who did the work |

The people are the authors of the activities that count, or would count once a supervisor confirms them. Excluded
work and verified duplicates do not count. The line page shows the route, the entity, the agreement, the enrollment
and each person, and says what is missing and who must act.

When a line is submitted, EISC stores the entity, route and people it was submitted with, and the line shows them.
A later record does not change what was submitted.

Lines already submitted keep their state. The holds apply the next time a line is validated, released or submitted.

## Records and security

`billing_authority` and `billing_submission_authority` keep their history and are closed to the web application's
database login. The web application can call `eisc_billing_authority_list`, `eisc_billing_authority_record`,
`eisc_billing_line_authority` and `eisc_billing_submission_authority`. Only an administrator records, and each record
writes an audit event. A repeated save is stored once.

A reviewer export of a case holds the records in force on any billed day of the case, every end, and what each of
its lines was submitted with.

The demo data and the test seed hold invented records for Agency A, the insurance of DEMO-001 (Medicaid) and of
DEMO-002 (a commercial plan, so municipal escrow), and enrollments for the demo coordinators.

## Upgrade

Apply migrations up to `20270122100000_BillingAuthority`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

**Before billing again**, an administrator must record the billing entity, the agreement, the enrollments and each
coordinator's enrollment, and the children's insurance must be on record. Until then every new validation holds the
line.

Acceptance: `M25_BILLING_AUTHORITY_PASS` (`--billing-authority-only`, also part of the native matrix) and one step of
the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
