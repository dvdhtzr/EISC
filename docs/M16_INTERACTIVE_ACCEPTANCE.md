# Interactive acceptance

One script walks through EISC in a real browser as every kind of user. It creates its
own synthetic databases, removes them afterwards, and never opens `eisc` or `eisc_demo`.
AI remains off.

Requires the .NET SDK, Node.js, PostgreSQL and Microsoft Edge. Stop any EISC started
from this checkout first. The script sets the password of the shared `eisc_app` login to
the runtime password you enter, so enter the one you already use. From the repository root:

```powershell
$admin = [Net.NetworkCredential]::new('', (Read-Host 'PostgreSQL postgres password' -AsSecureString)).Password
$runtime = [Net.NetworkCredential]::new('', (Read-Host 'EISC runtime password' -AsSecureString)).Password
powershell -ExecutionPolicy Bypass -File tests\interactive\Invoke-InteractiveAcceptance.ps1 -AdminPassword $admin -RuntimePassword $runtime
```

It takes a few minutes and ends with `M16_INTERACTIVE_ACCEPTANCE_PASS` and the commit.
Screenshots, and the API log after a failure, are in `%LOCALAPPDATA%\EISC-Interactive`.

## What it covers

| Walkthrough | Checked |
| --- | --- |
| Sign-in | wrong password and code, then password and code by keyboard only, skip link |
| Administrator | create and reset accounts, verify an evaluator, grant and end case access (evaluation included), disable an account |
| Coordinator | queue, contact with a next action, completing it, service-start dates, first-visit task |
| Supervisor | temporary coverage, confirming a remittance, a reviewer export from grant to download |
| Evaluator | queue, evaluation page, pages they may not open |
| Biller | validate, release, submit, deliver, post payment, reconcile |
| Policy values | propose with a lost answer, approve as another person, refused to a coordinator |
| Emergency access | issue, read, revoke |
| Error states | refused outdated save, lost answer, request that never arrived, stopped service, stopped database, expired session |
| Refresh and restart | every page is reloaded, and the session survives a service restart |
| Demo Mode | all four queues, then backup, reset and restore, with the saved contact and the reviewer export gone and back |

People set up their own accounts from a temporary password and sign in over HTTPS with
authenticator codes. Only the first administrator is created outside the browser.

The run fails on:

- a browser console error, warning or script error that the current step did not announce.
  The one general exception is the 401 answer when the page asks whether anybody is
  signed in;
- a request to any other address than EISC itself;
- a WCAG 2.2 A or AA finding by axe-core, or a page wider than the screen, at 1280 and
  390 pixels.

## Fixed because of it

- Reloading the drafting availability page of a case gave "not found".
- When PostgreSQL stopped while EISC was running, every page gave a general error. It now
  says that the database cannot be reached.
- On small screens, long references made the temporary coverage page scroll sideways.
- Some links and small buttons were too small to hit, not recognisable as links, or had a
  different name for screen readers than on screen.

## Limits

- The stopped database is simulated by cutting the connection between EISC and PostgreSQL.
- The API asks every browser for an optional client certificate. On a PC that has a
  personal certificate, a hidden browser would wait forever at the window to choose one.
  The walkthrough therefore puts a local HTTPS relay in front of the API that does not
  ask. In everyday use, that window can appear before sign-in.
- The API is started directly, not through `Start-EiscApi.ps1` or `Start-EiscDemo.ps1`.
- Automated checks find only part of all accessibility problems. Nobody has tested EISC
  with a screen reader.
- Offline review commands, permanent reassignment, delegated reports, monthly monitoring
  and closing a case are covered by the database suites, not by this walkthrough. Their
  pages are opened and checked.
