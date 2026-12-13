# Local HTTPS browser authentication

Browser authentication is opt-in. Configure:

- BrowserAuth:Enabled=true
- BrowserAuth:Origin: exact HTTPS origin
- BrowserAuth:KeyPath: protected absolute 32-byte key file

The optional deploy/docker-compose.browser.yml override
preserves internal-only networking and loopback publishing.

Set EISC_BROWSER_ORIGIN and EISC_BROWSER_KEY_FILE before
using that override. The key is mounted read-only.
Restrict access to the designated application identity.

## Client contract

All browser API requests require X-EISC-Request: browser.
Mutations require an exact matching Origin and JSON content.

POST /api/auth/password accepts username and password.
Success returns challengeToken.

POST /api/auth/mfa accepts challengeToken and code.
Success establishes Secure, HttpOnly, SameSite=Strict
session and CSRF cookies and returns csrfToken.

GET /api/auth/session returns current actorId, agencyId,
roles, csrfToken and aiEnabled.

POST /api/auth/logout requires X-EISC-CSRF and a JSON body.

Keep the CSRF token only in application memory.
Never persist credentials or tokens in browser storage.

## Authorization

BrowserCallContextAuthenticator derives trusted identity
from persisted sessions and current account roles.
The host selects the operation purpose.

Existing certificate-only business routes remain separate.
Mixed authentication credentials are rejected.
No browser clinical or financial routes are enabled yet.

## Remaining deployment obligations

Protected key installation, offline key rotation with
account re-enrollment, session retention maintenance,
interactive provisioning, actual browser walkthrough,
LAN configuration and full certificate regression remain
required. Never replace a running installation's key.

AI remains OFF.
