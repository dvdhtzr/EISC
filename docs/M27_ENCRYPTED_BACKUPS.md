# Encrypted backups and the disk check

Backups are encrypted with a key file kept apart from them, and the runtime status reports whether the disks that
hold EISC data are encrypted. This is the fifth part of M27 in the [design gap closure plan](DESIGN_GAP_CLOSURE_PLAN.md),
from design page 17 (Security architecture) and decision 3 of the plan.

## The key

Create the key once, on the server computer, outside the backup folder:

```powershell
.\deploy\windows-native\New-EiscBackupKey.ps1 -Path D:\eisc-key\backup.key
```

- Only the Windows account that created it can read the file. It is never overwritten.
- Give a second copy to another person, on removable media kept elsewhere. **A lost key means a lost backup**, and a
  new key cannot read old backups.
- Name it with `-KeyPath` on each script, or set `EISC_BACKUP_KEY` to its path for the account that runs them.
- A key inside the backup folder is refused.

## What is encrypted

`Backup-EiscRuntime.ps1` encrypts the database dump, every blob file and the disposal register. The dump goes straight
from `pg_dump` into the encrypted file, so it is never on disk in plain text. `backup.json` records the key id, the
last migration and the checksum of the encrypted dump; it holds no record content.

Each file is AES-256 in CBC mode, authenticated with HMAC-SHA256 over its header and ciphertext. Both keys come from
the one key in the key file. Without a key, a backup is refused, except for a demo database, which holds invented
data only; a demo backup without a key is written in plain files with a warning.

`Update-EiscDatabase.ps1`, `Reset-EiscDemoDatabase.ps1` and `Restore-EiscRuntime.ps1` back up first, with the same key.

## Restoring

`Restore-EiscRuntime.ps1` needs the key of the backup. Before it changes anything it checks every file of the backup
against that key. A restore without the key, with another key, or from a backup with one changed byte is refused, and
the database is left as it was. The dump goes from the encrypted file straight into `pg_restore`. Older, unencrypted
backups still restore.

## The disk check

`Get-EiscRuntimeStatus.ps1` reports, for the drives of the blobs, the backups and (with `-DataDirectory`) the
PostgreSQL data folder, whether BitLocker protection is on. It needs no administrator rights. `not_available` means
the drive cannot use BitLocker, as on Windows Home. Full disk encryption needs Windows Pro or Server. It also reports
whether a backup key is set and readable.

## Checks

- `tests\data\Test-EiscBackupEncryption.ps1`, run by local CI, needs no database. It checks round trips across block
  sizes, that no plain text shows in an encrypted file, wrong keys, a changed byte anywhere, the key file's access,
  where the key may live and the disk check.
- The browser walkthrough encrypts every backup it takes. It checks that the early backup is encrypted throughout,
  that restores without the key, with another key and from a changed copy are refused without touching the database,
  and that the restore with the key works (`M27_ENCRYPTED_BACKUP_REFUSED_PASS`, `M27_ENCRYPTED_BACKUP_RESTORE_PASS`).
