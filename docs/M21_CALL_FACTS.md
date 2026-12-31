# Facts before a call

The case workspace, `/cases/<case ID>/coordinator`, has a table **Before you call**. It shows what EISC knows
and who verified it, and when. It is the last of four parts of M21 in the
[design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md).

## What it shows

| Fact | Where it comes from | Verified when |
| --- | --- | --- |
| Plan | The latest [family plan](M21_FAMILY_PLAN.md), or an entry that waits | A supervisor approved it against the original |
| Start of each service | The [first visit](M19_EVIDENCE.md), or a reported start | A supervisor other than the coordinator verified the visit |
| Last concern | The monthly conversations, with the number of other open ones | Never, it is what the family said |
| Open requests | Document requests that are not complete | Never, until the document is verified and the request closes |
| Consent | The [answers of the family](M21_CONSENT.md) for each service and purpose | The approved form still counts today |
| Last promise | The latest agreed follow-up or next monthly contact, with its due date | Never, it is what the coordinator recorded |

## Three kinds of proof

- **Verified by**: a supervisor checked it against a document.
- **Not verified. Reported by**: somebody recorded it. This includes plans and visits that were loaded into EISC
  without a check there, as in the demo case.
- **Check again before you rely on it**: it was verified or reported, and then the source was corrected, the
  document was rejected, or the authority of the person who signed ended.

## Rules

- **A report never shows as verified.** When EISC finds no decision by a supervisor, the fact is a report.
- **The table decides nothing.** The first-visit task closes only on verified delivery, as before. A verified
  visit shows here before the coordinator closes the task.
- **A refusal or withdrawal counts at once**, although nobody verifies it. The table says so and lists them
  before the consents that count. EISC does not stop staff from planning a video visit after a refusal.
- **An early offer is not shown.** It is no plan and no start.

## Who sees it

The coordinator of the case. Each group needs the same access as its records: **Family plan** for the plan,
**Staffing** for starts, concerns and the next monthly contact, and **Consent** for the family's answers. Without
it, the table names the missing access and shows nothing else. Temporary coverage does not include the table.

## Records and security

The table stores nothing new, so the reviewer export has no new section. `eisc_call_facts` reads the existing
records and checks the access itself. The facts are part of the workspace answer, whose reading is in the
audit history.

## Upgrade

Apply migrations up to `20270108100000_CallFacts`, then rerun `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance: `M21_FACTS_PASS` (`--facts-only`, also part of the native matrix) and one step of the
[browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
