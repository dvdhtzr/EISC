# Documents and document requests

`/cases/<case ID>/documents` is where a coordinator files documents and asks for missing ones,
and where a supervisor decides what each document really is. This is the second of four parts
of M19 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md).

## Who can use it

| Person | Can do |
| --- | --- |
| The assigned coordinator of the case | Read, file, request |
| A supervisor with **Evidence review** on the case | Read, file, request, decide |

Coordinators reach the page from the case, supervisors from **Document review** in their queue.
A supervisor cannot decide on a document they filed or on a case they coordinate. EISC compares
people, not accounts. A closed case can be read and not changed.

## Filing

A document is a PDF, PNG or JPEG of up to 16 MB. The file itself decides its type, not its name.
The person who files it says what they think it is. That has no effect until the review.

If the answer to an upload is lost, the same file can be sent again. EISC recognizes it by its
SHA-256 fingerprint and stores it once. The same file cannot be filed twice on one case as
different things.

## Deciding

1. The supervisor opens the original. EISC checks the stored file against its fingerprint,
   records the opening and downloads the file. A changed file is not served.
2. They select what it is, or that it is not usable, and write what they checked.

The database refuses the decision if this supervisor has not opened the original since the last
decision. It also refuses if the case, its coordinator or the document changed after the page was
loaded. A decision can be corrected with a newer one. Every version stays.

## Requests

A request has four separate steps: requested, sent, returned and verified. The first three are
recorded with a date. Filing an answer also records the return, on the day it was received.

Only a verified document of the requested kind completes a request. So:

- a form that was sent and never came back stays **Sent, not returned** (EI-02)
- a letter that was filed as a progress report leaves the request open (EI-15)
- a correction that rejects the document opens the request again.

A request made by mistake can be withdrawn with a reason, until a document is filed for it.

## What it does not do

- It does not send anything. **Record as sent** records what a person did.
- Verifying a document says what it is, not what it proves. A supervisor decides that on the
  [Evidence page](M19_EVIDENCE.md), for stages, intake, signed notes, staffing reports and
  [decision-makers](M19_DECISION_MAKERS.md). A signed plan is
  [entered from its document](M21_FAMILY_PLAN.md), and so is a [consent](M21_CONSENT.md). The documents
  of the evaluation packet are filed on [their own page](M22_EVALUATION_PACKET.md).
- Files are not scanned for viruses.

## Records and security

The tables `case_document_upload`, `document_opening`, `document_review`, `document_request` and
`document_request_step` cannot be changed or emptied, and the web service cannot read or write
them. It runs seven functions that check the account, the assignment and the person. Filing,
openings, decisions and request steps are in the audit history. All five tables are in the
reviewer export.

`POST /api/workspace/cases/<case ID>/documents` is the only address that accepts a form. It keeps
the origin, session and CSRF checks of the others, and checks the case access before it reads the
file. The file is held in memory, never in a temporary folder.

Originals are in the folder that `Blobs:RootPath` names, which holds the exports too. Without it
the page works, but nothing can be filed or opened.

## Upgrade

Apply migrations up to `20261230200000_CaseDocuments`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both. Rebuild the web
app too.

Acceptance: `M19_DOCUMENTS_PASS` (`--documents-only`, also part of the native matrix) and one
step of the [browser walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).

In Demo Mode one person has every role and coordinates the demo case. They can file and request,
but not decide.
