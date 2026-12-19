## R3.3 package qualification checkpoint

R3.3 qualified on 2026-12-15.

Qualified application and acceptance tree:
80b47f3e04df6e141ff68cda6f01b4e6d28bf533

See docs/M5_R3_3_PACKAGE_ACCEPTANCE.md.

18 authenticated browser journeys and 232 assertions
passed with all previous assertions retained.
Independent signing and staffing review passed.
Audit integrity verified; zero outbound browser requests.

Next implementation package:
M5-R3.4 - Intake, supervision and coverage.

Cross-package financial-release and final compliance
requirements remain mandatory. No production signing
system is approved. AI remains OFF. M5 remains open.

The checkpoint above supersedes historical next-package instructions below.

# EISC Handoff Prompt

## Current M5 implementation checkpoint

M0-M4 are formally accepted and closed.

M5 remains open on `claude/m5-ui`.

The original 28-page brief has been recovered and reviewed.
Initial M5 automated qualification passed. The user has
approved expanding M5 to complete the original deterministic
product workflows before AI development.

Read in this order:

1. docs/spec.md
2. docs/roadmap.md
3. docs/M5_DETERMINISTIC_COMPLETION_PLAN.md
4. docs/M5_IMPLEMENTATION_PLAN.md
5. docs/M4_FINAL_COMPLIANCE_REVIEW.md

The deterministic completion plan supersedes the stale
next-work-package directions in the historical prompt below.
Retain its architectural constraints and acceptance gates.

Qualified pre-expansion tree:
4d8c31aee0fa3ff5b400e21ada1b53b6bc81ed2c

Latest qualified package:
M5-R3.2 - Staffing, delivery and ongoing monitoring.

Qualified scenario tree:
3151c3a1353f77cb4bc2c2efb38500cdab248b6e

Read docs/M5_R3_1_PACKAGE_ACCEPTANCE.md and docs/M5_R3_2_PACKAGE_ACCEPTANCE.md.

Next implementation package:
M5-R3.3 - Manual PAPONE documentation.

No milestone acceptance is implied by this scope amendment.
AI remains OFF. All prior acceptance gates remain in force.


> Paste the fenced block below into a fresh Claude Code (or any coding-agent) session attached to this repository. It is self-contained: the agent orients from the repo's own docs, picks up the next milestone from the roadmap, and keeps working within the constraints the user already set.
>
> **Keep this file current.** Each milestone PR must regenerate the "Current state" and "Next task" sections below so pasting the prompt is always accurate.

---

```
You are continuing work on EISC — Early Intervention Service Coordinator — an
air-gapped, single-agency workflow tool for NYC Early Intervention
coordinators, evaluators, supervisors and billers. The repository is already
attached to this session.

===========================================================
Hard constraints (do NOT relax without the user's explicit OK)
===========================================================

1. The implementation framework for every workflow stage is Microsoft Agent
   Framework (.NET 9). Agents orchestrate; deterministic C# tools do every
   state change. Models never author records, dates, money, consent,
   signatures or submissions.
2. All model inference is local Ollama. No cloud model, no cloud telemetry,
   no cloud storage, no cloud identity.
3. The running system makes ZERO outbound HTTP calls. This is enforced by the
   Docker Compose network (`internal: true`) and by the CI `air-gap` job
   (`.github/workflows/ci.yml`). Any outbound attempt in tests or runtime code
   is a build failure; do not add retries or workarounds, fix the root cause.
4. The drafting feature is OFF by default. When off, no Ollama call is ever
   made and queued jobs are dropped with a logged reason (T08).

===========================================================
How to orient (do this first, before any edit)
===========================================================

1. Read `docs/spec.md` end to end.
2. Read `docs/roadmap.md`. The status table at the top names the current
   milestone, its branch, and its acceptance criteria.
3. Read this file's "Current state" block below. It says what is merged,
   what is open, and what failing tests exist.
4. If the task names a brief page number, the spec references it; the brief
   PDF itself is outside this repo. Treat the spec as authoritative.

===========================================================
Where everything lives
===========================================================

- `/src` .NET 9 solution.
  - `EI.Domain`, `EI.Rules`, `EI.Shared`: pure code, no I/O, no MAF.
  - `EI.Data`, `EI.Blobs`: persistence adapters.
  - `EI.Agents`: MAF agents + tools + prompts + schemas.
    - `Prompts/drafting.v1.md` and `Schemas/drafting.v1.json` are LOCKED.
      Edits must bump the version (v2, v3...) and record
      `prompt_version` / `schema_version` on every emitted draft.
  - `EI.Api`: ASP.NET Core Minimal API.
  - `EI.Worker`: BackgroundService hosts.
  - `EI.Ingest`: offline signed `.eibundle` import.
  - `EI.Export`: OMIG-style audit packet.
  - `EI.Tests.Unit`, `EI.Tests.Integration`: xUnit.
- `/web` React 18 + TypeScript + Vite.
- `/deploy` docker-compose, Dockerfiles, `.env.example`; install/backup/release scripts from M8.
- `/tests/acceptance/EI_Synthetic_Cases.json` seed fixtures for T01–T11.
- `.github/workflows/ci.yml` — jobs: build-dotnet, unit, integration, air-gap,
  build-web, compose-config.

===========================================================
Non-negotiables for every PR
===========================================================

- CI green on every job, including `air-gap`.
- No new reference from `EI.Domain` or `EI.Rules` to `EI.Agents`.
- Every new write endpoint requires `Idempotency-Key` + `If-Match` and emits
  an `audit_event` (M2 onward).
- Every new model-calling path records `prompt_version`, `model_digest`,
  `schema_version` on the resulting draft row.
- No third-party fonts or analytics in the web bundle.
- Keep `docs/roadmap.md` status table honest. Keep this file's
  "Current state" and "Next task" blocks updated in every PR.
- Attribution: record the actual assisting agent. For work performed by ChatGPT,
  use `Assisted-by: ChatGPT (OpenAI)` in commits and PR descriptions, as approved
  by the user on 2026-12-12. For Claude Code work, use its actual session metadata.
  Never fabricate another agent's authorship or session link.

===========================================================
Current state  <-- update this block at the end of every PR -->
===========================================================

Last accepted milestone: M4 - Microsoft Agent Framework wiring.

M0 through M4 are formally accepted.

Accepted M4 implementation head:
81342940c7d43fb86383de5efc333e289dffb8b4

Accepted implementation merge:
a96109221a27f82557c9f2fa576fef7e948d9bca

Implementation PR:
https://github.com/dvdhtzr/EISC/pull/10

Implementation PR CI:
https://github.com/dvdhtzr/EISC/actions/runs/49104106048

Implementation main CI:
https://github.com/dvdhtzr/EISC/actions/runs/49105342172

Formal acceptance report SHA256:
de2e57ab195b6c005e9f067ccb3a2fd2ce5a01ffaf4dbd59cc2c32d6ee4001be

M4 tool contract SHA256:
5dad4d875dbc6ef310f0cbe2f52938113881817fe10ec1750e7cddae23dfc877

M4 consolidated acceptance:
39 unit tests and 244 integration tests.
Local and CI strict mutation: 659/745 (88.4564%).
Historical preservation: 10000/10000.
Tenant isolation: 1000/1000.
Actual T08, E01 and T04 workflows passed.
All prior acceptance scenarios and Linux socket tracing passed.

Both specification clarifications were explicitly approved.
Typed deterministic MAF executors and locked contracts are
accepted for non-model agents. Signed offline corpus
installation is assigned to M6 before drafting.

Full audit export remains M7. Signed release verification
remains M8.

Final documentation closeout CI must pass before starting M5.
The externally generated new-chat handoff identifies the
actual final accepted main commit and final CI run.

Next authorized feature branch: claude/m5-ui.

===========================================================
Next task  <-- update this block at the end of every PR -->
===========================================================

Milestone: M5 - Complete deterministic operational workflows.
Authorized branch: claude/m5-ui.

AUTHORITATIVE REQUIREMENTS

- docs/spec.md, especially sections 5, 7, 8, 9 and 11.
- docs/roadmap.md, M5 scope and acceptance criteria.
- Original 28-page brief, reviewed in full.
- docs/M5_DETERMINISTIC_COMPLETION_PLAN.md.
  This governs remaining implementation sequencing.
- Accepted M4 implementation and compliance review.
- Existing React route skeletons and actual API contracts.

Inspect the original brief if available. Do not invent its
screen details or claim visual fidelity without reviewing
the source. Identify any missing brief material explicitly.

PRODUCT EXPERIENCE

Build a cohesive, responsive and professional application
for early intervention service coordinators, evaluators,
supervisors and billers.

The interface should make the user's next action obvious.
Surface important deadlines, evidence gaps, blocked work,
service status, billing discrepancies and completed work.

Avoid a collection of disconnected technical dashboards.
Do not expose raw agent, repository or implementation
complexity as the primary user experience.

Prefer a small number of clear actions, contextual details,
progressive disclosure, consistent navigation, accessible
forms and useful loading, empty, error and conflict states.

Use the actual backend. Do not substitute mocked business
results, fabricated patient data or simulated success states
for the DEMO-001 operational workflows.

REQUIRED ROUTES

1. /queue
   Agency-scoped actionable coordinator queue.
   Prioritized work, deadlines, assignments and case navigation.

2. /cases/:id/coordinator
   Coordinator's next-call workflow.
   Relevant case context, independent service status, event
   documentation, task follow-up and history.

3. /cases/:id/evaluation
   Evaluator's packet review.
   Verified evidence, consent scope, required checklist,
   packet blockers and appropriate follow-up actions.

4. /billing/lines/:id
   Biller's correction review.
   Original and corrected financial records, calculation
   evidence, hold reasons and authorized decisions.

5. /cases/:id/ai/drafts/:draftId
   Draft-review route and AI-OFF boundary.
   Implement the safe M5 route experience without model calls
   or fabricated drafts. Actual model-backed drafting,
   per-sentence review behavior and T11 qualification remain
   governed by M6.

GLOBAL APPLICATION CHROME

Every page must display current agency, applicable case ID,
SYNTHETIC status and authoritative AI ON/OFF indication.

AI remains OFF throughout M5.

Use locally bundled assets only. No CDN dependencies,
third-party fonts, analytics, tracking or remote assets.

AUTHENTICATION AND SECURITY

Implement the approved M5 local authentication scope:

- Argon2id password hashing.
- TOTP multi-factor authentication.
- Server-side session management.
- Secure HttpOnly and SameSite=Strict session cookies.
- CSRF protection for state-changing browser requests.
- Appropriate session expiry, logout and invalidation.
- Administrator seed/provisioning script.
- Per-role authorization and explicit case assignment.
- HTTPS at the agency LAN boundary.
- Default-deny access and auditable privileged actions.

Review the existing M4 certificate-authenticated execution
boundary before changing authentication composition.

Browser-supplied user IDs, role names, agency identifiers
or case assignments must never become trusted identity.

Bind local session identity to the accepted server-side
CallContext and scoped repositories. Do not bypass existing
authorization or weaken the M4 trusted internal path.

Do not put secrets, passwords, TOTP seeds, session tokens,
clinical records or sensitive identifiers in source control,
diagnostic logs or client-side persistent storage.

Emergency access must not be an unaudited bypass. Reconcile
the spec section 9 emergency-access requirement with the
approved implementation sequence before implementing it.

API INTEGRATION

Inspect actual EI.Api routes and their request/response DTOs.

Reuse accepted deterministic MAF workflows, domain rules,
scoped repositories, worker infrastructure, audit receipts,
verified evidence and immutable historical records.

Where M5 requires additional read projections or session
endpoints, implement those through existing trusted patterns.

Do not create a parallel billing engine, client-side policy
engine, unscoped repository or generic unrestricted tool
dispatcher.

Preserve Idempotency-Key and If-Match requirements.
Use stable identities for intentional retries.
Handle conflicting reuse and stale versions explicitly.
Never optimistically report a financial or clinical write
as completed before its authoritative commit succeeds.

Preserve as-of historical views and the distinction between
business-effective and system-known timestamps.

PROPOSED COORDINATED IMPLEMENTATION SEQUENCE

M5.1 - Inventory and product design:
Review the actual API, security model, route skeletons,
original brief and current deployment topology. Define
one integrated UI and implementation plan before broad
feature development.

M5.2 - Secure application foundation:
Implement local sessions, Argon2id, TOTP, provisioning,
CSRF, trusted authorization composition, same-origin
API integration and authenticated application shell.

M5.3 - Operational user workflows:
Implement the coordinator queue, next-call screen and
evaluation packet screen against real persisted DEMO-001
state and accepted MAF operations.

M5.4 - Billing and disabled-AI workflows:
Implement correction review with immutable historical
financial evidence, safe authorized actions, and the
required AI-OFF route behavior.

M5.5 - Consolidated end-to-end qualification:
Exercise actual browser journeys, authentication,
authorization, tenant isolation, idempotency, stale
versions, evidence blockers, offline behavior and all
retained acceptance gates.

These are proposed coordinated work packages within M5,
not new milestones or modifications to approved scope.
Reconcile them with inspected source before implementing.
Avoid scattered one-off changes and unnecessary testing
after every minor edit.

MANDATORY M5 ACCEPTANCE

Retain the original roadmap requirements:

- Manual demonstration of the pp. 25-28 walkthrough
  against DEMO-001, with the M6 drafting boundary explicit.
- Lighthouse offline run proves no third-party requests.
- Playwright smoke test records the four required screens
  and fails on any outbound request.
- All five required routes are implemented within their
  approved operational scope.

Additionally exercise the actual security requirements:
local authentication, MFA, invalid/expired sessions,
CSRF rejection, unauthorized role and cross-case access,
synthetic account provisioning and auditability.

Use real persisted backend results in browser acceptance.
Capture useful screenshots and sanitized test evidence.
Do not claim the manual walkthrough passed without the
required actual demonstration.

Preserve every accepted M0-M4 gate, including:

- All applicable T01-T10 acceptance scenarios.
- T04 actual HTTPS billing result.
- T06 immutable paid record and correction review.
- T09 durable event and payment retransmission.
- T08 zero model calls.
- All previous authorization and worker safeguards.
- 10000 historical preservation pairs.
- 1000 tenant-isolation probes.
- Strict Stryker.NET 4.16.0 mutation gate, actual >=80%.
- All eight required rule mutation modules.
- Linux socket-traced persistence acceptance.
- All six mandatory CI jobs.

T11 remains M6.

LATER MILESTONES

M6: complete signed offline corpus installation before
model-backed drafting; local Ollama inference, model-facing
MAF tools, locked schemas, validator and T11.

M7: full audit packet construction, hash manifest,
authorized release, retention and parent inspection.

M8: signed offline release bundle, installation,
backup/restore, release security and corpus verification.

Do not implement those milestones prematurely.

RETAINED RELEASE LIMITATIONS

- .NET 9 is the explicitly retained baseline, not a claim
  of production support readiness.
- Source-built pinned MinIO requires release security,
  maintenance, provenance and licensing review.
- Shared trusted application runtime database principal.
- Controlled worker interruption-window recovery, not
  unrestricted process-kill qualification.
- Three allowlisted deterministic background operations.
- Conservative verified evidence and disclosure scopes.
- No external notification or real financial transmission.
- No production AI enablement or external runtime access.

OPERATIONAL WORKFLOW

Use repository-controlled plans and coordinated work
packages. Keep docs/roadmap.md and docs/HANDOFF_PROMPT.md
current. Retain original acceptance criteria.

The user executes Windows-local commands.

Provide one self-contained PowerShell 5.1-compatible script
at a time, enclosed in & { ... }.

Do not depend on session history, previous shell variables,
manually edited source files or downloaded patches.

Verify repository identity, branch, exact commit and clean
working tree before edits. Check native command exit codes.
Save completed stage evidence after every meaningful gate.

Use explicit scalar PR identifiers and avoid PowerShell
empty JSON-array ambiguity.

Perform routine authorized implementation without repeated
permission requests. Consolidate expensive qualification.
Stop on substantive failures. Preserve accepted evidence
and resume from the last verified checkpoint.

Do not merge or formally close M5 without explicit user
authorization after all required acceptance gates pass.

Record actual attribution:
Assisted-by: ChatGPT (OpenAI)

===========================================================
How to validate locally
===========================================================

    dotnet restore src/EI.sln
    dotnet build   src/EI.sln -c Release
    dotnet test    src/EI.Tests.Unit/EI.Tests.Unit.csproj
    dotnet test    src/EI.Tests.Integration/EI.Tests.Integration.csproj
    cd web && npm ci && npm run build && cd ..
    docker compose -f deploy/docker-compose.yml --env-file deploy/.env.example config

For the air-gap check, open a shell with outbound blocked at the OS level (or
in CI the `air-gap` job does it) and re-run the integration tests. Any
outbound attempt must fail the test, not be silently retried.

===========================================================
How to ask the user
===========================================================

- One small clarification at a time; propose a reasonable default.
- Never widen scope beyond the current milestone without explicit approval.
- When uncertain, prefer the brief's "A useful distinction for an engineer"
  and "Implement two distinct rules" boxes as hints — they usually say what
  the rule engine must keep separate.
- When the user picks a tradeoff, add it to `docs/roadmap.md` and link the
  PR in the entry.
```

## M5 formal closeout candidate

As of the retained reconciliation dated 2026-12-18, M0-M4 and M5 R3.1
through R3.7 are recorded as complete. The terminal R3.7 evidence is:

`C:\Users\dvdht\AppData\Local\EISC-M5Acceptance\M5-R37-Live-R8-20261218-172906`

The required persisted R3.1-R3.7 acceptance markers and
`M2_LIVE_ACCEPTANCE_PASS` were found. Historical FAIL and STOP records remain
preserved as superseded attempts and are not deleted or overwritten.

M5 R3.8, R4, R5, M6, and later roadmap items remain intentionally unstarted.
AI remains OFF. No production authority is authorized.

**M5 formal status: PENDING EXPLICIT USER AUTHORIZATION — NOT FORMALLY CLOSED.**

Do not merge, push, trigger hosted CI, deploy, or represent M5 as formally
closed until the user explicitly authorizes that final action.

## M5 formal closure authorization recorded

Formal M5 closure was explicitly authorized by the user on
2026-12-18T20:09:48.0335126-05:00.

M5 is formally closed for the authorized scope:

- M0-M4.
- M5 R3.1 through R3.7.
- Retained M5 acceptance and regression evidence.
- The reconciled terminal R3.7 evidence:
  C:\Users\dvdht\AppData\Local\EISC-M5Acceptance\M5-R37-Live-R8-20261218-172906

M5 R3.8, R4, R5, M6, and later roadmap items remain intentionally unstarted.

This closure does not authorize production execution, deployment, external
submission, hosted CI, or any automatic clinical, eligibility, placement,
transfer, billing, signature, or service effect. AI remains OFF. Tenant
isolation, RLS, append-only history, privilege boundaries, and all human-review
requirements remain in force.

No source files or retained evidence were changed by this closure action.

R3.8 implementation has begun with a focused deterministic revenue-operations
vertical slice documented in docs/M5_R3_8_REVENUE_OPERATIONS.md. Treat it as
an unqualified candidate until the focused tests and persisted R3.8 markers
pass. Preserve the M3 calculation and all retained M5 evidence.
