# Reviewer export

A supervisor can prepare the complete record of one case for an authorized reviewer,
check it in the browser and download it. This is the first of two parts. The indexed PDF
and the original documents are not in the packet yet, and every packet says so in its
list of gaps. AI stays off.

## Use it

1. An administrator grants **Reviewer export** to a supervisor on **Case assignments**.
   This also works for a closed case.
2. The supervisor opens the case under **Reviewer exports** in the supervision queue
   (`/cases/{id}/exports`), chooses a purpose and names the recipient.
3. **Open** shows the gaps and the records by section. **Download data file** and
   **Download manifest** save the two files.

EISC does not send anything. The supervisor hands the files over outside EISC.

The purposes are payer audit, program monitoring, internal review, parent inspection and
legal request. Before, every export was recorded as a parent inspection.

## The packet

- **Data file** (`records.jsonl`): one JSON object per line with `section`, `id` and
  `record`. It holds contacts, tasks, staffing entries, services, plans, documents (name
  and SHA-256), billing, assignments, the case's audit entries and more.
  `CaseExportSections` lists every section and its table.
- **Manifest** (`manifest.json`, contract `eisc.audit-export.v2`): purpose, recipient, who
  prepared it and when, the SHA-256 and size of the data file, the number of records in
  each section, the gaps, and a hash of the manifest itself.

Sign-in data and other cases are left out. A new database table must be added to
`CaseExportSections`, as exported or with the reason why not. Otherwise
`M18_EXPORT_COVERAGE_PASS` fails.

## Rules

- The database checks the supervisor's current `audit_export` assignment for every list,
  preparation, opening and download.
- Every opening and download is in the audit history, which the page shows as the release
  history. It is recorded before any content is returned.
- Both files are compared with their recorded hashes each time. A changed file is blocked.
- Repeating a request does not prepare a second export. Reusing it with another purpose
  or recipient is refused.
- Exports made before this change have no purpose or complete record. They stay listed,
  but cannot be opened. Prepare a new one.

`POST /exports/audit-packet` now needs `purpose` and `recipient` as well.

## Upgrade

Apply migrations up to `20261230120000_ReviewerExport`, then rerun
`deploy/sql/provision-runtime-role.sql`.

The blob check of the database scripts used to count saved exports as orphaned files, so
the orphan cleanup would have moved them aside. It now recognizes them.

## Acceptance

`M18_EXPORT_COVERAGE_PASS`, `M18_EXPORT_COMPLETE_PASS` and `M18_EXPORT_RELEASE_PASS`
(`--audit-export-only`), `M18_EXPORT_BROWSER_PASS` (`--demo-mode-only`), and the
[interactive walkthrough](M16_INTERACTIVE_ACCEPTANCE.md).
