# Demo, test and live installations

Each database records what it is for. EISC refuses to start when that does not match
the way it was started. AI remains off.

## Database profiles

| Profile | Set by | Opened by |
| --- | --- | --- |
| `demo` | Automatically, from the name `eisc_demo` or `eisc_demo_*` | Demo Mode only |
| `test` | Automatically for `eisc_accept_*`, or by an operator | Any start with synthetic or unclassified data, and Demo Mode for acceptance |
| `live` | An operator | Normal sign-in with `-DataMode live` only |
| unclassified | No label yet, such as an existing `eisc` | Normal sign-in, but not with `-DataMode live` |

The label is a row in the database, so it stays with the database through a rename,
backup or restore. It cannot be changed or removed. A database that holds the synthetic
seed cannot become live, and the seed cannot be loaded into a live database.

To label an ordinary database:

```powershell
.\deploy\windows-native\Set-EiscDatabaseProfile.ps1 -AdminPassword $adminPassword -Database eisc -DatabaseProfile test -Confirmation 'LABEL eisc test'
```

`Get-EiscDatabaseStatus.ps1` shows the profile. Reset and blob cleanup also refuse a
database labelled live, whatever its name is.

## Refused configurations

In addition to the Demo Mode rules in the
[native runtime guide](../deploy/windows-native/README.md), the API does not start with:

- a missing database, or one without this milestone's migration;
- an unknown `BrowserAuth:DataMode`;
- live data outside the Production environment, which would show error details;
- extra `Kestrel:Endpoints`, which would skip the certificate rules;
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, which would let a client claim that its
  request used HTTPS or came from another host.

If PostgreSQL is not running yet, the API starts but answers `database_unavailable`. It
checks the profile once PostgreSQL answers, and stops if the profile is wrong. Since
[M16](M16_INTERACTIVE_ACCEPTANCE.md) it gives the same answer when PostgreSQL stops later.

## Demo Mode in the browser

Every page has a yellow **DEMO MODE** bar, including sign-in, and the tab title starts
with DEMO. The demo no longer creates certificates. Earlier versions left certificates
named `CN=EISC demo browser` in the personal store of the Windows user, which are unused
and can be deleted.

## Limits

- The worker has no data mode, so it does not check the profile. `Start-EiscDemo.ps1`
  starts it only on a demo database.
- `Start-EiscApi.ps1 -Database <name>` now keeps files in `data\blobs-<name>`, where
  backup and status already looked. The folder for `eisc` is unchanged. Move files that
  another database stored in `data\blobs` earlier.

## Upgrade

Apply migration `20261229230000_DatabaseProfile`, then rerun
`deploy/sql/provision-runtime-role.sql`. `Update-EiscDatabase.ps1` does both, and
`Initialize-EiscDemoDatabase.ps1` does it for the demo. Until then the API does not start.

## Acceptance

`--installation-only`, also part of the native matrix and the full suite:

- `M15_PROFILE_LABEL_PASS`: the label is permanent and closed to the application.
- `M15_PROFILE_STARTUP_PASS`: each mode starts only on its own kind of database.
- `M15_ROUTE_AUTHORIZATION_PASS`: every mapped route is asked without sign-in and as each
  of the six roles. New routes are included automatically. `--demo-mode-only` repeats the
  first part after signing out of Demo Mode.

`Invoke-DemoLifecycleAcceptance.ps1` adds `M15_DATABASE_PROFILE_PASS` for the scripts.
