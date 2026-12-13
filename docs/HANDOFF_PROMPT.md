# EISC Handoff Prompt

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

Current M4 implementation checkpoint:
01f5d09e6e90d611efd18e0c3d2eda02f96ebd51

All operational implementation checkpoints, durable worker,
administrative boundaries, 29 locked tool contracts and
residual compliance remediation have passed.

Current phase: final consolidated M4 qualification.
Read docs/M4_FINAL_COMPLIANCE_REVIEW.md and
docs/M4_IMPLEMENTATION_PLAN.md.

The user approved both specification clarifications:

- Typed deterministic MAF Executor handlers, explicit tool
  references and locked contracts satisfy the non-model
  integration pattern.
- Complete signed offline corpus installation belongs to
  M6, before model-backed drafting qualification.
- Model-facing function tools remain required in M6.
- Full audit export remains M7.
- Signed offline release verification remains M8.

The original acceptance and security requirements are
retained. M4 is not yet formally accepted.

Last accepted milestone: M3 formally accepted and closed (PR #8).
Accepted implementation head: ca6bc53dc4e6670b9c0e2b8d0605b4f9064fee00
Accepted implementation merge: 5d3469fc737cedfc2f64c32ccd7417d9e76f5167
Implementation PR CI:
https://github.com/dvdhtzr/EISC/actions/runs/49013226136
Merged implementation main CI:
https://github.com/dvdhtzr/EISC/actions/runs/49015531582

Final documentation closeout CI is required before starting M4.
The new-chat handoff will identify the actual final accepted main SHA.

M0, M1, M2 and M3 are accepted.
Previous accepted M2 final main:
1a68529d2f51cda35f75835a2d53ca8c795a0388
Previous M2 final CI: 49000022732.

M3 consolidated qualification:
39 unit tests and 230 integration tests passed locally.
Stryker.NET 4.16.0: 659/745 actual kills (88.4564%).
The strict 80% mutation threshold and denominator are unchanged.
Both M3 rule modules are mandatory mutation-report modules.

T01, T03, T04, T05, T07 and T10 pass ordinary acceptance tests.
T02, T06 and T09 pass mandatory live persistence acceptance.
T08 remains intentionally scheduled for M4.
T11 remains intentionally scheduled for M6.

T04 reproduces five events, 16 minutes, two SC units,
38.18 USD and zero speech visits.
T06 preserves the original 38.18 USD paid amount and flags
19.09 USD for review without an unauthorized financial effect.
T09 proves one event and one payment posting under retransmission.

Live PostgreSQL and MinIO acceptance passed, including
10000 randomized history pairs, 1000 tenant-isolation probes,
authorization balance enforcement, shared sibling allocation,
immutable revenue revisions, durable receipts and audit integrity.

All six implementation PR and merged-main CI jobs passed,
including Linux socket tracing and the independent mutation gate.

M3 provides the deterministic billing and revenue engines and
their scoped transactional persistence adapters.
Reuse these implementations during M4.
Do not replace them with parallel business logic.

No production claim transmission, payment initiation, automatic
refunds, unauthorized reversals, model invocation or production
signature-verification workflow has been enabled.

Verified-evidence ingestion remains a separate privileged trust
boundary. Synthetic rates and policy fixtures are not production
policy approval. Ambiguous historical opening balances fail closed.

Production MinIO security maintenance, suitability, licensing,
binary provenance and signed offline distribution remain
explicit release requirements.

Next authorized feature branch: claude/m4-maf.

===========================================================
Next task  <-- update this block at the end of every PR -->
===========================================================

Milestone: M4 — Microsoft Agent Framework wiring (no LLM).
Authorized branch: claude/m4-maf.
Authoritative scope: docs/roadmap.md M4 and docs/spec.md,
especially sections 5, 6 and 7.
Tests to unblock: T08.
T04 must additionally pass through the actual API.

CURRENT AUTHORIZED TASK:

The M4 implementation and bounded remediation are complete.
Do not restart the implementation sequence below. It is
retained as the original scope and acceptance reference.

Finish consolidated local qualification and exact-candidate
PR CI. Verify actual mutation counts and all six CI jobs,
including the Linux socket-traced persistence acceptance.

The current contract lock SHA256 is:
5dad4d875dbc6ef310f0cbe2f52938113881817fe10ec1750e7cddae23dfc877

Do not regenerate that lock or change accepted thresholds.
Do not merge into main or begin M5 before the user explicitly
authorizes formal M4 acceptance.

Original implementation requirements and reference sequence:

Before implementation:

1. Verify the final accepted main commit and all six final
   closeout CI jobs. Verify the local branch and clean working tree.
2. Read the full specification, roadmap, persistent handoff,
   README, repository-specific instructions, project files,
   CI configuration, acceptance fixtures and existing adapters.
3. Inspect the existing EI.Agents, EI.Api and EI.Worker stubs.
   Verify the actual Microsoft Agent Framework package contracts
   against authoritative documentation. Choose a compatible pinned
   .NET 9 package version; do not guess current API signatures.
4. Propose a coordinated M4 implementation sequence consistent
   with the existing approved scope. Reuse accepted infrastructure.

Required agent catalog:

- IntakeAgent
- EvaluationAgent
- StaffingAgent
- DocumentationAgent
- BillingAgent
- RevenueAgent
- ReviewAgent
- TransitionAgent
- AuditAgent
- DraftingAgent, disabled implementation only

The deterministic agents must execute through genuine Microsoft
Agent Framework orchestration, not a parallel custom framework.
They compose deterministic tool calls without model inference.
Use versioned agent contracts and structured outputs as required
by the specification.

DraftingAgent must return {"ai_disabled": true} without invoking
Ollama. Preserve the locked drafting.v1 prompt and schema.
M4 must not implement AI-generated drafting.

Required tool contracts:

- Authenticated CallContext: actor, roles, agency and purpose.
- Enforce case assignment, record scope and least privilege.
- JSON-schema-bound inputs and outputs.
- Deterministic C# business operations.
- Transactional commits, returning committed state.
- Idempotency-Key and If-Match semantics.
- Durable request replay and conflict detection.
- Audit records for actor, purpose, operation and target.
- No caller-controlled verification or authorization assertions.

Do not treat supplied user IDs, roles or agency headers as proof
of authentication. Establish a genuine trusted execution boundary.
Full production session authentication and Argon2id/TOTP UI
remain scheduled for M5; do not bypass authorization in M4
to compensate for capabilities that are not yet implemented.

Reuse ScopedEventRepository, ScopedRevenueRepository,
BillingCalculationRules, RevenueCycleRules, the existing EF Core
context, RLS, evidence registry, history and audit infrastructure.
Avoid nested independent commits that break atomic tool behavior.

Worker:

Implement the BackgroundService orchestration host using MAF.
Use explicit durable workflow/job identities and safe cancellation,
retry, replay and shutdown semantics appropriate to the specification.
A disabled AI job must be dropped with an auditable reason.
The worker must not contact a model during M4.

API:

Implement the approved internal minimal API scope in spec section 7,
excluding AI routes. Every write endpoint requires Idempotency-Key
and If-Match. Exact replay returns the stored response. Conflicting
identity reuse and stale versions must fail without additional effects.
Use authoritative repository state, not caller-supplied snapshots.

Reconcile the endpoint catalog with the scheduled M5-M8 functionality
in the implementation plan. Explicitly document unavailable later-stage
operations and fail closed. Do not claim unfinished export, authentication,
corpus-ingestion, release or AI functionality is implemented.

Mandatory M4 acceptance:

- T08: AI disabled means zero model calls queued or executed.
- Exercise the actual DraftingAgent and worker queue-drop path.
- Retain the two required auditable disabled-AI events.
- Prove that no model transport is contacted.
- Exercise the actual HTTP/API authorization boundary.
- Demonstrate mandatory Idempotency-Key and If-Match handling
  and stable replay of every write endpoint.
- Seed DEMO-001; POST /cases/DEMO-001/events for E01;
  verify the appropriate persisted task appears.
- T04 passes through the actual API and deterministic billing
  orchestration: 16 minutes, two units, 38.18 USD, zero speech visits.
- Preserve all accepted M1-M3 scenarios and invariants.
- Pass the existing strict mutation gate without weakening it.
- Pass live PostgreSQL/MinIO acceptance and Linux socket tracing.
- Pass all six mandatory CI jobs.

Do not use paid inference, cloud APIs, external runtime services,
cloud identity, telemetry or storage.
Keep AI off. Only local Ollama may be used in its scheduled milestone.
No new outbound runtime network access is authorized.

Do not introduce production financial transmissions or prematurely
implement M5 React UI, M6 drafting, M7 audit export/retention
or M8 packaging and release capabilities.

Perform coordinated implementation batches, not disconnected
one-off changes. Consolidate local validation at meaningful
acceptance boundaries. Do not repeatedly rerun accepted tests
without a concrete regression or dependency requiring it.

Use one inline, self-contained, copy-and-paste PowerShell script
at a time. The user runs Windows-local commands. Do not provide
downloadable patches or require manual source-file editing.
Use Windows PowerShell 5.1-compatible commands, check native exit
codes, verify exact source preconditions, and avoid embedded native
CLI quoting and empty JSON-array pitfalls.

Record actual attribution:
Assisted-by: ChatGPT (OpenAI)

Continue routine authorized M4 implementation without repeatedly
requesting permission. Do not merge or formally close M4 until
all required gates pass and the user explicitly approves closure.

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
