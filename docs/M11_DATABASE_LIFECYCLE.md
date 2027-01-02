# Database lifecycle

These scripts in `deploy/windows-native` need the PostgreSQL administrator
password, so they run on the server computer and never in the browser. Add
`-PostgresBin` if PostgreSQL is not under `C:\Program Files\PostgreSQL`.

| Script | What it does | Works on |
| --- | --- | --- |
| `Get-EiscDatabaseStatus.ps1` | Reports missing migrations, the seed, the audit chain and blob consistency. Changes nothing. | any EISC database |
| `Update-EiscDatabase.ps1` | Backs up, applies the missing migrations, then the runtime grants. | any EISC database |
| `New-EiscBackupKey.ps1` | Creates the key that encrypts backups. Keep it apart from them. | |
| `Backup-EiscRuntime.ps1` | Saves the database, its blobs and a checksum, encrypted with the backup key. | any EISC database |
| `Restore-EiscRuntime.ps1` | Backs up, then replaces the database with a backup of it. | any EISC database |
| `Reset-EiscDemoDatabase.ps1` | Backs up, then rebuilds from migrations and reseeds DEMO-001. | `eisc_demo`, `eisc_demo_*` |
| `Clear-EiscOrphanBlobs.ps1` | Moves files the database does not record into the backup folder. | `eisc_demo`, `eisc_demo_*` |

```powershell
.\deploy\windows-native\Update-EiscDatabase.ps1 -AdminPassword $adminPassword
.\deploy\windows-native\Get-EiscDatabaseStatus.ps1 -AdminPassword $adminPassword

.\deploy\windows-native\Reset-EiscDemoDatabase.ps1 -AdminPassword $adminPassword -RuntimePassword $runtimePassword -Confirmation 'RESET eisc_demo'

.\deploy\windows-native\Restore-EiscRuntime.ps1 -AdminPassword $adminPassword -BackupPath <folder> -KeyPath <key file> -ConfirmDestructiveRestore
```

## Safety

- Reset refuses the ordinary `eisc` database, any database that does not hold
  the synthetic agency, and any confirmation that does not name the database.
- Update, restore and reset stop the captured API and worker first. Start them
  again afterwards.
- Reset and restore build the new database beside the old one. The old one is
  dropped only when the new one is complete.
- Restore checks the backup's checksum, and every encrypted file against the
  key, before changing anything. Blob files are added back and never removed.
- Backups are encrypted, and need the key to restore. A lost key means a lost
  backup. See [`M27_ENCRYPTED_BACKUPS.md`](M27_ENCRYPTED_BACKUPS.md).
- Backups carry the disposal register. A restore keeps every entry and lists
  the disposals that the restored database does not hold, so they are carried
  out again. See [`M27_DISPOSAL.md`](M27_DISPOSAL.md).
- Every action, including failures, is appended to
  `deploy/windows-native/backups/lifecycle-audit.jsonl` with the time and the
  Windows user. It is a file because a reset replaces the history inside the
  database.

Backups do not include the browser authentication key. Without that key nobody
can sign in to a restored database until accounts are enrolled again.

## Blob folders

`eisc` keeps using `data\blobs`. Each other database now has its own
`data\blobs-<database>`, so cleaning a demo can never remove a real file.
`Initialize-EiscDemoDatabase.ps1` puts the synthetic documents there, and also
updates an existing demo database.

## Acceptance

```powershell
.\tests\data\Invoke-DemoLifecycleAcceptance.ps1 -AdminPassword $adminPassword -RuntimePassword $runtimePassword
```

It creates and removes its own database and prints
`M11_SCRIPT_START_PASS`, `M11_DATABASE_LIFECYCLE_PASS` and
`M11_QUEUE_AFTER_RESET_PASS`.
