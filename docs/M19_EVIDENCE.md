# Evidence for stages, intake and signed notes

`/cases/<case ID>/evidence` is where a supervisor decides whether a filed document proves what a
case needs. Until now this took separate commands on the server. This is the third of four parts
of M19 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md).

## What it covers

| Evidence | What it allows |
| --- | --- |
| First contact, first appointment, evaluation packet, day 45 meeting | The coordinator closes the intake task with their record |
| The same, after the record was corrected | The closed task keeps its proof |
| First visit of a service, with its start and end | The coordinator closes the first-visit task |
| Signed health form | The coordinator closes the health-evidence task |
| Written opt-out from the preschool notification | The case can close without the notification |
| Preschool notification | The coordinator records it |
| Approval to close the case | The coordinator closes the case |
| Signature on a contact note | The note shows as signed outside EISC |

The page also covers [staffing reports and decision-makers](M19_DECISION_MAKERS.md).

Verifying closes nothing. The coordinator does that afterwards, under the same rules as before.

## Who can use it

A supervisor with **Evidence review** on the case who does not coordinate it. They cannot use a
document that they filed or verify the signature on a note that they wrote. EISC compares people,
not accounts. Coordinators have no access to this page. A closed case cannot be changed.

## Deciding

1. The supervisor first decides on the [Documents page](M19_DOCUMENTS.md) what the document is.
2. On the Evidence page they open the review. It shows the facts that EISC holds.
3. They choose the document, compare it with the facts, enter when it happened and what they
   checked, and record the decision.

The database refuses the decision when

- this account never opened the original
- the document is not verified, or a health form is needed and it is something else
- the case, the note or the document changed after the review was opened
- the time is in the future, before the referral, or not possible for a visit
- the same document was already rejected for this.

An unverified document can only be rejected. If the answer to a save is lost, the same decision
can be sent again. It is stored once.

### Signed notes

The page shows the fingerprint of the exact note. The supervisor copies the fingerprint from the
receipt of the signing system, and EISC compares the two. They also confirm the signer and enter
the time and the number of the receipt. The system comes from an approved
[policy value](M19_POLICY_VALUES.md). EISC does not sign anything and does not check the signature
cryptographically.

## The offline commands

`stage-evidence-review`, `intake-milestone-review`, the reconciliation and the signing commands
work as before, with their own logins. Both ways in run the same database functions, named
`eisc_…_target` and `eisc_…_apply`. Only the check of who is asking differs. The migration takes the
rules from the existing functions and stops if it does not recognize them.

## Records and security

A decision is stored in the same tables as an offline one. `browser_evidence_review` adds which
document it was based on. It cannot be changed or emptied, the web service cannot read or write
it, and it is in the reviewer export. Opening a review and deciding are in the audit history.

## Upgrade

Apply migrations up to `20261231100000_BrowserEvidenceReview`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. Rebuild the web
app too.

Acceptance: `M19_EVIDENCE_PASS` (`--evidence-only`, also part of the native matrix) and one step
of the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).

In Demo Mode one person coordinates the demo case, so they cannot use this page.
