# Native Windows runtime

This directory contains the Windows-only deployment path. It does not invoke
Docker, WSL, Bash or Linux containers.

Run `Test-WindowsNativePrerequisites.ps1` before provisioning. It verifies the
.NET toolchain, native PostgreSQL client, checked-in migration and writable
content-addressed blob root.

`Initialize-EiscPostgres.ps1` requires a native PostgreSQL installation and
uses its `psql.exe` to provision the runtime role and apply the checked-in
database migration. It intentionally does not install PostgreSQL or generate
passwords; installation and credential selection remain operator actions.
