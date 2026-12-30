# Reviewer export

A supervisor can prepare the complete record of one case for an authorized reviewer,
check it in the browser and download it. The packet has an indexed PDF, the original
documents, a data file, a list of gaps and a manifest of file hashes. AI stays off.

## Use it

1. An administrator grants **Reviewer export** to a supervisor on **Case assignments**.
   This also works for a closed case.
2. The supervisor opens the case under **Reviewer exports** in the supervision queue
   (`/cases/{id}/exports`), chooses a purpose and names the recipient.
3. **Open** shows the gaps and the records by section. **Download packet (ZIP)** saves
   everything. The PDF, the data file and the manifest can also be saved one by one.

EISC does not send anything. The supervisor hands the files over outside EISC.

The purposes are payer audit, program monitoring, internal review, parent inspection and
legal request. Before, every export was recorded as a parent inspection.

## The packet

- **PDF** (`index.pdf`): contents with page numbers, the gaps, the files with their hashes,
  and every record. For each billing line it lists the page of every revision, evidence,
  request and contact behind it. A value that names another record links to its page.
- **Original documents** (`originals/`): the stored files of the case, unchanged.
- **Data file** (`records.ndjson`): one JSON object per line with `section`, `id` and
  `record`. It holds contacts, tasks, staffing entries, services, plans, documents (name
  and SHA-256), billing, assignments, the case's audit entries and more.
  `CaseExportSections` lists every section and its table.
- **Manifest** (`manifest.json`, contract `eisc.audit-export.v3`): purpose, recipient, who
  prepared it and when, the SHA-256 and size of every file, the number of records in
  each section, the gaps, and a hash of the manifest itself.

Sign-in data and other cases are left out. A new database table must be added to
`CaseExportSections`, as exported or with the reason why not. Otherwise
`M18_EXPORT_COVERAGE_PASS` fails.

## Limits of the packet

- A document that is missing, damaged or over the limit is not enclosed, and the packet
  lists it as a gap. The limit is 16 MB for one file and 100 MB for all documents.
- The PDF leaves out empty fields and shows audit entries as one line each. The data file
  has every field.
- The PDF shows Latin, Greek and Cyrillic letters. Others, such as Chinese or Arabic, appear
  as `[?]`. The affected records are listed as a gap, and the data file has the letters.
- The PDF needs the Arial font, which Windows includes.

## Rules

- The database checks the supervisor's current `audit_export` assignment for every list,
  preparation, opening and download.
- Every opening and download is in the audit history, which the page shows as the release
  history. It is recorded before any content is returned.
- Every file is compared with its recorded hash each time. A changed file is blocked.
- Repeating a request does not prepare a second export. Reusing it with another purpose
  or recipient is refused.
- Exports made before the PDF was added still open, without a PDF or documents.
- Exports made before the reviewer export have no purpose or complete record. They stay listed,
  but cannot be opened. Prepare a new one.

`POST /exports/audit-packet` now needs `purpose` and `recipient` as well.

## Upgrade

Apply migrations up to `20261230140000_ReviewerExportPdf`, then rerun
`deploy/sql/provision-runtime-role.sql`.

The blob check of the database scripts used to count saved exports as orphaned files, so
the orphan cleanup would have moved them aside. It now recognizes them.

The PDF is drawn by [PDFsharp and MigraDoc](https://docs.pdfsharp.net/) 6.2.4 (MIT license),
the first PDF library in EISC. It works offline. Building needs NuGet access once to fetch it.

## Acceptance

`M18_EXPORT_COVERAGE_PASS`, `M18_EXPORT_COMPLETE_PASS` and `M18_EXPORT_RELEASE_PASS`
(`--audit-export-only`), `M18_EXPORT_BROWSER_PASS` (`--demo-mode-only`), and the
[interactive walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
