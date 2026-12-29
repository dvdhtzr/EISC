# Account administration

`/admin/accounts` lets an administrator manage the people who can sign in, and
shows the administrative history. It is not available in Demo Mode, which has
one fixed coordinator.

## First administrator

Create the first administrator with the offline command in
[LOCAL_ACCOUNT_PROVISIONING.md](LOCAL_ACCOUNT_PROVISIONING.md). The browser
cannot do it. The offline command also recovers an administrator who is locked
out.

On Windows, from the repository root, after preparing the database and building
the web workspace:

```powershell
# Once: create the key file, keep it outside the repository and back it up.
$keyPath = "$env:LOCALAPPDATA\EISC\browser.key"
New-Item -ItemType Directory -Force (Split-Path $keyPath) | Out-Null
if (Test-Path $keyPath) { throw 'The key file already exists. Do not replace it.' }
$bytes = New-Object byte[] 32
$random = [Security.Cryptography.RandomNumberGenerator]::Create()
$random.GetBytes($bytes)
[IO.File]::WriteAllBytes($keyPath, $bytes)

# Once: create the first administrator. It asks for the agency ID (EISC-LOCAL
# unless you chose another), the database, and the key path above.
dotnet run --project src\EI.Api --no-launch-profile -- --provision-local-account

# Each time: start the workspace, then open https://localhost:8443/queue
.\deploy\windows-native\Start-EiscApi.ps1 -RuntimePassword $runtimePassword -BrowserKeyPath $keyPath -DataMode synthetic
```

The local certificate is self-signed, so the browser shows a warning first.

## Creating or resetting an account

1. The administrator enters an account ID, username, role and a temporary
   password, and gives the temporary password to the person privately.
2. The person chooses **Set up a new or reset account** on the sign-in page.
   They enter the temporary password, add the key shown to their authenticator
   app, and choose their own password.
3. The account becomes active and they sign in normally.

A temporary password works for 24 hours, only for setup, and cannot be kept.
The administrator never sees the person's password or authenticator key. The
key is shown once, to the person who is enrolling, as the offline command does.
Neither is logged.

A reset stops the old password, authenticator and sessions at once.

## Verifying an evaluator's identity

Reviewed evaluation teams accept only evaluators whose identity is verified. New
accounts are not. After checking who the person is, an administrator chooses
**Verify identity** on the evaluator's row and describes what they checked. It says
nothing about a licence or credentials, which the team review covers.

EISC keeps the description, the administrator and the time permanently. A mistake is
corrected with **Withdraw verification**. A team review that includes the person then
stops counting until they are verified again. The same administrator who created an
account can verify it, but nobody can verify themselves.

## Rules

- Accounts always belong to the agency this installation is configured for.
- Each account has one role: administrator, coordinator, evaluator, supervisor,
  biller or privacy lead. A role does not grant access to any case.
- A role cannot change while the account has current case assignments or
  coordinates an open case.
- Disabling signs the person out and cancels an unfinished setup. It is allowed
  while they coordinate open cases, and the page shows how many.
- Administrators cannot change their own account, so at least one active
  administrator always remains. Workflow identities cannot be changed here.
- Any lifecycle change also ends temporary coverage and emergency grants that
  involve the account, as before.
- Every change is audited. The history lists account, case assignment and
  emergency grant changes, and leaves out ordinary sign-ins.

## Security

The web application's database role still cannot write accounts. It can run
nine functions that check the administrator, or the open setup, themselves.
Setup uses the same attempt limits as sign-in.

## Upgrade

Apply migrations up to `20261230110000_EvaluatorIdentityVerification`, then rerun
`deploy/sql/provision-runtime-role.sql`.

Acceptance: `M10_ACCOUNT_ADMINISTRATION_PASS` (`--account-administration-only`,
also part of the native matrix and the full suite).
