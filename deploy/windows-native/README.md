# Native Windows runtime

This directory contains the Windows-only deployment path. It does not invoke
Docker, WSL, Bash or Linux containers.

Run `Test-WindowsNativePrerequisites.ps1` before provisioning. It verifies the
.NET toolchain, native PostgreSQL client, checked-in migration and writable
content-addressed blob root.

WN4 lifecycle commands:

- `Start-EiscApi.ps1` runs the API in the foreground. Add `-BrowserKeyPath` to serve the browser workspace with normal sign-in; see [account administration](../../docs/M10_ACCOUNT_ADMINISTRATION.md).
- `Start-EiscWorker.ps1` starts the deterministic worker with PID/log capture.
- `Stop-EiscRuntime.ps1` stops a captured worker and any captured API process.
- `New-EiscBackupKey.ps1` creates the key that encrypts backups; keep it apart from them, with a second copy held by another person.
- `Backup-EiscRuntime.ps1` creates an encrypted PostgreSQL custom dump and blob backup; see [encrypted backups](../../docs/M27_ENCRYPTED_BACKUPS.md).
- `Restore-EiscRuntime.ps1` restores both with the backup key, requiring explicit confirmation.
- `Update-EiscDatabase.ps1`, `Reset-EiscDemoDatabase.ps1`, `Get-EiscDatabaseStatus.ps1` and `Clear-EiscOrphanBlobs.ps1` update, reset, check and clean a database; see [database lifecycle](../../docs/M11_DATABASE_LIFECYCLE.md).
- `Set-EiscDatabaseProfile.ps1` permanently labels an ordinary database as test or live; see [demo, test and live installations](../../docs/M15_INSTALLATION_SEPARATION.md).
- `Get-EiscRuntimeStatus.ps1` reports captured process state, blob-root presence, whether the data disks are encrypted, and whether a backup key is set.
- `Invoke-WindowsNativeQualification.ps1` verifies worker state and runtime database connectivity.
- `New-EiscRelease.ps1` creates an offline ZIP release with `manifest.json` and `SHA256SUMS`.
- `Install-EiscRelease.ps1`, `Update-EiscRelease.ps1`, and `Rollback-EiscRelease.ps1` provide offline lifecycle operations.
- `Start-EiscDemo.ps1` starts a local synthetic demo with the built browser workspace. It uses no certificates.

Demo Mode credentials are `demo` / `demo`; they are accepted only on the explicit loopback synthetic demo path and have no production meaning.

With `DemoMode=true` the API refuses to start unless all of these are set explicitly:
`Api:BindAddress=127.0.0.1`, a loopback HTTP `BrowserAuth:Origin`, and
`BrowserAuth:DataMode=synthetic`. Extra `Kestrel:Endpoints` are also refused, and the database must be labelled `demo`.
`Start-EiscDemo.ps1` already supplies these values. See
[demo, test and live installations](../../docs/M15_INSTALLATION_SEPARATION.md).

`Initialize-EiscPostgres.ps1` requires a native PostgreSQL installation and
uses its `psql.exe` to provision the runtime role and apply the checked-in
database migration. It intentionally does not install PostgreSQL or generate
passwords; installation and credential selection remain operator actions.

The release workflow is native PowerShell only. AI is hard-disabled and no model or network dependency is bundled.
