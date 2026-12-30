# Staffing evidence and decision-makers

Two more parts of `/cases/<case ID>/evidence`. A supervisor verifies what the coordinator reported
about the start of a service, and records who may decide for the child. This is the last of four
parts of M19 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md). The page itself is
described in [Evidence for stages, intake and signed notes](M19_EVIDENCE.md).

## Staffing reports

| Evidence | Assignment |
| --- | --- |
| Reported start or resumption of the service | Evidence review |
| Dates of the parent signature and written consent | Evidence review and Consent evidence |
| Projected start date, and a later one with its reason | Evidence review and Consent evidence |
| Device or ordinary service | Evidence review and Consent evidence |

The dates may reveal consent. Without **Consent evidence** the page says that they are hidden and
which assignment is missing. Administrators can now grant it on
[Case assignments](M5_CASE_ACCESS_ADMINISTRATION.md). A supervisor is not offered a report that
they wrote themselves, also not under another account.

The rules and the meaning of a decision have not changed. See
[independent staffing evidence review](M5_STAFFING_EVIDENCE_REVIEW.md).

## Decision-makers

A decision covers one person, one service and one purpose. It records the relationship to the
child, whether the person may decide, the first and last day, the document and what was checked.
Days are those of the agency's time zone, and the last day still counts.

| Shown | Can this person sign a new consent for that service and purpose? |
| --- | --- |
| May decide | Yes |
| No decision yet, Not yet, Ended, On hold, Withdrawn | No |
| Needs a new decision | No. The supervisor who decided no longer reviews the case, or the original was replaced |

The database refuses any other consent. This always applies to a case that was admitted through
EISC. The prepared demo case has no admission, so there the rule starts with the first decision,
and the page says so.

A later decision does not change a consent that was already recorded. If the authority behind it
ends or is withdrawn, that consent shows that it needs review.

### Naming a person from a document

Before, a review could start only when a signed consent of that person was already on file, which
blocked new cases. Now a verified document that names the person is also enough, for example a
court letter.

1. The supervisor opens the verified original and enters the full name as the document shows it.
2. EISC compares it with the verified people it knows, ignoring capitals and extra spaces. It does
   not show a list of people. If several share the name, the person ID is needed too.
3. The person now appears under Decision-makers. This gives no authority.

To record that a person may decide, the document must be verified and name that person. A hold or a
withdrawal can use any document of another person that the supervisor opened. If the document is
rejected later, it no longer names anyone.

People cannot be added on this page. They come from the intake screen, which is milestone M20.

## Offline commands

`staffing-review` and `decision-authority-review` work as before and use the same database
functions as the page. `decision-authority-review` also accepts a person whom a verified document
names. Naming a person is possible only in the browser.

## Records and security

- Decisions are stored in `staffing_report_review` and `decision_authority_review`, as before.
  `browser_evidence_review` adds the document that was used.
- `document_person` records who was named, from which document and by whom. It cannot be changed or
  emptied, and the web service cannot read or write it directly.
- All of them are in the reviewer export. Opening a review, naming a person and deciding are in the
  audit history.
- The check that compares a consent with its verified document compared times as text, in the time
  zone of the database server. A server that is not set to UTC, such as a Windows server in New
  York, refused valid documents. It now always compares in UTC.

## Upgrade

Apply migrations up to `20261231200000_BrowserDecisionMakers`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. Rebuild the web app
too.

Acceptance: `M19_DECISION_MAKERS_PASS` (`--evidence-only`, also part of the native matrix) and two
steps of the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
