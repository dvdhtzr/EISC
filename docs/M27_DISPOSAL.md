# Carrying out a disposal, and the disposal register

A supervisor carries out the disposal of a closed case after an administrator has approved it (see
[amendment and destruction requests](M27_AMENDMENT_DISPOSAL.md)). This is the second half of the third part of M27
in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md), from page 17 of the design ("Records need a
lifecycle") and decision 2 of the plan. A disposal cannot be undone.

## Who

A supervisor with the case's reviewer export carries it out on the case's **Retention and holds** page. The person
who approved it may not. It needs the approval to stand: the case is still closed and no legal hold was placed since.

## What it removes, and what stays

In one transaction EISC:

- deletes every record of the case, with the records that depend on them, such as events, plans, consents,
  evaluations, visits, claims, requests and their reviews;
- deletes the document rows that only this case used;
- blanks the child's name and birth date (when the child has no other case) and the case's EI number;
- keeps, for every deleted record, its table, its key and the SHA-256 of its content;
- keeps the case row, the audit entries, the reviewer export receipts, the assignments, the legal holds, the
  destruction requests and the approval.

After the commit EISC removes the document files and the reviewer export files of the case. A file another case still
uses stays. If a record of another case uses a record of this case, the disposal is refused and nothing changes.

The audit chain still verifies afterwards. A reviewer export of the case afterwards holds the disposal and the hashes
of what was deleted.

## The register

Each disposal also goes into the disposal register, next to the blob folder
(`data\blobs-disposal-register.jsonl` by default). It holds the disposal id, the agency, the case id, the time and the
hashes of the removed files. It holds no names.

- **Backup** copies the register into the backup.
- **Restore** keeps every entry of the current register and adds those of the backup. After restoring it lists any
  disposal that the restored database does not hold, with a warning and `OUTSTANDING_DISPOSALS=<n>`.
- **Get-EiscDatabaseStatus.ps1** shows the same list as `outstandingDisposals`. A file of a disposal that is back
  shows under `blobs.disposedPresent`.
- The **Disposals** page shows the outstanding cases to the administrator.

Carry an outstanding disposal out again: approve it, then have a supervisor carry it out, before the records are used.

## Upgrade

Apply migrations up to `20270204100000_DisposalCarryOut`, then run `deploy/sql/provision-runtime-role.sql`.
`Update-EiscDatabase.ps1` does both. Rebuild the web app too.

Acceptance:

- `M27_DISPOSAL_CARRY_OUT_PASS` (`--disposal-carry-out-only`, also part of the native matrix);
- `M27_DISPOSAL_RESTORE_PASS` in the interactive walkthrough, which also carries out a disposal in the browser.
