# Local account provisioning

M5 operator-side credential provisioning is explicitly
separate from the ordinary application runtime.

## Trust boundary

The operator must have authorized offline PostgreSQL
superuser access to the installed local agency database.

The standard eisc_runtime login cannot provision accounts.
No browser route calls this provisioning operation.
Administrators manage later accounts through restricted
database functions; see M10_ACCOUNT_ADMINISTRATION.md.

Before provisioning:

- Verify the intended database and configured agency.
- Use a private interactive terminal.
- Disable terminal transcription and screen recording.
- Prepare a protected 32-byte cryptographic key file
  outside source control and outside the database.
- Restrict access to the designated operator and the
  approved application key-delivery mechanism.
- Back up the key securely, separately from the database.

On Windows, the operator must secure the key file and its
parent directory with appropriate NTFS ACLs.

On Linux, the provisioning command rejects group or other
permissions on the supplied key file.

The deployment key-delivery and rotation procedure remains
part of the following M5 authentication integration batch.

## Command

The application supports an explicit offline command:

    dotnet EI.Api.dll --provision-local-account

For a development checkout:

    dotnet run --project src/EI.Api -- --provision-local-account

Do not invoke this command with stdout redirected or
through an unattended deployment transcript.

The command interactively collects:

- Create or enroll mode.
- Agency, account ID and username.
- Explicit role for new accounts.
- Local database connection information.
- Private authentication key file path.
- New account password and confirmation.

It generates a random TOTP secret and requires the operator
to verify enrollment using a current authenticator code.

Creation cannot overwrite an existing account.

Enrollment requires an exact existing account ID and
username. It intentionally activates that account while
preserving existing roles, person identity and assignments.

No shared default password or TOTP secret exists.

## Authorization

Creating an administrator grants the admin role only.

Creating a coordinator, evaluator, supervisor, biller or
privacy lead does not create clinical assignments.

A role without an appropriate assignment or approved
operation policy is insufficient for clinical access.

The privacy_lead identifier is reserved for explicit
privacy policies; provisioning does not implement or grant
a general privacy-record access capability.

Staff person records created here remain unverified.
Clinical identity verification is a separate operation.

## Lifecycle

Changes to password credentials, TOTP credentials,
disabled status, roles, username or person association
permanently revoke sessions and consume outstanding
authentication challenges.

Re-enabling an account cannot revive earlier sessions.

Provisioning and credential enrollment are audited.

Because the existing audit schema requires an account
foreign key, offline provisioning records identify the
affected account as actor_id, the operator database
principal as created_by, and the separate
operator_provisioning purpose. They do not claim that
the affected account authenticated the operation.

The TOTP replay counter remains monotonic across account
lifecycle changes.

Normal authentication throttles are not reset by
credential enrollment.

No production account is created by milestone tests.
All test accounts exist only in disposable databases.

## Remaining deployment work

Before browser authentication is enabled:

- Configure externally managed key delivery to the host.
- Complete key rotation and recovery procedures.
- Integrate secure cookies and same-origin CSRF validation.
- Integrate trusted browser execution contexts.
- Complete explicit role and assignment policies.
- Qualify the complete browser security boundary.

This document describes implemented operator behavior,
not production deployment acceptance.
