# M5 - Coordinated React product implementation

## Baseline and authority

Accepted main:
a2b0a70c4c1f777486cd1c29cf7fd06048c58783

Authorized branch: claude/m5-ui

Final accepted M4 CI: 49106883369.

M0-M4 are formally accepted and closed.

The local M5 baseline checkpoint passed with 22 required
source files and 200 tracked files inventoried.

The specification, approved roadmap and retained M4
compliance review remain authoritative.

The original M5.1-M5.5 work packages remain authoritative
for the implementation and evidence already produced.

The complete original 28-page product brief was recovered
and reviewed on 2026-12-14.

The user subsequently approved an expanded M5 scope to
complete the original deterministic operational workflows
before beginning M6.

The coordinated remaining work is defined in
M5_DETERMINISTIC_COMPLETION_PLAN.md.

The original acceptance criteria, interactive demonstration,
security boundaries and regression requirements remain
mandatory. No acceptance criterion has been waived.

The previously qualified source tree is retained as the
regression baseline, not as final acceptance of the
expanded milestone.

## Product objectives

Create a cohesive, responsive operational application
for coordinators, evaluators, supervisors and billers.

The interface must answer:

1. What is happening?
2. What needs my attention?
3. What can I do next?

Keep implementation machinery out of the primary user
experience. Prefer a unified workspace with consistent
navigation, meaningful priorities and contextual actions.

Design language:

- Calm, professional, restrained visual hierarchy.
- Responsive navigation and readable content.
- Locally available system fonts and bundled assets.
- Accessible controls, keyboard navigation and focus.
- Consistent loading, empty, error and conflict states.
- Explicit distinction between blocked, pending and done.
- Progressive disclosure of evidence and technical detail.
- No misleading optimistic clinical or financial success.
- No fabricated patients, workflow outcomes or draft text.

Every screen displays authoritative agency identity,
applicable case identity, synthetic status and AI status.

AI remains OFF throughout M5.

## M5.1 - Inventory and product design

Baseline source review establishes:

- React 18, TypeScript, Vite and React Router 6.
- Five existing placeholder application routes.
- Existing Docker image copies web/dist into wwwroot.
- ApiHost exposes certificate-authenticated M4 operations.
- Browser sessions and static hosting require integration.
- CallContextAuthenticator derives account identity from
  a mapped transport certificate and current active roles.
- CallContext currently recognizes coordination, billing,
  audit and administration purposes.
- ScopedEventRepository requires coordinator identity,
  active events assignment and additional stage scopes.
- Evaluation stage reads exist but use coordinator context.
- ScopedRevenueRepository already supports authorized
  financial reads, revisions and correction lineage.
- Existing case history preserves known-at snapshots.
- Runtime database privileges are explicitly provisioned.
- Queue and browser-specific projections are required.

Retain existing application and test infrastructure.

The following architecture is the implementation target,
subject to detailed contract verification within each
coordinated work package.

## M5.2 - Secure application foundation

### Authentication

Preserve the accepted M4 certificate path and its existing
transport validation, account mapping and purpose checks.

Add browser authentication using:

- Argon2id with explicit, reviewed parameters and random salt.
- TOTP MFA with bounded clock tolerance and replay rejection.
- Expiring, single-use pre-authentication challenges.
- Rate limits for password and MFA attempts.
- Generic authentication failures without account enumeration.
- High-entropy opaque session identifiers.
- Server-side session records containing token hashes,
  account binding, expiry and revocation state.
- Secure, HttpOnly, SameSite=Strict session cookies.
- Session rotation following successful MFA.
- Idle and absolute expiry, logout and invalidation.
- Current account status and role validation.
- Server-validated CSRF tokens for browser state changes.
- Same-origin validation, including login and logout.
- No credentials or sensitive records in localStorage.

Select and pin suitable local dependency versions after
reviewing compatibility, security and licensing.

Keep credential verification separate from existing
role-resolution operations.

Protect TOTP secrets with locally managed encryption keys
stored outside the database and source repository.

Do not store credentials, tokens or clinical data in logs.

Provision administrator and synthetic test accounts through
an explicit operator-controlled mechanism. Never install
a shared default production password or TOTP seed.

### Trusted identity and authorization

Browser-supplied identity, role, agency and assignment
values must never be authoritative.

Only trusted hosting and authentication components may
construct authenticated execution contexts.

Both authentication paths must converge on current
server-derived account identity and explicit purpose checks.

Preserve the existing certificate-only path for accepted
M4 clients. A failed authentication attempt must not fall
back silently to another identity mechanism.

Reject ambiguous credential combinations.

A session must not acquire the certificate identity of
another actor or a worker principal.

All protected repository operations retain agency,
account, role, assignment, purpose and record checks.

Add evaluator-specific authorization and narrowly scoped
evaluation reads/actions. Do not grant general coordinator
event-writing privileges to evaluators.

Define supervisor and biller permissions explicitly.
Administrator status alone does not imply clinical access.

Implement spec section 9 emergency access through an
explicit, justified, time-limited and case-scoped grant.

Audit grant creation, revocation, expiry disposition and
every use. Do not silently bypass consent, verified evidence,
financial safeguards or independent reviewer requirements.

Resolve exact emergency-access permissions against the
specification before enabling an operational path.

### Persistence

Use explicit migrations and least-privilege runtime grants.

Do not change the existing shared-runtime-principal
acceptance boundary or represent it as per-user database
authentication.

Extend schema-owner and privilege checks to new protected
tables. Preserve RLS, transaction and audit invariants.

Authentication tables must not become a generic mechanism
for modifying roles, assignments or verified evidence.

### HTTPS and browser routing

Use the existing HTTPS application boundary.

Serve locally built React assets and explicit SPA routes.
Implement a dedicated same-origin browser API namespace,
provisionally /api, without removing or breaking existing
M4 certificate-authenticated API routes.

Keep browser JSON endpoints, SPA fallbacks, health/status
and existing transport-authenticated operations distinct.

API errors must not fall through to index.html.

Protect sensitive responses from browser caching.
Set appropriate local-only security headers and CSP.
Do not use CDN resources, tracking or telemetry.

Keep loopback binding as the default. Agency LAN exposure
must be deliberate and HTTPS-protected, preserving the
internal-only Compose network and egress restrictions.

### Application shell

Build one shared authenticated application shell.

- Agency and user context derived from the server.
- Role-appropriate navigation.
- Current case breadcrumb where applicable.
- Persistent authoritative AI-OFF and synthetic indicators.
- Login, MFA, session-expired and forbidden states.
- Accessible sign-out.
- Reusable form, status, evidence and error components.

Do not expose inactive functionality through misleading
navigation or mock operational screens.

M5.2 checkpoint:
Targeted authentication, authorization and API routing
tests; preservation of existing certificate behavior;
frontend build and application shell integration.

## M5.3 - Operational workflows

### Queue: /queue

Provide authorized agency-scoped work projections.

Scope all results to the current actor's permitted
assignments and roles. Agency scope alone is insufficient.

Display:

- Open work and meaningful due dates.
- Deadline basis and urgency.
- Blocked work and actionable reasons.
- Independent service status.
- Assignment and case reference.
- Clear navigation to the appropriate workflow.

Prioritize server-derived deadlines and existing workflow
results. Do not introduce a client-side clinical rule engine.

### Coordinator: /cases/:caseId/coordinator

Reuse existing case history, staffing, intake and
documentation operations.

Display relevant case context, next action, independent
service status, contact history and follow-up commitments.

Integrate the existing event-and-follow-up operation.

Use committed event and task results as the source of
success. Preserve append-only corrections, source binding
and evidence requirements.

Task closure must use existing verified closing evidence
and authorized repository operations.

### Evaluation: /cases/:caseId/evaluation

Reuse deterministic evaluation rules and verified evidence
boundaries with explicit evaluator authorization.

Display:

- Packet readiness and missing requirements.
- Consent purpose and scope.
- Verified evidence and appropriate provenance.
- Existing follow-up commitments.
- Permitted next actions.

Distinguish reported facts from independently verified
evidence.

Missing evidence remains a blocker. Do not permit an
evaluator or coordinator to self-assert independent
verification or fabricate a signed clinical record.

New evaluation projections and actions must be separately
authorized at all relevant execution layers.

M5.3 checkpoint:
Real persisted DEMO-001 journeys, case-scoped authorization,
event/task atomicity, evaluation blocker preservation and
independent service-state behavior.

## M5.4 - Billing and AI-OFF workflows

### Billing: /billing/lines/:lineId

Reuse ScopedRevenueRepository and accepted billing and
revenue MAF workflows.

Resolve the line's case and service through a scoped,
server-authorized lookup. Do not trust client-supplied
ownership relationships.

Display actual authoritative values:

- Computed and counted minutes.
- Units, amount and applicable policy/rate identity.
- Calculation evidence and hold reasons.
- Submission and payment state.
- Original paid record and correction lineage.
- Corrected amount and difference.
- Authorized correction/review actions.

Preserve T04, T05, T06 and T09 semantics.

Do not overwrite paid history, recalculate amounts in
JavaScript or initiate actual financial transmission.

A recorded correction is not an external claim or payment.

### Draft review: /cases/:caseId/ai/drafts/:draftId

Provide the required protected route and safe AI-OFF state.

Validate case authorization before returning case details.

Do not fabricate an existing draft, source citation,
AI response or review outcome.

Return the user to an appropriate structured workflow.

No model calls, model job enqueueing or AI enablement.

Retain M6 ownership of signed corpus installation,
model-facing tools, actual draft creation, sentence review,
validation and T11.

M5.4 checkpoint:
Actual correction lineage, immutable payment history,
authorization and disabled-AI browser behavior.

## Shared browser/API interaction contract

All business writes preserve the existing Idempotency-Key
and If-Match requirements.

Use stable request identities for deliberate retries.
Do not silently generate new keys after an ambiguous result.

Read authoritative versions and refresh upon stale writes.

Clearly communicate conflicts, unavailable evidence and
failed submissions without losing unsaved form input.

Never report success before authoritative commit.

Return minimal authorized projections, not unrestricted
database records.

Preserve business-effective and system-known timestamps.
Use the agency time zone for appropriate local presentation.

Do not expose implementation internals, raw exceptions,
SQL errors or credentials to the browser.

## M5.5 - Consolidated qualification

Run actual HTTPS browser journeys on persisted DEMO-001.

Retain all original roadmap gates:

1. Manual demonstration of the original pp. 25-28
   walkthrough, with the approved M6 boundary explicit.
2. Lighthouse offline verification of no third-party calls.
3. Playwright smoke recording of the four required screens,
   with any outbound request failing qualification.
4. All five routes implemented in their approved scope.

Missing original brief material remains an explicit
acceptance dependency. Do not claim a completed walkthrough
from substitute requirements or conceptual screenshots.

Exercise positive and negative security cases:

- Valid password and TOTP login.
- Invalid password, invalid or replayed OTP.
- Challenge and session expiration.
- Logout, revocation and disabled accounts.
- Missing or invalid CSRF tokens.
- Cross-origin browser mutations.
- Forged actor, agency and role information.
- Invalid, expired or ambiguous certificate authentication.
- Cross-case and unauthorized-role access.
- Assignment revocation and emergency access audit.
- Browser refresh and deep-link navigation.
- Sensitive response caching and outbound request rejection.

Exercise actual operational outcomes:

- Coordinator queue and contact documentation.
- Atomic event and follow-up creation.
- Independent service state.
- Evaluation packet blocker and consent scope.
- T04 billing: 16 minutes, two SC units, 38.18 USD.
- T06 original paid amount and correction lineage.
- T09 stable replay and conflicting reuse.
- AI OFF and zero model calls.

Capture sanitized screenshots, browser test results,
request-denial evidence and qualification reports.

Pin browser/test dependencies and prepare them as
development-time assets. Runtime must not require downloads.

Preserve every M0-M4 regression gate, including:

- Applicable T01-T10.
- Strict Stryker.NET 4.16.0 actual kill rate >=80%.
- All eight required rule mutation modules.
- 10000 historical preservation pairs.
- 1000 tenant-isolation probes.
- Live PostgreSQL and MinIO persistence.
- Linux socket-traced air-gap qualification.
- Existing worker and authorization safeguards.
- All six mandatory CI jobs.

No weakening of fixtures, thresholds, mutation scope,
security checks or acceptance methodology.

Run targeted checks during implementation and consolidate
expensive full qualification at the milestone boundary.

## Later milestones and retained limitations

M6: signed corpus installation, local Ollama drafting,
model-facing tools, validators and T11.

M7: complete audit packet, hash manifest, authorized
release, retention and parent inspection.

M8: signed offline release, backup/restore, installation,
security, provenance, licensing and corpus verification.

Retain the existing .NET 9 baseline without claiming
production support readiness.

Retain MinIO release-review requirements, shared trusted
database principal, bounded worker recovery and the
allowlisted deterministic background operation scope.

No production claim transmission, payment initiation,
external notifications or external runtime connectivity.

## Operational checkpoints

- M5_BASELINE_PASS: verified.
- M5_PLAN_RECORDED: documentation checkpoint only.
- M5.2: pending.
- M5.3: pending.
- M5.4: pending.
- M5.5: pending.

Do not represent checkpoint success as milestone acceptance.

Use repository-controlled implementation and evidence.
Retain completed checkpoints and stop on substantive failure.

Do not merge or formally close M5 without the user's
explicit authorization following consolidated qualification.

Assisted-by: ChatGPT (OpenAI)

## M5.2A - Authentication cryptographic core

Implemented:

- Exact Argon2id dependency pin: 1.3.1.
- Argon2id: 65536 KiB, three iterations, parallelism one.
- Random 128-bit salts and 256-bit password hashes.
- Strict bounded credential encoding.
- Fixed-time password hash comparison.
- RFC 6238 SHA-1 TOTP, six digits, 30-second period.
- Maximum adjacent-interval tolerance of one step.
- AES-256-GCM TOTP secret protection with random nonces.
- Encryption authenticated against agency and account identity.
- Random 256-bit opaque tokens.
- Purpose-separated SHA-256 token digests.

Reference material:

- https://www.nuget.org/packages/Konscious.Security.Cryptography.Argon2/1.3.1
- https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html
- https://www.rfc-editor.org/rfc/rfc6238

All eight targeted authentication core tests passed.

The new primitives are not yet connected to the API host.
No browser login or new clinical/financial access exists.

Remaining M5.2 work:

- Durable challenge consumption and MFA replay rejection.
- Persistent rate limiting and bounded authentication concurrency.
- Server-side session storage, expiry and revocation.
- External encryption key provisioning and rotation strategy.
- Credential enrollment and administrator provisioning.
- Trusted browser execution context and CSRF.
- HTTPS browser hosting and authenticated application shell.
- Dependency vulnerability and release provenance review.
- Complete authentication and authorization qualification.

M5.2A is a source and targeted-test checkpoint only.
The M5.2 work package and M5 milestone remain open.

## M5.2B1 - Persistent authentication boundary

Qualified with a disposable isolated PostgreSQL instance:

- Agency-scoped challenge, TOTP replay, throttle and session tables.
- Least-privilege runtime grants.
- Password and MFA attempt admission.
- Three-minute single-use challenges.
- Atomic OTP replay rejection.
- Opaque token digests.
- CSRF binding.
- 30-minute idle session expiry.
- Eight-hour absolute session expiry.
- Explicit logout.
- Current account and credential binding.
- Active-session tenant isolation.
- Authentication audit-chain integrity.

The existing full persistence runner also invokes the new acceptance.

No production account provisioned and no browser/API route enabled.

Remaining M5.2B work includes operator provisioning, external key
management, durable invalidation on account lifecycle changes,
session/challenge retention, same-origin/CSRF HTTP composition,
trusted CallContext integration and explicit authorization policies.

Full prior regression gates remain scheduled for M5.5.

This checkpoint is not milestone acceptance.

## M5.2B2A - Account provisioning and lifecycle

Targeted isolated PostgreSQL qualification passed for:

- Offline privileged operator provisioning.
- Rejection of provisioning through the runtime principal.
- Explicit account creation without duplicate overwrite.
- No implicit clinical assignment creation.
- Password and encrypted TOTP persistence.
- Provisioning audit-chain integration.
- Permanent session and challenge invalidation.
- Disable/re-enable resurrection rejection.
- Independent idle and absolute expiry checks.
- Credential re-enrollment with role preservation.
- Rejection of prior password after re-enrollment.

The existing persistence acceptance runner includes
the additional live security gates.

An interactive provisioning command is implemented and
documented in LOCAL_ACCOUNT_PROVISIONING.md.

Its persistence implementation is live-tested.
Interactive terminal enrollment remains to be exercised
during consolidated browser qualification.

Remaining work: key deployment and recovery policy,
HTTP authentication integration, secure cookies,
same-origin and CSRF enforcement, trusted context creation,
session retention and explicit application authorization.

No actual production accounts provisioned.
No browser routes enabled.
Certificate authentication remains unchanged.
AI remains OFF.

## M5.2B2B - HTTPS browser authentication

All nine required targeted live acceptance markers passed.

Actual TLS authentication, secure cookies, same-origin
admission, CSRF protection, trusted context creation,
purpose rejection, mixed-credential rejection and
persistent logout are qualified against isolated PostgreSQL.

Browser authentication is explicitly opt-in.
No clinical or financial browser routes are enabled.
See BROWSER_AUTHENTICATION.md for the client contract
and remaining deployment obligations.

Full prior milestone regression remains pending M5.5.
Next: M5.2C - Authenticated React application foundation.

## M5.2C - Authenticated React application foundation

Production React and backend builds passed.

The actual compiled application was served through the
isolated HTTPS acceptance host. All five operational
deep links, local assets, security headers, unknown-route
rejection and server-derived data mode were qualified.

All nine preceding authentication gates passed again.

The React application implements password and MFA login,
session restoration, sign-out, authenticated agency and
account context, responsive navigation and reusable
workspace components.

No fabricated operational records or external UI resources.
Production source maps are disabled.

Actual browser interaction, accessibility, Playwright,
Lighthouse, full deployment and prior milestone regression
remain required for consolidated acceptance.

The compiled application host test requires EISC_M5_WEB_ROOT.
M5.5 must supply the production build and require its marker.

Next: M5.3 - Real operational workflows and scoped data.

## M5.3A - Real coordinator work queue

Production React and .NET builds passed.

The actual HTTPS queue endpoint was qualified against
persisted DEMO-001 records in isolated PostgreSQL.

Verified exact current assignment and task ownership
projections, persisted task status and deadlines,
agency timezone, priority categorization, exclusion of
another account's task, empty unassigned-account results,
anonymous rejection, biller rejection and queue read audit.

All ten preceding application/authentication gates passed.

React provides real counts, task filters, assigned cases,
refresh, session-expiry handling and contextual navigation.

Browser interaction remains pending consolidated
Playwright qualification. Coordinator destination content
is the next work package. No new clinical permissions or
changes to statutory deadline calculations.

Next: M5.3B - Coordinator operational workspace.

## M5.3B - Interactive coordinator workspace

Status: QUALIFIED

Acceptance marker: M5_COORDINATOR_WORKSPACE_PASS

All seventeen required live acceptance markers passed.

Qualified implementation tree:
030b3cc766d78dd7ae405aa73eedf6f70539a122

Evidence directory under LOCALAPPDATA:
EISC-M5Acceptance/M5.3B-a34d4b3c0ddf-f52748a9919e4dd78b51912329b464e7

Live acceptance SHA256:
033D81F2B7249179248F9CA37EF7040906C1B0FCC9BD1AF4F7090B30284065E1

Qualified capabilities:
- Assignment-scoped case overview and history.
- Explicit staffing authorization and independent first visits.
- Structured contact documentation and follow-up derivation.
- Persisted completion evidence and explicit task closure.
- Completed-task propagation to the work queue.
- CSRF, expected-version and idempotency enforcement.
- Specialized task protection and audit chain integrity.

Production React and Release .NET compilation passed.
Live HTTPS acceptance used a fresh isolated synthetic database.
AI remains OFF.

Actual interactive browser qualification remains due at M5.5.
Durable uncertain-write recovery remains outstanding.
M5.3B qualification does not constitute final M5 acceptance.

## M5.3C - Evaluation workspace

Status: QUALIFIED

Acceptance marker: M5_EVALUATION_WORKSPACE_PASS

All twenty-two required live acceptance markers passed.

Qualified implementation tree:
bbd6d776f7c2c88aa3750e35355ce1b82cb7ce69

Evidence directory under LOCALAPPDATA:
EISC-M5Acceptance/M5.3C-41efb9f6364b-6a635cd8e54d4fcfb7c1f4a61e721bc9

Live acceptance SHA256:
B2D9A4B4666B59F0E4D94E3091F190631F85BFE5F776EA6DCC67432E2770A9E9

Qualified capabilities:
- Dedicated evaluator execution purpose and explicit assignments.
- Authorized evaluator case discovery and workspace navigation.
- Deterministic health-evidence blocker preservation.
- Separately authorized consent projection.
- Independently registered evidence recognition.
- Coordinator ownership of existing follow-up commitments.
- Evaluator mutation isolation and audit integrity.
- All seventeen previous M5 acceptance checks retained.

Production React and Release .NET compilation passed.
Live HTTPS acceptance used a fresh isolated synthetic database.
Evaluation does not grant evidence-registration authority.
Existing coordinator scheduling and verification boundaries remain.
Positive evidence qualification used synthetic database registration.

Actual interactive browser qualification and full document
retrieval verification remain outstanding.
Durable uncertain-write recovery remains outstanding.
AI remains OFF.

Next: M5.4A - Billing workspace.
This checkpoint does not constitute final M5 acceptance.

## M5.4A - Billing workspace

Status: QUALIFIED

Acceptance marker: M5_BILLING_WORKSPACE_PASS

All 33 required live acceptance markers passed.

Qualified implementation tree:
8b32ac417856f4e608872ea43490b8eadd3d1faf

Evidence directory under LOCALAPPDATA:
EISC-M5Acceptance/M5.4A-57535cfd6b31-6fcae77d532641b6bc5e20b870cf2597

Live acceptance SHA256:
2E06DD4E4883292C5C563696F078C18DF80AAA6BE46CCFF6C2A21C58DD988DF7

Qualified capabilities:
- Assignment-scoped billing discovery and line reconstruction.
- Authoritative financial calculations and versioned snapshots.
- T04: 16 counted minutes, two units, USD 38.18.
- T05: Financial hold and authorization balance enforcement.
- T06: Separate signed correction and immutable paid history.
- T09: Stable replay and conflicting request rejection.
- Browser CSRF, expected revision and role isolation.
- Existing revenue MAF workflows reused.
- MinIO evidence integrity and isolated network namespace.
- All twenty-two preceding M5 markers retained.

Production React and Release .NET compilation passed.
Disposable qualification containers removed successfully.
No external claim transmission or payment initiation exposed.
Actual browser interaction and durable uncertain-write recovery
remain outstanding.

Next: M5.4B - Protected AI-OFF draft review.
AI remains OFF.

## M5.4B - Protected AI-OFF draft review

Status: QUALIFIED

Acceptance marker: M5_DRAFTING_WORKSPACE_PASS

All 35 required live acceptance markers passed.

Qualified implementation tree:
0148f394828682db244ecad7176cec8bda5bd07f

Evidence directory under LOCALAPPDATA:
EISC-M5Acceptance/M5.4B-313957cd2eff-f913b85eb80c407fa1ac8f0b5aa4909f

Live acceptance SHA256:
868D738501ABE8C5DB524836472A745F4ABABF80081205419A0EDD75A526722B

Qualified capabilities:
- Protected case-scoped drafting availability.
- Explicit coordinator role and assignment enforcement.
- AI-OFF status and structured documentation fallback.
- No generated draft content or fabricated review decisions.
- No new workflow jobs, attempts or results.
- No new clinical events or tasks.
- Audit integrity preserved.
- All 33 preceding acceptance markers retained.

Production React and Release .NET builds passed.
Isolated PostgreSQL and MinIO qualification passed.
Disposable qualification containers removed.

All five primary workspace routes are implemented.
Interactive browser acceptance remains outstanding.
M6 retains actual drafting, corpus, model and T11 requirements.

Next: shared durable uncertain-write recovery.
Pending writes must retain their original request identity,
payload and expected revision across navigation, sign-out,
session expiration and browser restart.

Existing authorization and committed receipt semantics
must remain authoritative.

AI remains OFF.

## Shared durable mutation recovery - R1

Status: IMPLEMENTATION IN PROGRESS

The server-side journal retains at most one outstanding browser
mutation per agency and authenticated actor.

Preparation freezes the original operation, payload, request
identity and expected revision before business execution.

Current role and case assignment are independently revalidated.
The existing business agents and committed idempotency receipts
remain authoritative.

Recovery states:
- prepared
- attempted
- confirmed
- rejected

Uncertain attempts remain unresolved until authoritative settlement.
A later rejection does not establish that an earlier uncertain
attempt failed. Unresolved entries cannot be deleted.

Terminal entries are removed only after explicit acknowledgement.
Audit records retain request hashes, not unrestricted payloads.

No clinical or financial request payload is persisted in browser
local storage. No automatic execution following sign-in.

R2: authenticated recovery API and existing workflow integration.
R3: shared browser recovery interface.
R4: consolidated recovery qualification.

AI remains OFF.

## Shared durable mutation recovery - R1 through R4

Status: SCOPED QUALIFICATION PASSED

Acceptance marker: M5_DURABLE_RECOVERY_PASS

All 40 required live acceptance markers passed.

Qualified implementation tree:
224ee1db7ce7731b6f400f18dd2cde84b8427bc1

Evidence directory under LOCALAPPDATA:
EISC-M5Acceptance/M5-Recovery-7109ccd83313-e32b4bf1163f4f60ad654be62b70737d

Live acceptance SHA256:
0AD8ED01D8DD81CA964EE67D1A480FBCC842081DDE6422831357DB7946C8AECA

Qualified capabilities:
- Durable PostgreSQL mutation journal.
- Restricted runtime privileges and tenant isolation.
- Authenticated recovery preparation and execution.
- Immutable request identity, payload and expected revision.
- One outstanding recovery request per actor and agency.
- Prevention of direct-write bypass.
- Existing clinical and financial agents reused.
- Committed contact, task and correction receipt replay.
- Persistence across repository recreation.
- Single-host concurrent execution serialization.
- Definite rejection distinguished from uncertain execution.
- Unresolved submission deletion prohibited.
- Explicit acknowledgement of terminal outcomes.
- Audit chain integrity.
- All 35 preceding acceptance markers retained.

Production React and Release .NET builds passed.
The recovery migration was applied to isolated PostgreSQL.
MinIO verification and container cleanup passed.

The React recovery interface is implemented.
Actual browser restart and reauthentication journeys
remain subject to M5.5 interactive acceptance.

Simulated interrupted settlement is not an actual browser
or API process crash test.

Multi-host concurrency is not qualified.
No production deployment or full M5 acceptance is claimed.

Next: M5.5 consolidated interactive browser and regression
qualification, followed by independent evidence review.

Preserve all original acceptance criteria.
AI remains OFF.

### R3.1 package qualification checkpoint

R3.1 qualified on 2026-12-14.

Accepted application and harness tree:
4e9838d347c4d985245d2dcefa04cd33d86eaa52

See `docs/M5_R3_1_PACKAGE_ACCEPTANCE.md`.

Both independent live acceptance phases passed.
17 authenticated browser journeys and 183 assertions passed.
All retained final M5 gates remain mandatory.

Proceed with R3.2, staffing, delivery and ongoing monitoring.
M5 remains open. AI remains OFF.
